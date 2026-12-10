// @ts-check
// Boratio board engine: canvas rendering, finger input and realtime sync for one board.
// Plain ES module on purpose (no build step). Blazor only hosts it and drives the toolbar.
//
// A board is an ordered list of actions (pen stroke, sponge trail, picture, clear) that is
// replayed in order; a sponge trail wipes whatever was drawn before it. The list consists of
//   base     frozen actions, loaded once from immutable chunks
//   actions  live actions confirmed by the server, ordered by their number (seq)
//   pending  own actions the server has not confirmed yet
//
// A picture is an action whose "width" is its rotation and whose "points" hold centre, size and
// the id of its file (see ImageRules on the server). It is moved, turned and resized only while
// it is being placed; once placed it is part of the board like a stroke.

/* global signalR */

import { loadImage } from './app.js';
import * as store from './store.js';

// Without a connection the board shows the state it loaded last (kept on the device) and own
// changes stay in "pending". When the connection is back they are sent at once if nobody changed
// the board meanwhile. Otherwise nothing is sent: the changes are shown as a preview over the
// current board ("review"), where they can be moved as one block, sent or discarded.

const STROKE = 1, ERASE = 2, IMAGE = 3, CLEAR = 4;

const IMAGE_MAX_PX = 2000;              // longer side of a picture after shrinking
const IMAGE_MAX_BYTES = 4 * 1024 * 1024;
const IMAGE_MIN_SIDE = 40, IMAGE_MAX_SIDE = 32000;   // of a placed picture, in board units
const SNAP_RAD = 3 * Math.PI / 180;     // turning snaps to upright and quarter turns
const HANDLE_PX = 13;                   // radius of the turn-and-resize handle
const HANDLE_HIT_PX = 30;

const MAX_WIDTH = 16000;      // of a stroke or sponge trail, in board units (as on the server)
const MAX_ZOOM = 10;          // relative to the "whole board" view
const FLUSH_MS = 40;          // how often points of a stroke in progress are sent
const MIN_DIST_PX = 1.2;      // minimum finger travel between two recorded points
const MAX_POINTS = 5000;      // per stroke; longer strokes are split
const MARGIN_PX = 12;
const PALETTE_SIZE = 10;
const SLICE_MS = 8;           // time per frame spent on re-rendering a big board
const THUMB_SIDE = 312;      // long side of the preview picture, in pixels
const THUMB_DELAY_MS = 8000;  // a new preview is stored this long after the last change

// The preview picture is always drawn with the light palette (see --ink-* in app.css);
// in dark mode the board list recolours it as a whole.
const LIGHT_INKS = ['#1c1c1e', '#8e8e93', '#e5383b', '#f08c00', '#f2c200', '#2f9e44', '#0c9aa6', '#1c7ed6', '#7048e8', '#d6336c'];

/** Creates and starts a board inside the given host element. */
export function createBoard(host, options) {
    const engine = new BoardEngine(host, options ?? {});
    engine.start();
    return engine;
}

// crypto.randomUUID only exists on HTTPS pages; this also works over plain HTTP in the WLAN.
function uuid() {
    const b = crypto.getRandomValues(new Uint8Array(16));
    b[6] = (b[6] & 0x0f) | 0x40;
    b[8] = (b[8] & 0x3f) | 0x80;
    const h = Array.from(b, x => x.toString(16).padStart(2, '0')).join('');
    return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}

/** @param {Uint16Array} u16 */
function toBase64(u16) {
    const u8 = new Uint8Array(u16.buffer, u16.byteOffset, u16.byteLength);
    let s = '';
    for (let i = 0; i < u8.length; i += 0x8000) {
        s += String.fromCharCode.apply(null, /** @type {any} */(u8.subarray(i, i + 0x8000)));
    }
    return btoa(s);
}

/** @param {string} b64 @returns {Uint16Array} */
function fromBase64(b64) {
    const s = atob(b64 ?? '');
    const u8 = new Uint8Array(s.length & ~3);
    for (let i = 0; i < u8.length; i++) u8[i] = s.charCodeAt(i);
    return new Uint16Array(u8.buffer);
}

/** Pen: a smoothed line through the points (flat x,y list). */
function smoothPath(ctx, pts, n) {
    ctx.beginPath();
    ctx.moveTo(pts[0], pts[1]);
    if (n === 1) {
        ctx.lineTo(pts[0] + 0.01, pts[1]); // a dot: round caps do the rest
    } else {
        for (let i = 1; i < n - 1; i++) {
            const x = pts[2 * i], y = pts[2 * i + 1];
            ctx.quadraticCurveTo(x, y, (x + pts[2 * i + 2]) / 2, (y + pts[2 * i + 3]) / 2);
        }
        ctx.lineTo(pts[2 * n - 2], pts[2 * n - 1]);
    }
    ctx.stroke();
}

/** Sponge: straight segments, so wiping live and replaying later give the very same result. */
function polyPath(ctx, pts, from, n) {
    ctx.beginPath();
    ctx.moveTo(pts[2 * from], pts[2 * from + 1]);
    if (n - from === 1) ctx.lineTo(pts[2 * from] + 0.01, pts[2 * from + 1]);
    for (let i = from + 1; i < n; i++) ctx.lineTo(pts[2 * i], pts[2 * i + 1]);
    ctx.stroke();
}

/** The id of a picture as text, from the 16 bytes behind its placement. */
function imageId(pts) {
    const b = new Uint8Array(pts.buffer, pts.byteOffset + 8, 16);
    const h = Array.from(b, x => x.toString(16).padStart(2, '0')).join('');
    return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}

/** @param {string} id @returns {Uint8Array} */
function uuidBytes(id) {
    const h = id.replace(/-/g, '');
    return Uint8Array.from({ length: 16 }, (_, i) => parseInt(h.substr(2 * i, 2), 16));
}

/** Brings an angle into -180°..180° and lets it snap to upright and quarter turns. */
function snapAngle(a) {
    a = Math.atan2(Math.sin(a), Math.cos(a));
    const quarter = Math.round(a / (Math.PI / 2)) * (Math.PI / 2);
    return Math.abs(a - quarter) < SNAP_RAD ? quarter : a;
}

/**
 * Puts the file of a picture this device has just uploaded where the service worker keeps what
 * was loaded from the server, so the picture is there without a connection, too.
 */
async function keepPicture(boardId, id, blob) {
    try {
        const cache = await caches.open('boratio-v1'); // the name used in service-worker.js
        const url = new URL(`api/boards/${boardId}/images/${id}`, document.baseURI).href;
        await cache.put(url, new Response(blob, { headers: { 'Content-Type': 'image/jpeg' } }));
    } catch { /* no cache storage here (plain HTTP) */ }
}

function canvasBlob(canvas, quality) {
    return new Promise(res => canvas.toBlob(res, 'image/jpeg', quality));
}

function makeAction(seq, clientId, type, color, width, pts) {
    if (type === IMAGE && pts.length >= 12) {
        // The corners of the turned rectangle give the area the picture covers.
        const cx = pts[0], cy = pts[1], w = pts[2], h = pts[3];
        const c = Math.abs(Math.cos(width)), s = Math.abs(Math.sin(width));
        const ex = (w * c + h * s) / 2 + 1, ey = (w * s + h * c) / 2 + 1;
        return { seq, clientId, type, color, width, pts, n: 0, image: imageId(pts), x0: cx - ex, y0: cy - ey, x1: cx + ex, y1: cy + ey };
    }
    const n = pts.length >> 1;
    if (type === CLEAR || n === 0) {
        return { seq, clientId, type, color, width, pts, n, x0: -Infinity, y0: -Infinity, x1: Infinity, y1: Infinity };
    }
    let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
    for (let i = 0; i < n; i++) {
        const x = pts[2 * i], y = pts[2 * i + 1];
        if (x < x0) x0 = x;
        if (x > x1) x1 = x;
        if (y < y0) y0 = y;
        if (y > y1) y1 = y;
    }
    const r = width / 2 + 1;
    return { seq, clientId, type, color, width, pts, n, x0: x0 - r, y0: y0 - r, x1: x1 + r, y1: y1 + r };
}

/** Reads a frozen chunk (see ChunkCodec on the server). */
function parseChunk(buffer) {
    const view = new DataView(buffer);
    if (view.byteLength < 1 || view.getUint8(0) !== 1) throw new Error('unknown chunk version');
    const out = [];
    let pos = 1;
    while (pos < view.byteLength) {
        const type = view.getUint8(pos), color = view.getUint8(pos + 1);
        const width = view.getFloat32(pos + 2, true);
        const bytes = view.getUint16(pos + 6, true) * 4;
        pos += 8;
        out.push(makeAction(0, null, type, color, width, new Uint16Array(buffer.slice(pos, pos + bytes))));
        pos += bytes;
    }
    return out;
}

class BoardEngine {
    constructor(host, options) {
        this.host = host;
        this.boardId = options.boardId ?? 1;
        this.dotnet = options.dotnet ?? null;
        this.zoomChip = options.zoomChip ?? null;
        this.inset = { top: 0, bottom: 0 };
        this.people = new Map();   // members of the board by id
        this.closed = false;       // the board was closed for us (removed, deleted, signed out)
        this.thumbDirty = false;
        this.thumbTimer = 0;

        this.bw = 12000;
        this.bh = 16000;
        this.cw = 1;
        this.ch = 1;
        this.dpr = 1;
        this.view = { s: 1, x: 0, y: 0 };  // screen = board * s + (x, y), in CSS pixels
        this.fitScale = 1;
        this.atFit = true;

        this.tool = { mode: 'pen', color: 0, sizePx: 4 };
        this.colors = new Array(PALETTE_SIZE).fill('#000');
        this.accent = '#0b7a75';
        this.onAccent = '#fff';

        /** picture files by id: { el, ready, failed } */
        this.images = new Map();
        this.loading = 0;
        /** the picture that is being placed right now, or null */
        this.placing = null;

        this.base = [];
        this.baseKey = '';
        this.actions = [];
        this.pending = [];
        this.known = new Set();
        this.orderDirty = false;
        this.canUndo = false;
        this.canRedo = false;
        this.serverUndo = false;   // what the server said last about the own undo and redo
        this.serverRedo = false;
        this.offlineRedo = [];     // own offline actions taken back while offline
        this.haveState = false;    // a state from the server (or the kept copy of one) is loaded
        this.chunkNumbers = [];
        this.info = null;
        /** the preview of unsent changes: { dx, dy, drag, box } or null */
        this.review = null;
        this.sendingAll = false;
        this.snapTimer = 0;
        this.pendTimer = 0;
        this.boardColor = '#fff';

        /** strokes and sponge trails other people are drawing right now, by id */
        this.remote = new Map();
        this.current = null;

        this.pointers = new Map();
        this.gesture = null;
        this.pan = null;
        this.locked = false;

        // The ink bitmap shows the board as rendered for inkView. While the view changes, the
        // bitmap is only moved and scaled (cheap); a sharp version is rendered in the background.
        this.inkView = null;
        this.job = null;
        this.renderWanted = false;
        this.mutation = 0;

        this.dirtyLive = false;
        this.frame = 0;
        this.flushTimer = 0;
        this.disposed = false;
        this.connecting = false;
        this.joining = null;
        this.status = '';
        this.conn = null;

        host.classList.add('b-host');
        this.sheet = document.createElement('div');
        this.sheet.className = 'b-sheet';
        this.ink = document.createElement('canvas');
        this.ink.className = 'b-layer b-ink';
        this.live = document.createElement('canvas');
        this.live.className = 'b-layer b-input';
        this.tags = document.createElement('div');
        this.tags.className = 'b-tags';
        this.tagOf = new Map();
        host.append(this.sheet, this.ink, this.live, this.tags);
        this.buffer = document.createElement('canvas');
        this.inkCtx = /** @type {CanvasRenderingContext2D} */ (this.ink.getContext('2d'));
        this.liveCtx = /** @type {CanvasRenderingContext2D} */ (this.live.getContext('2d'));
        this.bufferCtx = /** @type {CanvasRenderingContext2D} */ (this.buffer.getContext('2d'));

        this.abort = new AbortController();
        const o = { signal: this.abort.signal };
        const el = this.live;
        el.addEventListener('pointerdown', e => this.onDown(e), o);
        el.addEventListener('pointermove', e => this.onMove(e), o);
        el.addEventListener('pointerup', e => this.onUp(e, false), o);
        el.addEventListener('pointercancel', e => this.onUp(e, true), o);
        el.addEventListener('wheel', e => this.onWheel(e), { signal: this.abort.signal, passive: false });
        el.addEventListener('contextmenu', e => e.preventDefault(), o);
        document.addEventListener('visibilitychange', () => {
            if (document.visibilityState === 'visible') this.connect();
            else { this.storeThumbnail(); this.keepNow(); }
        }, o);

        this.scheme = matchMedia('(prefers-color-scheme: dark)');
        this.scheme.addEventListener('change', () => { this.readTheme(); this.requestRender(); this.invalidateLive(); }, o);

        this.resizer = new ResizeObserver(() => this.layout());
        this.resizer.observe(host);
    }

    // ---------------------------------------------------------------- public API (Blazor)

    async start() {
        this.readTheme();
        this.layout();
        await this.restore(); // what the device kept: shown at once, also without a connection
        this.connect();
    }

    /** @param {'pen' | 'erase'} mode  @param {number} color palette index  @param {number} sizePx on screen */
    setTool(mode, color, sizePx) {
        this.tool = { mode, color, sizePx };
    }

    /** Shows the whole board. */
    fit() {
        this.view = { s: this.fitScale, x: 0, y: 0 };
        this.clampView();
        this.atFit = true;
        this.viewChanged();
    }

    /** Takes back the own latest action. */
    async undo() {
        if (this.review) return;
        if (this.status !== 'online') {
            // Offline only what was made offline can be taken back: it never left the device.
            const action = this.pending.pop();
            if (!action) return;
            this.known.delete(action.clientId);
            this.offlineRedo.push(action);
            this.pendingChanged();
            return;
        }
        try {
            const res = await this.conn.invoke('Undo');
            if (res.removedSeq) this.removeAction(res.removedSeq);
            this.setHistory(res.canUndo, res.canRedo);
        } catch { /* connection lost: state is refreshed on reconnect */ }
    }

    async redo() {
        if (this.review) return;
        if (this.status !== 'online') {
            const action = this.offlineRedo.pop();
            if (!action) return;
            this.known.add(action.clientId);
            this.pending.push(action);
            this.pendingChanged();
            return;
        }
        try {
            const res = await this.conn.invoke('Redo');
            if (res.restored) this.addFromServer(res.restored);
            this.setHistory(res.canUndo, res.canRedo);
        } catch { /* see undo */ }
    }

    /** The list of unsent own actions changed other than by appending: draw anew, keep, report. */
    pendingChanged() {
        this.listChanged();
        this.touched();
        this.savePending();
        this.reportHistory();
    }

    /** Wipes the whole board (the caller asks for confirmation first). */
    clearBoard() {
        if (this.current) this.endStroke(false);
        this.addOwn(makeAction(0, uuid(), CLEAR, 0, 0, new Uint16Array(0)));
    }

    /**
     * Takes the picture chosen in a file input, shrinks it and lays it on the middle of the
     * visible board, where it can be moved, turned and resized until placeImage or cancelImage.
     * @param {HTMLInputElement} input
     * @returns {Promise<boolean>} false if the file could not be read as a picture
     */
    async pickImage(input) {
        const file = input?.files?.[0];
        if (input) input.value = '';
        if (!file || this.closed || this.disposed) return false;
        const canvas = document.createElement('canvas');
        try {
            const source = await loadImage(file);
            const w0 = /** @type {any} */ (source).naturalWidth || source.width;
            const h0 = /** @type {any} */ (source).naturalHeight || source.height;
            const k = Math.min(1, IMAGE_MAX_PX / Math.max(w0, h0));
            canvas.width = Math.max(1, Math.round(w0 * k));
            canvas.height = Math.max(1, Math.round(h0 * k));
            // A picture this narrow cannot be placed within the size limits.
            if (!(w0 > 0 && h0 > 0) || Math.max(canvas.width, canvas.height) / Math.min(canvas.width, canvas.height) > 400) return false;
            const ctx = /** @type {CanvasRenderingContext2D} */ (canvas.getContext('2d'));
            ctx.fillStyle = '#fff'; // JPEG knows no transparency
            ctx.fillRect(0, 0, canvas.width, canvas.height);
            ctx.imageSmoothingQuality = 'high';
            ctx.drawImage(source, 0, 0, canvas.width, canvas.height);
            /** @type {any} */ (source).close?.();
        } catch {
            return false;
        }
        if (this.disposed) return false;

        if (this.current) this.endStroke(true);
        this.gesture = null;
        // The part of the board that is on screen right now.
        const a = this.area(), v = this.view;
        const x0 = Math.max(a.x0, v.x), x1 = Math.min(a.x1, v.x + this.bw * v.s);
        const y0 = Math.max(a.y0, v.y), y1 = Math.min(a.y1, v.y + this.bh * v.s);
        const onScreen = Math.min((x1 - x0) * 0.7 / canvas.width, (y1 - y0) * 0.7 / canvas.height);
        this.placing = {
            el: canvas,
            ratio: canvas.height / canvas.width,
            cx: ((x0 + x1) / 2 - v.x) / v.s,
            cy: ((y0 + y1) / 2 - v.y) / v.s,
            w: canvas.width * onScreen / v.s,   // board units; the height follows from the ratio
            rot: 0,
            drag: null,
            busy: false,
        };
        this.limitPlacing();
        this.invalidateLive();
        return true;
    }

    /** Takes the picture that is being placed away again. */
    cancelImage() {
        this.placing = null;
        this.invalidateLive();
    }

    /**
     * Fixes the picture where it lies: uploads its file and adds it to the board. From then on
     * it can only be wiped with the sponge (or taken back with "undo").
     * @returns {Promise<string>} '' if done, otherwise 'offline', 'failed', 'cancelled' or 'busy'
     */
    async placeImage() {
        const pl = this.placing;
        if (!pl || pl.busy) return 'busy';
        pl.busy = true;
        pl.drag = null;
        this.invalidateLive();
        try {
            let blob = await canvasBlob(pl.el, 0.86);
            if (blob && blob.size > IMAGE_MAX_BYTES) blob = await canvasBlob(pl.el, 0.6);
            if (!blob || blob.size > IMAGE_MAX_BYTES) return 'failed';

            // Without a connection the file stays on the device and is uploaded when the changes are sent.
            const online = this.status === 'online';
            let id = uuid(), jpeg = null;
            if (online) {
                const response = await fetch(`api/boards/${this.boardId}/images`, { method: 'POST', body: blob, headers: { 'Content-Type': 'image/jpeg' } });
                if (!response.ok) return 'failed';
                id = (await response.json()).id;
                keepPicture(this.boardId, id, blob);
            } else {
                jpeg = await blob.arrayBuffer();
            }
            if (this.placing !== pl || this.disposed) return 'cancelled';

            const q = this.placed(pl);
            const pts = new Uint16Array(12);
            pts.set([q.cx, q.cy, q.w, q.h]);
            new Uint8Array(pts.buffer).set(uuidBytes(id), 8);
            this.images.set(id, { el: pl.el, ready: true, failed: false }); // no need to load it again
            this.placing = null;
            const action = makeAction(0, uuid(), IMAGE, 0, q.rot, pts);
            if (jpeg) action.jpeg = jpeg;
            this.addOwn(action);
            return '';
        } catch {
            return this.placing === pl ? 'failed' : 'cancelled';
        } finally {
            pl.busy = false;
            this.invalidateLive();
        }
    }

    dispose() {
        this.storeThumbnail();
        clearTimeout(this.thumbTimer);
        this.keepNow();
        this.disposed = true;
        this.abort.abort();
        this.resizer.disconnect();
        cancelAnimationFrame(this.frame);
        clearInterval(this.flushTimer);
        this.conn?.stop().catch(() => { });
        this.host.replaceChildren();
    }

    // ---------------------------------------------------------------- layout and view

    readTheme() {
        const css = getComputedStyle(this.host);
        for (let i = 0; i < PALETTE_SIZE; i++) {
            this.colors[i] = css.getPropertyValue(`--ink-${i}`).trim() || '#000';
        }
        this.boardColor = css.getPropertyValue('--board').trim() || '#fff';
        this.accent = css.getPropertyValue('--accent').trim() || '#0b7a75';
        this.onAccent = css.getPropertyValue('--on-accent').trim() || '#fff';
    }

    layout() {
        const r = this.host.getBoundingClientRect();
        if (r.width < 2 || r.height < 2) return;
        this.cw = r.width;
        this.ch = r.height;
        this.dpr = Math.min(window.devicePixelRatio || 1, 3);
        // The host's padding tells how much room the floating bars need at the top and bottom.
        const css = getComputedStyle(this.host);
        this.inset = { top: parseFloat(css.paddingTop) || 0, bottom: parseFloat(css.paddingBottom) || 0 };
        for (const c of [this.ink, this.live, this.buffer]) {
            c.width = Math.round(this.cw * this.dpr);
            c.height = Math.round(this.ch * this.dpr);
        }
        this.inkView = null; // resizing emptied the bitmap
        this.mutation++;
        const a = this.area();
        this.fitScale = Math.max(Math.min((a.x1 - a.x0) / this.bw, (a.y1 - a.y0) / this.bh), 0.001);
        if (this.atFit) this.fit();
        else { this.clampView(); this.viewChanged(); }
    }

    /** The part of the screen the board may use: not under the floating bars. */
    area() {
        const x0 = MARGIN_PX, x1 = this.cw - MARGIN_PX;
        let y0 = this.inset.top + MARGIN_PX, y1 = this.ch - this.inset.bottom - MARGIN_PX;
        if (y1 - y0 < 40) { y0 = MARGIN_PX; y1 = this.ch - MARGIN_PX; }
        return { x0, x1, y0, y1 };
    }

    clampView() {
        const v = this.view, a = this.area();
        v.s = Math.min(Math.max(v.s, this.fitScale), this.fitScale * MAX_ZOOM);
        const w = this.bw * v.s, h = this.bh * v.s;
        // Smaller than the free area: centered. Larger: every edge can be pulled out from under the bars.
        v.x = w <= a.x1 - a.x0 ? (a.x0 + a.x1 - w) / 2 : Math.min(a.x0, Math.max(a.x1 - w, v.x));
        v.y = h <= a.y1 - a.y0 ? (a.y0 + a.y1 - h) / 2 : Math.min(a.y0, Math.max(a.y1 - h, v.y));
        this.atFit = v.s <= this.fitScale * 1.001;
    }

    viewChanged() {
        const v = this.view, st = this.sheet.style;
        st.left = `${v.x}px`;
        st.top = `${v.y}px`;
        st.width = `${this.bw * v.s}px`;
        st.height = `${this.bh * v.s}px`;
        this.showZoom();
        this.placeInk();
        this.requestRender();
        this.invalidateLive();
    }

    /** The zoom chip belongs to the page; the engine only fills it (no round trip while pinching). */
    showZoom() {
        const chip = this.zoomChip;
        if (!chip) return;
        const zoom = Math.round(this.view.s / this.fitScale * 10) / 10;
        if (zoom === this.zoomShown) return;
        this.zoomShown = zoom;
        chip.textContent = `${zoom.toFixed(1).replace('.', ',')}×`;
        chip.classList.toggle('is-shown', zoom > 1.04);
    }

    /** Moves and scales the existing ink bitmap to where it belongs in the current view. */
    placeInk() {
        const v = this.view, iv = this.inkView;
        if (!iv) { this.ink.style.transform = ''; return; }
        const k = v.s / iv.s;
        this.ink.style.transform = `translate(${v.x - iv.x * k}px, ${v.y - iv.y * k}px) scale(${k})`;
    }

    sameView(a, b) {
        return !!a && !!b && Math.abs(a.s - b.s) < 1e-9 && Math.abs(a.x - b.x) < 0.01 && Math.abs(a.y - b.y) < 0.01;
    }

    /** Zooms by the given factor, keeping the board point under (cx, cy) in place. */
    zoomAt(cx, cy, factor) {
        const v = this.view;
        const s = Math.min(Math.max(v.s * factor, this.fitScale), this.fitScale * MAX_ZOOM);
        v.x = cx - (cx - v.x) * (s / v.s);
        v.y = cy - (cy - v.y) * (s / v.s);
        v.s = s;
        this.clampView();
        this.viewChanged();
    }

    // ---------------------------------------------------------------- rendering

    /** Sets a canvas up to draw in board units for the given view, clipped to the board. */
    begin(ctx, view, clear) {
        const d = this.dpr;
        ctx.save();
        if (clear) {
            ctx.setTransform(1, 0, 0, 1, 0, 0);
            ctx.clearRect(0, 0, ctx.canvas.width, ctx.canvas.height);
        }
        ctx.setTransform(view.s * d, 0, 0, view.s * d, view.x * d, view.y * d);
        ctx.beginPath();
        ctx.rect(0, 0, this.bw, this.bh);
        ctx.clip();
        ctx.lineCap = 'round';
        ctx.lineJoin = 'round';
        ctx.imageSmoothingQuality = 'high';
    }

    drawAction(ctx, a) {
        if (a.type === STROKE) {
            ctx.strokeStyle = this.colors[a.color] ?? '#000';
            ctx.lineWidth = a.width;
            smoothPath(ctx, a.pts, a.n);
        } else if (a.type === ERASE) {
            this.wipe(ctx, a.pts, 0, a.n, a.width);
        } else if (a.type === IMAGE) {
            this.drawImage(ctx, a);
        } else if (a.type === CLEAR) {
            ctx.clearRect(0, 0, this.bw, this.bh);
        }
    }

    /** Draws a placed picture, if its file has arrived; otherwise the board is redrawn once it has. */
    drawImage(ctx, a) {
        const im = this.imageFor(a.image);
        if (im.ready) this.paintPicture(ctx, im.el, a.pts[0], a.pts[1], a.pts[2], a.pts[3], a.width);
    }

    paintPicture(ctx, el, cx, cy, w, h, rot) {
        ctx.save();
        ctx.translate(cx, cy);
        ctx.rotate(rot);
        ctx.drawImage(el, -w / 2, -h / 2, w, h);
        ctx.restore();
    }

    imageFor(id) {
        let im = this.images.get(id);
        if (im) return im;
        const el = new Image();
        im = { el, ready: false, failed: false };
        this.images.set(id, im);
        el.decoding = 'async';
        // The host element tells how many pictures are still on their way (the browser test waits for that).
        const loading = step => { this.loading += step; this.host.dataset.loading = String(this.loading); };
        loading(1);
        el.onload = () => { im.ready = true; loading(-1); if (!this.disposed) this.listChanged(); };
        el.onerror = () => { im.failed = true; loading(-1); };
        el.src = `api/boards/${this.boardId}/images/${id}`;
        return im;
    }

    wipe(ctx, pts, from, n, width) {
        ctx.globalCompositeOperation = 'destination-out';
        ctx.strokeStyle = '#000';
        ctx.lineWidth = width;
        polyPath(ctx, pts, from, n);
        ctx.globalCompositeOperation = 'source-over';
    }

    /** Asks for a fresh rendering of the ink bitmap for the current view. */
    requestRender() {
        this.renderWanted = true;
        this.pump();
    }

    /** The action list changed in a way that cannot be drawn on top of the existing bitmap. */
    listChanged() {
        this.mutation++;
        this.requestRender();
    }

    pump() {
        if (this.job || !this.renderWanted || this.disposed) return;
        this.renderWanted = false;

        // During a review the unsent changes are not part of the board yet: they lie on the overlay.
        const list = this.base.concat(this.actions, this.review ? [] : this.pending);
        let first = 0;
        for (let i = list.length - 1; i >= 0; i--) {
            if (list[i].type === CLEAR) { first = i + 1; break; }
        }
        const v = { ...this.view };
        this.job = {
            view: v, list, i: first, extra: [], mutation: this.mutation,
            x0: -v.x / v.s, y0: -v.y / v.s, x1: (this.cw - v.x) / v.s, y1: (this.ch - v.y) / v.s,
        };
        this.begin(this.bufferCtx, v, true);
        this.step(); // small boards are done right away, without waiting for a frame
    }

    step() {
        const job = this.job, ctx = this.bufferCtx;
        if (!job || this.disposed) return;
        if (job.mutation !== this.mutation) {
            // Something was removed or inserted meanwhile: start over with the new list.
            ctx.restore();
            this.job = null;
            this.renderWanted = true;
            this.pump();
            return;
        }

        const end = performance.now() + SLICE_MS, list = job.list;
        while (job.i < list.length) {
            const a = list[job.i++];
            if (a.x1 < job.x0 || a.x0 > job.x1 || a.y1 < job.y0 || a.y0 > job.y1) continue;
            this.drawAction(ctx, a);
            if ((job.i & 15) === 0 && performance.now() > end) {
                requestAnimationFrame(() => this.step());
                return;
            }
        }
        for (const a of job.extra) this.drawAction(ctx, a); // appended while rendering
        ctx.restore();

        // Swap: show the fresh bitmap.
        const ink = this.inkCtx;
        ink.setTransform(1, 0, 0, 1, 0, 0);
        ink.globalCompositeOperation = 'copy';
        ink.drawImage(this.buffer, 0, 0);
        ink.globalCompositeOperation = 'source-over';
        this.inkView = job.view;
        this.job = null;
        this.placeInk();
        this.reapplyLiveWipes();

        if (!this.sameView(this.inkView, this.view)) this.renderWanted = true;
        this.pump();
    }

    /** Draws one more action on top of what is already there. */
    appendInk(a) {
        if (this.job) this.job.extra.push(a);
        if (!this.inkView) return;
        const ctx = this.inkCtx;
        this.begin(ctx, this.inkView, false);
        this.drawAction(ctx, a);
        ctx.restore();
    }

    /** Applies a piece of a sponge trail in progress directly to the visible bitmap. */
    wipeLive(pts, from, n, width) {
        if (!this.inkView || n - from < 1) return;
        const ctx = this.inkCtx;
        this.begin(ctx, this.inkView, false);
        this.wipe(ctx, pts, from, n, width);
        ctx.restore();
    }

    /** A fresh bitmap does not contain sponge trails that are still in progress. */
    reapplyLiveWipes() {
        const c = this.current;
        if (c && c.type === ERASE) this.wipeLive(c.pts, 0, c.pts.length >> 1, c.width);
        for (const r of this.remote.values()) {
            if (r.type === ERASE) this.wipeLive(r.pts, 0, r.pts.length >> 1, r.width);
        }
    }

    invalidateLive() {
        this.dirtyLive = true;
        if (this.frame || this.disposed) return;
        this.frame = requestAnimationFrame(() => {
            this.frame = 0;
            if (this.dirtyLive) { this.dirtyLive = false; this.redrawLive(); }
        });
    }

    /** The overlay: pen strokes in progress (own and others') and the sponge outline. */
    redrawLive() {
        const ctx = this.liveCtx;
        this.begin(ctx, this.view, true);
        const pen = s => {
            ctx.strokeStyle = this.colors[s.color] ?? '#000';
            ctx.lineWidth = s.width;
            smoothPath(ctx, s.pts, s.pts.length >> 1);
        };
        for (const r of this.remote.values()) if (r.type === STROKE && r.pts.length) pen(r);
        const c = this.current;
        if (c && c.type === STROKE && c.pts.length) pen(c);
        ctx.restore();
        if (this.review) this.drawReview(ctx);
        if (this.placing) this.drawPlacing(ctx);

        if (c && c.type === ERASE) {
            const d = this.dpr;
            ctx.save();
            ctx.setTransform(d, 0, 0, d, 0, 0);
            ctx.beginPath();
            ctx.arc(c.lastX, c.lastY, c.width * this.view.s / 2, 0, Math.PI * 2);
            ctx.lineWidth = 1.5;
            ctx.strokeStyle = this.colors[1] ?? '#888';
            ctx.stroke();
            ctx.restore();
        }
        this.placeTags();
    }

    /** A small name tag follows every stroke or sponge somebody else is moving right now. */
    placeTags() {
        for (const [id, el] of this.tagOf) {
            if (!this.remote.has(id)) { el.remove(); this.tagOf.delete(id); }
        }
        const v = this.view;
        for (const [id, r] of this.remote) {
            const name = this.people.get(r.author)?.name;
            if (!name || r.pts.length < 2) continue;
            let el = this.tagOf.get(id);
            if (!el) {
                el = document.createElement('div');
                el.className = 'b-tag';
                this.tags.append(el);
                this.tagOf.set(id, el);
            }
            if (el.textContent !== name) el.textContent = name;
            const x = r.pts[r.pts.length - 2] * v.s + v.x, y = r.pts[r.pts.length - 1] * v.s + v.y;
            el.style.transform = `translate(${x + 10}px, ${y - 30}px)`;
        }
    }

    // ---------------------------------------------------------------- preview picture

    /** Something on the board changed: a new preview picture is due. */
    touched() {
        this.thumbDirty = true;
        clearTimeout(this.thumbTimer);
        this.thumbTimer = setTimeout(() => this.storeThumbnail(), THUMB_DELAY_MS);
    }

    /** Draws the whole board small and stores it on the server for the board list. */
    storeThumbnail() {
        if (!this.thumbDirty || this.closed || this.status !== 'online' || this.pending.length > 0) return;
        this.thumbDirty = false;
        const scale = THUMB_SIDE / Math.max(this.bw, this.bh);
        const canvas = document.createElement('canvas');
        canvas.width = Math.round(this.bw * scale);
        canvas.height = Math.round(this.bh * scale);
        const ctx = /** @type {CanvasRenderingContext2D} */ (canvas.getContext('2d'));
        ctx.setTransform(scale, 0, 0, scale, 0, 0);
        ctx.lineCap = 'round';
        ctx.lineJoin = 'round';

        const list = this.base.concat(this.actions);
        let first = 0;
        for (let i = list.length - 1; i >= 0; i--) {
            if (list[i].type === CLEAR) { first = i + 1; break; }
        }
        const thin = 1.3 / scale; // thinner lines would vanish in the small picture
        for (let i = first; i < list.length; i++) {
            const a = list[i];
            if (a.type === STROKE) {
                ctx.strokeStyle = LIGHT_INKS[a.color] ?? '#000';
                ctx.lineWidth = Math.max(a.width, thin);
                smoothPath(ctx, a.pts, a.n);
            } else if (a.type === ERASE) {
                this.wipe(ctx, a.pts, 0, a.n, a.width);
            } else if (a.type === IMAGE) {
                this.drawImage(ctx, a);
            }
        }
        const url = `api/boards/${this.boardId}/thumbnail`;
        canvas.toBlob(blob => {
            // keepalive lets the upload finish while the page goes away, but browsers only allow it for small bodies
            if (blob) fetch(url, { method: 'PUT', body: blob, keepalive: blob.size < 60000 }).catch(() => { });
        }, 'image/png');
    }

    // ---------------------------------------------------------------- input

    local(e) {
        const r = this.live.getBoundingClientRect();
        return { x: e.clientX - r.left, y: e.clientY - r.top };
    }

    onDown(e) {
        e.preventDefault();
        try { this.live.setPointerCapture(e.pointerId); } catch { /* ignore */ }
        const p = this.local(e);
        this.pointers.set(e.pointerId, p);

        if (e.pointerType === 'mouse' && e.button !== 0) {
            this.pan = { id: e.pointerId, x: p.x, y: p.y };
            return;
        }

        // While a picture is being placed, every touch moves, turns or resizes it.
        if (this.placing) {
            this.placeDown(e.pointerId, p);
            return;
        }

        // During a review one finger moves the unsent changes; two fingers still zoom and move the board.
        const rv = this.review;
        if (rv) {
            if (this.pointers.size === 1 && !this.locked) {
                rv.drag = { id: e.pointerId, x: p.x, y: p.y, dx: rv.dx, dy: rv.dy };
            } else if (this.pointers.size === 2) {
                rv.drag = null;
                this.beginGesture();
            }
            return;
        }

        if (this.pointers.size === 1 && !this.locked) {
            this.beginStroke(e.pointerId, p);
        } else if (this.pointers.size === 2) {
            // A second finger means zoom/move. A stroke that has only just begun was the first
            // finger of that gesture; a longer one is real writing (resting palm) and stays.
            const c = this.current;
            if (c && (performance.now() - c.t0 > 300 || c.lenPx > 30)) return;
            if (c) this.endStroke(false);
            this.beginGesture();
        }
    }

    onMove(e) {
        if (!this.pointers.has(e.pointerId)) return;
        e.preventDefault();
        const p = this.local(e);
        this.pointers.set(e.pointerId, p);

        if (this.pan && this.pan.id === e.pointerId) {
            this.view.x += p.x - this.pan.x;
            this.view.y += p.y - this.pan.y;
            this.pan.x = p.x;
            this.pan.y = p.y;
            this.clampView();
            this.viewChanged();
            return;
        }

        if (this.placing) {
            this.placeMove(e.pointerId, p);
            return;
        }

        const rv = this.review;
        if (rv && rv.drag && rv.drag.id === e.pointerId) {
            this.moveReview(rv.drag.dx + (p.x - rv.drag.x) / this.view.s, rv.drag.dy + (p.y - rv.drag.y) / this.view.s);
            return;
        }

        const c = this.current;
        if (c && c.pointer === e.pointerId) {
            const events = typeof e.getCoalescedEvents === 'function' ? e.getCoalescedEvents() : [];
            if (events.length > 0) for (const ce of events) this.addPoint(this.local(ce));
            else this.addPoint(p);
            this.invalidateLive();
            return;
        }

        if (this.gesture) this.moveGesture();
    }

    onUp(e, cancelled) {
        if (!this.pointers.has(e.pointerId)) return;
        this.pointers.delete(e.pointerId);
        if (this.pan && this.pan.id === e.pointerId) this.pan = null;
        if (this.placing) this.placeUp();
        if (this.review && this.review.drag?.id === e.pointerId) this.review.drag = null;

        const c = this.current;
        if (c && c.pointer === e.pointerId) this.endStroke(!cancelled);

        if (this.gesture && this.pointers.size < 2) this.gesture = null;
        // After a gesture the remaining finger must not start drawing.
        if (this.pointers.size === 0) this.locked = false;
    }

    onWheel(e) {
        e.preventDefault();
        const pl = this.placing;
        if (pl) {
            // Mouse wheel resizes the picture being placed; with Shift it turns it.
            if (pl.busy) return;
            if (e.shiftKey) pl.rot = snapAngle(pl.rot) + (e.deltaY || e.deltaX) * 0.0015;
            else pl.w *= Math.exp(-e.deltaY * 0.0015);
            this.limitPlacing();
            this.invalidateLive();
            return;
        }
        const p = this.local(e);
        this.zoomAt(p.x, p.y, Math.exp(-e.deltaY * (e.ctrlKey ? 0.01 : 0.0015)));
    }

    beginGesture() {
        const [a, b] = [...this.pointers.values()];
        this.locked = true;
        this.gesture = {
            dist: Math.max(Math.hypot(a.x - b.x, a.y - b.y), 1),
            s: this.view.s,
            // board point under the middle of the two fingers; it stays there
            bx: ((a.x + b.x) / 2 - this.view.x) / this.view.s,
            by: ((a.y + b.y) / 2 - this.view.y) / this.view.s,
        };
    }

    moveGesture() {
        if (this.pointers.size < 2) return;
        const g = this.gesture, [a, b] = [...this.pointers.values()];
        const dist = Math.max(Math.hypot(a.x - b.x, a.y - b.y), 1);
        const s = Math.min(Math.max(g.s * dist / g.dist, this.fitScale), this.fitScale * MAX_ZOOM);
        this.view.s = s;
        this.view.x = (a.x + b.x) / 2 - g.bx * s;
        this.view.y = (a.y + b.y) / 2 - g.by * s;
        this.clampView();
        this.viewChanged();
    }

    // ---------------------------------------------------------------- review of unsent changes

    /** Shows the unsent changes as a preview over the current board instead of sending them. */
    beginReview() {
        if (this.review || this.pending.length === 0) return;
        if (this.current) this.endStroke(true);
        this.review = { dx: 0, dy: 0, drag: null, box: null };
        this.measureReview();
        this.listChanged();
        this.invalidateLive();
        this.reportReview();
        this.reportHistory();
    }

    /** The area the unsent changes cover; it limits how far they can be moved. */
    measureReview() {
        const rv = this.review;
        if (!rv) return;
        let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
        for (const a of this.pending) {
            if (a.type === CLEAR) continue;
            const n = a.type === IMAGE ? 1 : a.n; // a picture is held at its centre
            for (let i = 0; i < n; i++) {
                const x = a.pts[2 * i], y = a.pts[2 * i + 1];
                if (x < x0) x0 = x;
                if (x > x1) x1 = x;
                if (y < y0) y0 = y;
                if (y > y1) y1 = y;
            }
        }
        rv.box = x1 >= x0 ? { x0, y0, x1, y1 } : null;
        this.moveReview(rv.dx, rv.dy);
    }

    /** Moves the block of unsent changes; every point stays on the board. */
    moveReview(dx, dy) {
        const rv = this.review, b = rv?.box;
        if (!rv) return;
        rv.dx = b ? Math.round(Math.min(Math.max(dx, -b.x0), this.bw - b.x1)) : 0;
        rv.dy = b ? Math.round(Math.min(Math.max(dy, -b.y0), this.bh - b.y1)) : 0;
        this.invalidateLive();
    }

    reportReview() {
        this.dotnet?.invokeMethodAsync('OnReview', !!this.review, this.pending.length).catch(() => { });
    }

    /** Sends the unsent changes where they lie now. */
    sendReview() {
        const rv = this.review;
        if (!rv || this.status !== 'online') return false;
        if (rv.dx !== 0 || rv.dy !== 0) {
            this.pending = this.pending.map(a => {
                if (a.type === CLEAR) return a;
                const pts = a.pts.slice(), n = a.type === IMAGE ? 1 : a.n;
                for (let i = 0; i < n; i++) { pts[2 * i] += rv.dx; pts[2 * i + 1] += rv.dy; }
                const moved = makeAction(0, a.clientId, a.type, a.color, a.width, pts);
                if (a.jpeg) moved.jpeg = a.jpeg;
                return moved;
            });
        }
        this.review = null;
        this.listChanged();
        this.invalidateLive();
        this.touched();
        this.savePending();
        this.reportReview();
        this.reportHistory();
        this.sendPending();
        return true;
    }

    /** Throws the unsent changes away. */
    discardReview() {
        if (!this.review) return;
        for (const a of this.pending) this.known.delete(a.clientId);
        this.pending = [];
        this.offlineRedo = [];
        this.review = null;
        this.listChanged();
        this.invalidateLive();
        this.savePending();
        this.reportReview();
        this.reportHistory();
    }

    /**
     * The preview: the unsent changes in their order on the overlay. A sponge trail is painted in
     * the colour of the board, which looks exactly like what it will wipe at this place.
     */
    drawReview(ctx) {
        const rv = this.review, v = this.view, d = this.dpr;
        this.begin(ctx, v, false);
        ctx.translate(rv.dx, rv.dy);
        for (const a of this.pending) {
            if (a.type === STROKE) {
                ctx.strokeStyle = this.colors[a.color] ?? '#000';
                ctx.lineWidth = a.width;
                smoothPath(ctx, a.pts, a.n);
            } else if (a.type === ERASE) {
                ctx.strokeStyle = this.boardColor;
                ctx.lineWidth = a.width;
                polyPath(ctx, a.pts, 0, a.n);
            } else if (a.type === IMAGE) {
                this.drawImage(ctx, a);
            } else if (a.type === CLEAR) {
                ctx.fillStyle = this.boardColor;
                ctx.fillRect(-rv.dx, -rv.dy, this.bw, this.bh);
            }
        }
        ctx.restore();

        // A frame marks what is not sent yet.
        let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
        for (const a of this.pending) {
            if (a.type === CLEAR) continue;
            x0 = Math.min(x0, a.x0); y0 = Math.min(y0, a.y0); x1 = Math.max(x1, a.x1); y1 = Math.max(y1, a.y1);
        }
        if (x1 < x0) return;
        const pad = 8;
        const sx = (Math.max(x0 + rv.dx, 0)) * v.s + v.x - pad, sy = (Math.max(y0 + rv.dy, 0)) * v.s + v.y - pad;
        const ex = (Math.min(x1 + rv.dx, this.bw)) * v.s + v.x + pad, ey = (Math.min(y1 + rv.dy, this.bh)) * v.s + v.y + pad;
        ctx.save();
        ctx.setTransform(d, 0, 0, d, 0, 0);
        ctx.lineJoin = 'round';
        ctx.lineWidth = 3;
        ctx.strokeStyle = 'rgba(255, 255, 255, 0.85)';
        ctx.strokeRect(sx, sy, ex - sx, ey - sy);
        ctx.lineWidth = 2;
        ctx.strokeStyle = this.accent;
        ctx.setLineDash([7, 5]);
        ctx.strokeRect(sx, sy, ex - sx, ey - sy);
        ctx.restore();
    }

    // ---------------------------------------------------------------- kept on the device

    /** Loads what the device kept of this board: the last state from the server and unsent changes. */
    async restore() {
        const [snap, kept] = await Promise.all([store.get(store.BOARDS, this.boardId), store.get(store.PENDING, this.boardId)]);
        if (this.disposed || this.haveState) return;
        try {
            if (snap) {
                let base = [], key = '';
                try {
                    const parts = await Promise.all(snap.chunks.map(n => this.loadChunk(n)));
                    if (this.disposed || this.haveState) return;
                    base = parts.flat();
                    key = snap.key;
                } catch { /* the frozen part is not on the device: it comes with the connection */ }
                if (snap.width !== this.bw || snap.height !== this.bh) {
                    this.bw = snap.width;
                    this.bh = snap.height;
                    this.layout();
                }
                this.base = base;
                this.baseKey = key;
                this.chunkNumbers = snap.chunks;
                this.actions = snap.actions.map(a => makeAction(a.seq, a.clientId, a.type, a.color, a.width, a.pts));
                this.known = new Set(this.actions.map(a => a.clientId));
                this.haveState = true;
                // Who was in the board back then says nothing about now.
                if (snap.info) this.setPeople({ ...snap.info, online: [] });
            }
            for (const k of kept?.actions ?? []) {
                if (this.known.has(k.clientId)) continue;
                const action = makeAction(0, k.clientId, k.type, k.color, k.width, k.pts);
                if (k.jpeg) {
                    action.jpeg = k.jpeg;
                    this.localPicture(action.image, k.jpeg);
                }
                this.known.add(action.clientId);
                this.pending.push(action);
            }
        } catch { /* what was kept cannot be read: go on without it */ }
        this.listChanged();
        this.reportHistory();
    }

    async loadChunk(number) {
        const r = await fetch(`api/boards/${this.boardId}/chunks/${number}`);
        if (!r.ok) throw new Error(`chunk ${number}: ${r.status}`);
        return parseChunk(await r.arrayBuffer());
    }

    /** A picture that only exists on this device so far. */
    localPicture(id, jpeg) {
        const el = new Image();
        const im = { el, ready: false, failed: false };
        this.images.set(id, im);
        const url = URL.createObjectURL(new Blob([jpeg], { type: 'image/jpeg' }));
        el.onload = () => { im.ready = true; URL.revokeObjectURL(url); if (!this.disposed) { this.listChanged(); this.invalidateLive(); } };
        el.onerror = () => { im.failed = true; URL.revokeObjectURL(url); };
        el.src = url;
    }

    /** Keeps the state from the server on the device (soon; several changes are written at once). */
    saveSnapshot() {
        if (this.snapTimer || this.disposed) return;
        this.snapTimer = setTimeout(() => this.writeSnapshot(), 1500);
    }

    writeSnapshot() {
        clearTimeout(this.snapTimer);
        this.snapTimer = 0;
        if (!this.haveState || this.closed) return;
        store.put(store.BOARDS, this.boardId, {
            width: this.bw, height: this.bh, key: this.baseKey, chunks: this.chunkNumbers, info: this.info,
            actions: this.actions.map(a => ({ seq: a.seq, clientId: a.clientId, type: a.type, color: a.color, width: a.width, pts: a.pts })),
        });
    }

    /** Keeps the unsent changes on the device, or removes them from it once everything is sent. */
    savePending() {
        if (this.pendTimer || this.disposed) return;
        this.pendTimer = setTimeout(() => this.writePending(), 250);
    }

    writePending() {
        clearTimeout(this.pendTimer);
        this.pendTimer = 0;
        if (this.closed) return;
        if (this.pending.length === 0) { store.del(store.PENDING, this.boardId); return; }
        store.put(store.PENDING, this.boardId, {
            actions: this.pending.map(a => ({ clientId: a.clientId, type: a.type, color: a.color, width: a.width, pts: a.pts, jpeg: a.jpeg ?? null })),
        });
    }

    /** The page is about to go away: write what is waiting to be written. */
    keepNow() {
        if (this.disposed) return;
        if (this.snapTimer) this.writeSnapshot();
        if (this.pendTimer) this.writePending();
    }

    // ---------------------------------------------------------------- placing a picture

    /** Keeps the picture within the size limits and its centre on the board. */
    limitPlacing() {
        const pl = this.placing;
        if (!pl) return;
        const r = pl.ratio;
        const maxW = IMAGE_MAX_SIDE / Math.max(1, r);
        // Not smaller than the limit, and not so small on screen that it cannot be grabbed any more.
        const minW = Math.min(maxW, Math.max(IMAGE_MIN_SIDE / Math.min(1, r), 36 / this.view.s / Math.max(1, r)));
        pl.w = Math.min(Math.max(pl.w, minW), maxW);
        pl.cx = Math.min(Math.max(pl.cx, 0), this.bw);
        pl.cy = Math.min(Math.max(pl.cy, 0), this.bh);
    }

    /** Where the picture would be fixed right now: exactly what is stored, so the preview shows the result. */
    placed(pl) {
        const side = x => Math.min(Math.max(Math.round(x), IMAGE_MIN_SIDE), IMAGE_MAX_SIDE);
        return { cx: Math.round(pl.cx), cy: Math.round(pl.cy), w: side(pl.w), h: side(pl.w * pl.ratio), rot: snapAngle(pl.rot) };
    }

    /** Screen position of the handle at the picture's lower right corner. */
    handlePos(pl) {
        const q = this.placed(pl), v = this.view;
        const hw = q.w * v.s / 2, hh = q.h * v.s / 2, c = Math.cos(q.rot), s = Math.sin(q.rot);
        return { x: q.cx * v.s + v.x + hw * c - hh * s, y: q.cy * v.s + v.y + hw * s + hh * c };
    }

    /** A finger (or the mouse) went down while a picture is being placed. */
    placeDown(id, p) {
        const pl = this.placing;
        if (pl.busy) return;
        if (this.pointers.size >= 2) { this.beginPlacePinch(); return; }
        const v = this.view, h = this.handlePos(pl);
        if (Math.hypot(p.x - h.x, p.y - h.y) <= HANDLE_HIT_PX) {
            // The handle turns and resizes around the centre.
            const dx = p.x - (pl.cx * v.s + v.x), dy = p.y - (pl.cy * v.s + v.y);
            pl.drag = { kind: 'handle', id, angle: Math.atan2(dy, dx), length: Math.max(Math.hypot(dx, dy), 1), rot: pl.rot, w: pl.w };
        } else {
            pl.drag = { kind: 'move', id, x: p.x, y: p.y, cx: pl.cx, cy: pl.cy };
        }
    }

    /** Two fingers: the picture follows them like a sheet of paper (move, turn, resize). */
    beginPlacePinch() {
        const pl = this.placing, v = this.view, [a, b] = [...this.pointers.values()];
        pl.drag = {
            kind: 'pinch',
            dist: Math.max(Math.hypot(b.x - a.x, b.y - a.y), 1),
            angle: Math.atan2(b.y - a.y, b.x - a.x),
            mx: (a.x + b.x) / 2, my: (a.y + b.y) / 2,
            sx: pl.cx * v.s + v.x, sy: pl.cy * v.s + v.y,   // centre on screen
            rot: pl.rot, w: pl.w,
        };
    }

    placeMove(id, p) {
        const pl = this.placing, d = pl.drag, v = this.view;
        if (!d || pl.busy) return;
        if (d.kind === 'move' && d.id === id) {
            pl.cx = d.cx + (p.x - d.x) / v.s;
            pl.cy = d.cy + (p.y - d.y) / v.s;
        } else if (d.kind === 'handle' && d.id === id) {
            const dx = p.x - (pl.cx * v.s + v.x), dy = p.y - (pl.cy * v.s + v.y);
            pl.rot = d.rot + Math.atan2(dy, dx) - d.angle;
            pl.w = d.w * Math.max(Math.hypot(dx, dy), 1) / d.length;
        } else if (d.kind === 'pinch' && this.pointers.size >= 2) {
            const [a, b] = [...this.pointers.values()];
            const k = Math.max(Math.hypot(b.x - a.x, b.y - a.y), 1) / d.dist;
            const turn = Math.atan2(b.y - a.y, b.x - a.x) - d.angle;
            const c = Math.cos(turn), s = Math.sin(turn);
            const ox = (d.sx - d.mx) * k, oy = (d.sy - d.my) * k;   // from the fingers' middle to the centre
            pl.cx = ((a.x + b.x) / 2 + ox * c - oy * s - v.x) / v.s;
            pl.cy = ((a.y + b.y) / 2 + ox * s + oy * c - v.y) / v.s;
            pl.rot = d.rot + turn;
            pl.w = d.w * k;
        } else {
            return;
        }
        this.limitPlacing();
        this.invalidateLive();
    }

    placeUp() {
        const pl = this.placing;
        if (!pl.drag) return;
        // Turning stays where it snapped, so the next gesture starts from what is shown.
        pl.rot = snapAngle(pl.rot);
        pl.drag = null;
        if (this.pointers.size === 1 && !pl.busy) {
            // One of two fingers was lifted: the other one goes on moving the picture.
            const [id, p] = [...this.pointers.entries()][0];
            pl.drag = { kind: 'move', id, x: p.x, y: p.y, cx: pl.cx, cy: pl.cy };
        }
    }

    /** The picture being placed, on the overlay: the picture itself as it will lie, a frame and the handle. */
    drawPlacing(ctx) {
        const pl = this.placing, q = this.placed(pl), v = this.view, d = this.dpr;
        this.begin(ctx, v, false);
        ctx.globalAlpha = pl.busy ? 0.55 : 1;
        this.paintPicture(ctx, pl.el, q.cx, q.cy, q.w, q.h, q.rot);
        ctx.restore();

        const hw = q.w * v.s / 2, hh = q.h * v.s / 2;
        ctx.save();
        ctx.setTransform(d, 0, 0, d, 0, 0);
        ctx.translate(q.cx * v.s + v.x, q.cy * v.s + v.y);
        ctx.rotate(q.rot);
        ctx.lineJoin = 'round';
        ctx.lineWidth = 3;
        ctx.strokeStyle = 'rgba(255, 255, 255, 0.85)';
        ctx.strokeRect(-hw, -hh, 2 * hw, 2 * hh);
        ctx.lineWidth = 2;
        ctx.strokeStyle = this.accent;
        ctx.setLineDash([7, 5]);
        ctx.strokeRect(-hw, -hh, 2 * hw, 2 * hh);
        ctx.setLineDash([]);
        if (!pl.busy) {
            ctx.beginPath();
            ctx.arc(hw, hh, HANDLE_PX, 0, Math.PI * 2);
            ctx.fillStyle = this.accent;
            ctx.fill();
            ctx.lineWidth = 2.5;
            ctx.strokeStyle = '#fff';
            ctx.stroke();
            // a small turning arrow
            ctx.strokeStyle = this.onAccent;
            ctx.lineWidth = 2;
            ctx.lineCap = 'round';
            ctx.beginPath();
            ctx.arc(hw, hh, 5.5, -0.2 * Math.PI, 1.25 * Math.PI);
            ctx.stroke();
            ctx.beginPath();
            ctx.moveTo(hw + 1.2, hh - 7.6);
            ctx.lineTo(hw + 4.6, hh - 3.4);
            ctx.lineTo(hw + 7.6, hh - 7.2);
            ctx.stroke();
        }
        ctx.restore();
    }

    // ---------------------------------------------------------------- drawing and wiping

    beginStroke(pointer, p) {
        const erase = this.tool.mode === 'erase';
        this.current = {
            id: uuid(),
            pointer,
            type: erase ? ERASE : STROKE,
            color: erase ? 0 : this.tool.color,
            width: Math.min(MAX_WIDTH, this.tool.sizePx / this.view.s), // measured on screen, stored in board units
            pts: [],
            sent: 0,
            t0: performance.now(),
            lenPx: 0,
            lastX: p.x,
            lastY: p.y,
        };
        this.addPoint(p, true);
        this.invalidateLive();
        clearInterval(this.flushTimer);
        this.flushTimer = setInterval(() => this.flush(), FLUSH_MS);
    }

    addPoint(p, force = false) {
        const c = this.current;
        if (!c) return;
        const d = Math.hypot(p.x - c.lastX, p.y - c.lastY);
        if (!force && d < MIN_DIST_PX) return;
        c.lenPx += d;
        c.lastX = p.x;
        c.lastY = p.y;
        const v = this.view;
        const bx = Math.round(Math.min(Math.max((p.x - v.x) / v.s, 0), this.bw));
        const by = Math.round(Math.min(Math.max((p.y - v.y) / v.s, 0), this.bh));
        c.pts.push(bx, by);
        const n = c.pts.length >> 1;
        if (c.type === ERASE) this.wipeLive(c.pts, Math.max(n - 2, 0), n, c.width);

        if (n >= MAX_POINTS) {
            // Very long stroke: store this part and continue seamlessly with a new one.
            const pointer = c.pointer;
            this.endStroke(true);
            this.beginStroke(pointer, p);
        }
    }

    flush() {
        const c = this.current;
        if (!c) { clearInterval(this.flushTimer); return; }
        if (c.pts.length === c.sent || !this.isOnline()) return;
        const part = Uint16Array.from(c.pts.slice(c.sent));
        c.sent = c.pts.length;
        this.conn.send('StrokeProgress', c.id, c.type, c.color, c.width, toBase64(part)).catch(() => { });
    }

    endStroke(keep) {
        const c = this.current;
        if (!c) return;
        this.current = null;
        clearInterval(this.flushTimer);
        this.invalidateLive();

        if (!keep || c.pts.length === 0) {
            if (c.sent > 0 && this.isOnline()) this.conn.send('StrokeCancel', c.id).catch(() => { });
            if (c.type === ERASE) this.requestRender(); // bring back what was wiped
            return;
        }
        this.addOwn(makeAction(0, c.id, c.type, c.color, c.width, Uint16Array.from(c.pts)));
    }

    /** Adds an own action: visible at once, sent to the server, confirmed later. */
    addOwn(action) {
        this.known.add(action.clientId);
        this.pending.push(action);
        this.offlineRedo = [];
        if (this.review) {
            this.measureReview(); // it joins the preview
        } else {
            this.appendInk(action);
        }
        if (this.status === 'online') {
            this.serverUndo = true;
            this.serverRedo = false;
        }
        this.reportHistory();
        this.touched();
        this.savePending();
        if (this.canSend()) this.commit(action);
    }

    // ---------------------------------------------------------------- sync

    isOnline() {
        return !!this.conn && this.conn.state === 'Connected';
    }

    /** Own actions may go to the server: the board is open there and nothing waits for a decision. */
    canSend() {
        return this.isOnline() && this.status === 'online' && !this.review;
    }

    setStatus(status) {
        if (status === this.status) return;
        this.status = status;
        this.dotnet?.invokeMethodAsync('OnStatus', status).catch(() => { });
        this.reportHistory();
    }

    /** What the server says the own next "undo" and "redo" can do. */
    setHistory(canUndo, canRedo) {
        this.serverUndo = canUndo;
        this.serverRedo = canRedo;
        this.reportHistory();
    }

    /** Tells the page whether "undo" and "redo" have something to do right now. */
    reportHistory() {
        let canUndo = false, canRedo = false;
        if (this.review) {
            // decided as a whole: send or discard
        } else if (this.status !== 'online') {
            canUndo = this.pending.length > 0;
            canRedo = this.offlineRedo.length > 0;
        } else {
            canUndo = this.serverUndo || this.pending.length > 0;
            canRedo = this.serverRedo && this.pending.length === 0;
        }
        if (canUndo === this.canUndo && canRedo === this.canRedo) return;
        this.canUndo = canUndo;
        this.canRedo = canRedo;
        this.dotnet?.invokeMethodAsync('OnHistory', canUndo, canRedo).catch(() => { });
    }

    /** The board is no longer ours to use: tell the page, stop trying to get back in. */
    close(reason) {
        if (this.closed) return;
        this.closed = true;
        clearTimeout(this.snapTimer);
        clearTimeout(this.pendTimer);
        store.del(store.BOARDS, this.boardId);
        store.del(store.PENDING, this.boardId);
        this.conn?.stop().catch(() => { });
        this.dotnet?.invokeMethodAsync('OnClosed', reason).catch(() => { });
    }

    setPeople(info) {
        if (!info) return;
        this.info = info;
        this.people = new Map(info.members.map(m => [m.id, m]));
        this.dotnet?.invokeMethodAsync('OnInfo', info).catch(() => { });
        if (this.status === 'online') this.saveSnapshot();
    }

    async connect() {
        if (this.connecting || this.disposed || this.closed) return;
        this.connecting = true;
        try {
            if (!this.conn) this.conn = this.buildConnection();
            while (!this.disposed && !this.closed) {
                try {
                    if (this.conn.state === 'Disconnected') {
                        if (this.status !== 'offline') this.setStatus('connecting'); // "offline" stays while trying again
                        await this.conn.start();
                    }
                    if (this.conn.state === 'Connected' && this.status !== 'online') await this.join();
                    return;
                } catch (err) {
                    if (this.closed || this.disposed) return;
                    // Refused by the server (not a member any more, board gone): no use trying again.
                    if (/HubException/.test(String(err?.message))) {
                        this.close(String(err.message).replace(/^.*HubException:\s*/, ''));
                        return;
                    }
                    this.setStatus('offline');
                    // Signed out on this device? Then the page has to send us to the start.
                    const me = await fetch('api/me').catch(() => null);
                    if (me && me.status === 401) { this.close(''); return; }
                    await new Promise(r => setTimeout(r, 2000));
                }
            }
        } finally {
            this.connecting = false;
        }
    }

    buildConnection() {
        const conn = new signalR.HubConnectionBuilder()
            .withUrl('hubs/board')
            .withAutomaticReconnect({ nextRetryDelayInMilliseconds: ctx => Math.min(500 * 2 ** ctx.previousRetryCount, 5000) })
            .configureLogging(signalR.LogLevel.Warning)
            .build();

        // While a join is running, events are held back and applied to the fresh state afterwards.
        const on = (name, handler) => conn.on(name, (...args) => {
            if (this.joining) this.joining.push(() => handler(...args));
            else handler(...args);
        });
        on('actionAdded', dto => this.addFromServer(dto));
        on('actionRemoved', seq => this.removeAction(seq));
        on('strokeProgress', (id, type, color, width, points, author) => this.onStrokeProgress(id, type, color, width, points, author));
        on('strokeCancel', id => this.dropRemote(id, true));
        on('boardInfo', info => this.setPeople(info));
        conn.on('boardClosed', reason => this.close(reason));

        conn.onreconnecting(() => {
            this.setStatus('connecting');
            this.clearRemote();
            // A short gap is just "connecting"; after a moment it is called what it is.
            setTimeout(() => { if (this.status === 'connecting' && conn.state !== 'Connected') this.setStatus('offline'); }, 2500);
        });
        conn.onreconnected(() => this.join().catch(err => {
            if (/HubException/.test(String(err?.message))) this.close(String(err.message).replace(/^.*HubException:\s*/, ''));
            else conn.stop();
        }));
        conn.onclose(() => { this.setStatus('offline'); this.clearRemote(); if (!this.disposed && !this.closed) setTimeout(() => this.connect(), 1000); });
        return conn;
    }

    /** Opens the board: takes over the server's complete current state. */
    async join() {
        const held = this.joining = [];
        try {
            const res = await this.conn.invoke('Join', this.boardId);
            this.setPeople(res.info);
            if (res.width !== this.bw || res.height !== this.bh) {
                this.bw = res.width;
                this.bh = res.height;
                this.layout();
            }

            // Did anybody change the board since this device saw it last? Own actions that reached
            // the server just before the connection broke do not count.
            const key = `${res.frozenSeq}:${res.chunks.join(',')}`;
            const mine = new Set(this.pending.map(a => a.clientId));
            const theirs = res.actions.filter(d => !mine.has(d.clientId));
            const unchanged = this.haveState
                ? key === this.baseKey && theirs.length === this.actions.length && theirs.every((d, i) => d.seq === this.actions[i].seq)
                : theirs.length === 0 && res.chunks.length === 0;

            if (key !== this.baseKey) {
                const parts = await Promise.all(res.chunks.map(n => this.loadChunk(n)));
                this.base = parts.flat();
                this.baseKey = key;
            }
            this.chunkNumbers = res.chunks;

            this.actions = res.actions.map(d => makeAction(d.seq, d.clientId, d.type, d.color, d.width, fromBase64(d.points)));
            this.known = new Set(this.actions.map(a => a.clientId));
            this.haveState = true;
            // Own actions the server already has are no longer pending.
            this.pending = this.pending.filter(a => !this.known.has(a.clientId));
            for (const a of this.pending) this.known.add(a.clientId);
            this.offlineRedo = [];
            // Pictures that could not be loaded get another try.
            for (const [id, im] of this.images) if (im.failed) this.images.delete(id);
            this.orderDirty = false;
            this.serverUndo = res.canUndo;
            this.serverRedo = res.canRedo;
            if (this.review) {
                if (this.pending.length === 0) { this.review = null; this.reportReview(); }
                else this.measureReview();
            } else if (this.pending.length > 0 && !unchanged) {
                this.beginReview();
            }
            this.listChanged();
        } finally {
            if (this.joining === held) this.joining = null;
        }
        for (const event of held) event();
        this.setStatus('online');
        this.reportHistory();
        this.writeSnapshot();
        this.savePending();
        // Keeps the copy of the profile fresh that the app starts with when there is no connection.
        fetch('api/me').catch(() => { });
        // Changes made while the connection was away go out now, unless they wait in the preview.
        this.sendPending();
    }

    /** Sends the unsent own actions in their order; pictures made offline are uploaded first. */
    async sendPending() {
        if (this.sendingAll) return;
        this.sendingAll = true;
        try {
            for (const action of [...this.pending]) {
                if (!this.canSend()) return;
                if (!this.pending.includes(action)) continue;
                if (action.jpeg && !(await this.uploadLocal(action))) {
                    if (action.jpeg) return; // no connection: try again when it is back
                    continue;                // refused by the server: dropped
                }
                this.commit(action);
            }
        } finally {
            this.sendingAll = false;
        }
    }

    /**
     * Uploads the file of a picture that was placed offline and puts the id the server gave it
     * into the action. @returns {Promise<boolean>} true if the action can be sent now
     */
    async uploadLocal(action) {
        let response;
        try {
            response = await fetch(`api/boards/${this.boardId}/images`, { method: 'POST', body: new Blob([action.jpeg], { type: 'image/jpeg' }), headers: { 'Content-Type': 'image/jpeg' } });
        } catch {
            return false;
        }
        if (!this.pending.includes(action)) return false;
        if (!response.ok) {
            // The server does not take this picture: without it the action is worth nothing.
            if (response.status >= 400 && response.status < 500 && response.status !== 401 && response.status !== 429) {
                this.pending = this.pending.filter(a => a !== action);
                this.known.delete(action.clientId);
                action.jpeg = null;
                this.pendingChanged();
            }
            return false;
        }
        const { id } = await response.json();
        keepPicture(this.boardId, id, new Blob([action.jpeg], { type: 'image/jpeg' }));
        const picture = this.images.get(action.image);
        if (picture) this.images.set(id, picture);
        new Uint8Array(action.pts.buffer, action.pts.byteOffset + 8, 16).set(uuidBytes(id));
        action.image = id;
        action.jpeg = null;
        this.savePending();
        return true;
    }

    commit(action) {
        if (!this.canSend() || action.sending || action.jpeg) return;
        action.sending = true;
        this.conn.invoke('Commit', {
            clientId: action.clientId,
            type: action.type,
            color: action.color,
            width: action.width,
            points: toBase64(action.pts),
        }).then(seq => {
            action.sending = false;
            this.acknowledge(action, seq);
        }).catch(err => {
            action.sending = false;
            // Rejected by the server (not a connection problem): the action is dropped.
            if (/HubException/.test(String(err?.message))) {
                this.pending = this.pending.filter(a => a !== action);
                this.known.delete(action.clientId);
                this.pendingChanged();
            }
        });
    }

    acknowledge(action, seq) {
        const i = this.pending.indexOf(action);
        if (i < 0) return;
        this.pending.splice(i, 1);
        action.seq = seq;
        const atEnd = this.insertSorted(action);
        // The bitmap is still right unless somebody else's action got in between.
        if (!atEnd || i > 0 || this.orderDirty) this.listChanged();
        if (this.pending.length === 0) this.orderDirty = false;
        this.serverUndo = true;
        this.serverRedo = false;
        this.reportHistory();
        this.saveSnapshot();
        this.savePending();
    }

    /** @returns {boolean} true if the action is now the last confirmed one */
    insertSorted(action) {
        const list = this.actions;
        let i = list.length;
        while (i > 0 && list[i - 1].seq > action.seq) i--;
        list.splice(i, 0, action);
        return i === list.length - 1;
    }

    /** An action made by somebody else, or an own one brought back by "redo". */
    addFromServer(dto) {
        const live = this.remote.get(dto.clientId);
        if (live) {
            this.remote.delete(dto.clientId);
            this.invalidateLive();
        }
        if (this.known.has(dto.clientId)) return;
        this.known.add(dto.clientId);
        const action = makeAction(dto.seq, dto.clientId, dto.type, dto.color, dto.width, fromBase64(dto.points));
        const atEnd = this.insertSorted(action);
        this.touched();
        this.saveSnapshot();
        if (!atEnd) { this.listChanged(); return; }
        // Drawn on top of own unconfirmed actions for now; put in order once those are confirmed.
        if (this.pending.length > 0) this.orderDirty = true;
        this.appendInk(action);
    }

    removeAction(seq) {
        const i = this.actions.findIndex(a => a.seq === seq);
        if (i < 0) return;
        this.known.delete(this.actions[i].clientId);
        this.actions.splice(i, 1);
        this.touched();
        this.saveSnapshot();
        this.listChanged();
    }

    onStrokeProgress(id, type, color, width, points, author) {
        if (this.known.has(id)) return;
        let r = this.remote.get(id);
        if (!r) {
            r = { type, color, width, author, pts: [], seen: 0 };
            this.remote.set(id, r);
        }
        const part = fromBase64(points);
        const before = r.pts.length >> 1;
        for (let i = 0; i < part.length; i++) r.pts.push(part[i]);
        r.seen = performance.now();
        // A sponge piece starts at the last point of the previous piece.
        if (r.type === ERASE) this.wipeLive(r.pts, Math.max(before - 1, 0), r.pts.length >> 1, r.width);
        this.invalidateLive();
        this.pruneRemote();
    }

    dropRemote(id, cancelled) {
        const r = this.remote.get(id);
        if (!r) return;
        this.remote.delete(id);
        if (r.type === ERASE && cancelled) this.requestRender(); // bring back what was wiped
        this.invalidateLive();
    }

    clearRemote() {
        for (const id of [...this.remote.keys()]) this.dropRemote(id, true);
    }

    /** Drops strokes in progress whose author vanished without finishing or cancelling. */
    pruneRemote() {
        const now = performance.now();
        for (const [id, r] of this.remote) {
            if (now - r.seen > 15000) this.dropRemote(id, true);
        }
    }
}
