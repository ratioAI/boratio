// @ts-check
// Small helpers for the pages: things only the browser can do.

import * as store from './store.js';

const AVATAR_SIDE = 320;

/** The boards that have changes made offline which are not sent yet. */
export async function unsentBoards() {
    return (await store.keys(store.PENDING)).map(Number).filter(Number.isFinite);
}

/** Forgets everything kept for offline use: the profile was signed out on this device. */
export async function clearOffline() {
    await store.clear();
    try {
        for (const name of await caches.keys()) if (name.startsWith('boratio')) await caches.delete(name);
    } catch { /* no cache storage here (plain HTTP) */ }
}

/** Copies text. navigator.clipboard only exists on HTTPS pages; the fallback also works in the WLAN. */
export async function copyText(text) {
    try {
        if (navigator.clipboard && window.isSecureContext) {
            await navigator.clipboard.writeText(text);
            return true;
        }
    } catch { /* fall through */ }
    const area = document.createElement('textarea');
    area.value = text;
    area.setAttribute('readonly', '');
    area.style.cssText = 'position:fixed;left:0;top:0;opacity:0;font-size:16px';
    document.body.append(area);
    area.select();
    area.setSelectionRange(0, text.length);
    let ok = false;
    try { ok = document.execCommand('copy'); } catch { /* not allowed */ }
    area.remove();
    return ok;
}

/** What follows the "#" in the address (the recovery code from a scanned QR code); removed afterwards. */
export function takeHash() {
    const hash = decodeURIComponent(location.hash.replace(/^#/, ''));
    if (hash) history.replaceState(null, '', location.pathname + location.search);
    return hash;
}

/**
 * An address under which the picture chosen in a file input can be shown before it is stored.
 * @param {HTMLInputElement} input  @param {string | null} previous address to give back
 */
export function previewPicture(input, previous) {
    if (previous) URL.revokeObjectURL(previous);
    const file = input.files?.[0];
    return file ? URL.createObjectURL(file) : null;
}

/**
 * Takes the picture chosen in a file input, cuts the middle square out of it, shrinks it and
 * stores it as the profile picture. Returns the new profile, or null if that did not work.
 * @param {HTMLInputElement} input
 */
export async function uploadAvatar(input) {
    const file = input.files?.[0];
    input.value = '';
    if (!file) return null;
    try {
        const bitmap = await loadImage(file);
        const side = Math.min(bitmap.width, bitmap.height);
        const canvas = document.createElement('canvas');
        canvas.width = canvas.height = AVATAR_SIDE;
        const ctx = /** @type {CanvasRenderingContext2D} */ (canvas.getContext('2d'));
        ctx.fillStyle = '#fff';
        ctx.fillRect(0, 0, AVATAR_SIDE, AVATAR_SIDE);
        ctx.drawImage(bitmap, (bitmap.width - side) / 2, (bitmap.height - side) / 2, side, side, 0, 0, AVATAR_SIDE, AVATAR_SIDE);
        const blob = await new Promise(res => canvas.toBlob(res, 'image/jpeg', 0.86));
        if (!blob) return null;
        const response = await fetch('api/me/avatar', { method: 'PUT', body: blob, headers: { 'Content-Type': 'image/jpeg' } });
        return response.ok ? await response.text() : null;
    } catch {
        return null;
    }
}

/** Decodes a picture file from the gallery; the result can be drawn on a canvas. */
export async function loadImage(file) {
    // createImageBitmap respects the rotation stored by phone cameras.
    if ('createImageBitmap' in window) {
        try { return await createImageBitmap(file, { imageOrientation: 'from-image' }); } catch { /* try the old way */ }
    }
    const url = URL.createObjectURL(file);
    try {
        const img = new Image();
        img.src = url;
        await img.decode();
        return img;
    } finally {
        URL.revokeObjectURL(url);
    }
}

/** Puts the cursor into an input (after a sheet has opened). */
export function focus(element) {
    try { element?.focus({ preventScroll: true }); } catch { /* gone */ }
}

// Sheets sit above the on-screen keyboard: --kb is the height the keyboard covers.
if (window.visualViewport) {
    const vv = window.visualViewport;
    const update = () => {
        const covered = Math.max(0, window.innerHeight - vv.height - vv.offsetTop);
        document.documentElement.style.setProperty('--kb', `${Math.round(covered)}px`);
    };
    vv.addEventListener('resize', update);
    vv.addEventListener('scroll', update);
    update();
}
