// End-to-end check: two headless browser pages ("phones") with their own profiles on the same board.
// Usage: node live-drawing.mjs <server url> <folder for screenshots> [demo]
// The server must run with an empty data folder. Browser path: environment variable BROWSER_EXE.
// With "demo" the short visit to the public demo runs instead (server started with --Boratio:Demo true).
import { spawn } from 'node:child_process';
import { writeFileSync, existsSync } from 'node:fs';
import net from 'node:net';
import path from 'node:path';

const [, , baseUrl, outDir, scenario] = process.argv;
const PORT = 9333;
// Time limits are set for a desk PC; hosted CI runners are several times slower (E2E_TIME_FACTOR).
const SLOW = Number(process.env.E2E_TIME_FACTOR ?? 1);

// Phone A reaches the server through this little relay, so the test can cut its connection
// (and only its connection) and bring it back.
const relay = {
    port: 5097, server: null, sockets: new Set(),
    url: () => `http://127.0.0.1:${relay.port}/`,
    up: () => new Promise((resolve, reject) => {
        const target = new URL(baseUrl);
        relay.server = net.createServer(client => {
            const upstream = net.connect(Number(target.port), target.hostname);
            const end = () => { client.destroy(); upstream.destroy(); relay.sockets.delete(client); relay.sockets.delete(upstream); };
            for (const s of [client, upstream]) { relay.sockets.add(s); s.on('error', end); s.on('close', end); }
            client.pipe(upstream);
            upstream.pipe(client);
        });
        relay.server.on('error', reject);
        relay.server.listen(relay.port, '127.0.0.1', resolve);
    }),
    down: () => new Promise(resolve => {
        const server = relay.server;
        relay.server = null;
        server.close(() => resolve());
        for (const s of [...relay.sockets]) s.destroy();
    }),
};
const edge = [process.env.BROWSER_EXE ?? '', 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe', 'C:/Program Files/Microsoft/Edge/Application/msedge.exe',
    'C:/Program Files/Google/Chrome/Application/chrome.exe'].find(existsSync);
if (!edge) throw new Error('no browser found');

const browser = spawn(edge, ['--headless=new', `--remote-debugging-port=${PORT}`, `--user-data-dir=${path.join(outDir, 'profile')}`,
    '--window-size=400,800', '--no-first-run', '--disable-gpu', 'about:blank'], { stdio: 'ignore' });
const sleep = ms => new Promise(r => setTimeout(r, ms));
const results = [];
const check = (name, ok, detail = '') => { results.push(!!ok); console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? '  [' + detail + ']' : ''}`); };

async function waitFor(fn, what, ms = 20000) {
    const end = Date.now() + ms;
    for (;;) {
        try { const v = await fn(); if (v) return v; } catch { }
        if (Date.now() > end) throw new Error('timeout: ' + what);
        await sleep(150);
    }
}

class Page {
    static async open(url, dark = false) {
        // Each page gets its own window, so both stay visible and keep rendering (like two phones).
        const version = await (await fetch(`http://127.0.0.1:${PORT}/json/version`)).json();
        const bws = new WebSocket(version.webSocketDebuggerUrl);
        await new Promise((res, rej) => { bws.onopen = res; bws.onerror = rej; });
        // ... and its own browser context, so each has its own cookies and thus its own profile.
        const call = (id, method, params) => new Promise(res => {
            bws.onmessage = m => { const d = JSON.parse(m.data); if (d.id === id) res(d.result); };
            bws.send(JSON.stringify({ id, method, params }));
        });
        const { browserContextId } = await call(1, 'Target.createBrowserContext', {});
        const { targetId } = await call(2, 'Target.createTarget', { url: 'about:blank', newWindow: true, browserContextId });
        bws.close();
        const p = new Page();
        p.errors = [];
        p.id = 0;
        p.waiting = new Map();
        p.ws = new WebSocket(`ws://127.0.0.1:${PORT}/devtools/page/${targetId}`);
        await new Promise((res, rej) => { p.ws.onopen = res; p.ws.onerror = rej; });
        p.ws.onmessage = m => {
            const d = JSON.parse(m.data);
            if (d.id && p.waiting.has(d.id)) { p.waiting.get(d.id)(d); p.waiting.delete(d.id); }
            if (d.method === 'Runtime.exceptionThrown') p.errors.push(d.params.exceptionDetails.exception?.description ?? d.params.exceptionDetails.text);
            if (d.method === 'Runtime.consoleAPICalled' && d.params.type === 'error') p.errors.push(d.params.args.map(a => a.value ?? a.description).join(' '));
        };
        await p.send('Runtime.enable');
        await p.send('Page.enable');
        await p.send('Emulation.setDeviceMetricsOverride', { width: 390, height: 780, deviceScaleFactor: 2, mobile: true });
        await p.send('Emulation.setTouchEmulationEnabled', { enabled: true, maxTouchPoints: 5 });
        await p.send('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-color-scheme', value: dark ? 'dark' : 'light' }] });
        await p.send('Page.navigate', { url });
        return p;
    }
    send(method, params = {}, timeout = 10000) {
        const id = ++this.id;
        return new Promise((res, rej) => {
            const timer = setTimeout(() => rej(new Error('no answer: ' + method)), timeout);
            this.waiting.set(id, d => { clearTimeout(timer); d.error ? rej(new Error(method + ': ' + d.error.message)) : res(d.result); });
            this.ws.send(JSON.stringify({ id, method, params }));
        });
    }
    async eval(expr, timeout) {
        const r = await this.send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true }, timeout);
        if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description ?? 'eval failed');
        return r.result.value;
    }
    online() { return waitFor(() => this.eval(`!!document.querySelector('.b-sheet') && !document.querySelector('.status-pill')`), 'online'); }
    has(selector) { return this.eval(`!!document.querySelector(${JSON.stringify(selector)})`); }
    text(selector) { return this.eval(`document.querySelector(${JSON.stringify(selector)})?.textContent.trim() ?? ''`); }
    path() { return this.eval('location.pathname'); }
    /** clicks the first element matching the selector */
    tap(selector) {
        return this.eval(`(() => { const e = document.querySelector(${JSON.stringify(selector)}); if (!e || e.disabled) return false; e.click(); return true; })()`);
    }
    /** types into an input the way a keyboard does */
    async type(selector, text) {
        await waitFor(() => this.has(selector), selector);
        await this.eval(`document.querySelector(${JSON.stringify(selector)}).focus()`);
        await this.send('Input.insertText', { text });
        await sleep(80);
    }
    /** number of non-transparent pixels on canvas i (0 = ink, 1 = live) */
    pixels(i) {
        return this.eval(`(() => { const c = document.querySelectorAll('canvas')[${i}]; const d = c.getContext('2d').getImageData(0, 0, c.width, c.height).data; let n = 0; for (let i = 3; i < d.length; i += 4) if (d[i]) n++; return n; })()`);
    }
    sheet() { return this.eval(`(() => { const r = document.querySelector('.b-sheet').getBoundingClientRect(); return { x: r.x, y: r.y, w: r.width, h: r.height }; })()`); }
    touch(type, points) {
        return this.send('Input.dispatchTouchEvent', { type, touchPoints: points.map(([x, y], id) => ({ x, y, id })) });
    }
    /** drags one finger along the given points */
    async drag(points, pause = 10) {
        await this.touch('touchStart', [points[0]]);
        for (const p of points.slice(1)) { await this.touch('touchMove', [p]); await sleep(pause); }
        await this.touch('touchEnd', []);
    }
    /** clicks the button with this label (its text or its aria-label); the topmost one if there are several */
    click(label) {
        return this.eval(`(() => { const b = [...document.querySelectorAll('button')].filter(x => x.textContent.trim() === ${JSON.stringify(label)} || x.getAttribute('aria-label') === ${JSON.stringify(label)}).pop(); if (!b || b.disabled) return false; b.click(); return true; })()`);
    }
    disabled(label) {
        return this.eval(`[...document.querySelectorAll('button')].find(x => x.getAttribute('aria-label') === ${JSON.stringify(label)}).disabled`);
    }
    /** goes through the welcome page */
    async register(name) {
        await this.type('.welcome input[type=text]', name);
        await this.click('Los geht’s');
        await waitFor(() => this.has('.home-bar'), 'start page of ' + name);
    }
    /** waits until the ink bitmap is sharp (rendered for the current view) and unchanged for a moment */
    async settled() {
        let last = -1, same = 0;
        for (let i = 0; i < 200; i++) {
            // pictures still on their way count as "not yet sharp"
            const t = await this.eval(`Number(document.querySelector('.b-host').dataset.loading ?? 0) > 0 ? 'loading' : document.querySelector('.b-ink').style.transform`);
            const n = await this.pixels(0);
            const sharp = t === '' || (/scale\(1\)$/.test(t) && /translate\(0px(, 0px)?\)/.test(t));
            same = sharp && n === last ? same + 1 : 0;
            last = n;
            if (same >= 2) return n;
            await sleep(60);
        }
        throw new Error('ink did not settle');
    }
    /** chooses a file in a file input, like picking a picture from the gallery */
    async chooseFile(selector, file) {
        const { root } = await this.send('DOM.getDocument');
        const { nodeId } = await this.send('DOM.querySelector', { nodeId: root.nodeId, selector });
        await this.send('DOM.setFileInputFiles', { nodeId, files: [file] });
    }
    /** colour of the ink bitmap at a screen position, as [r, g, b, a] */
    inkAt(x, y) {
        return this.eval(`(() => { const c = document.querySelector('.b-ink'); const k = c.width / c.getBoundingClientRect().width; return [...c.getContext('2d').getImageData(Math.round(${x} * k), Math.round(${y} * k), 1, 1).data]; })()`);
    }
    async shot(name) {
        const r = await this.send('Page.captureScreenshot', { format: 'png' });
        writeFileSync(path.join(outDir, name), Buffer.from(r.data, 'base64'));
    }
}

const line = (x0, y0, x1, y1, steps = 16) => Array.from({ length: steps + 1 }, (_, i) => [x0 + (x1 - x0) * i / steps, y0 + (y1 - y0) * i / steps]);

const shown = (page, selector) => page.eval(`getComputedStyle(document.querySelector(${JSON.stringify(selector)})).display !== 'none'`);

// --- the public demo: one tap leads to a board that is not empty, and nothing can be uploaded
if (scenario === 'demo') {
    let visitor;
    try {
        await waitFor(async () => (await fetch(`http://127.0.0.1:${PORT}/json/version`)).ok, 'browser');
        visitor = await Page.open(baseUrl);
        await waitFor(() => visitor.has('.demo-start'), 'welcome page of the demo');
        check('the welcome page offers no profile picture in the demo', !(await shown(visitor, '.profile-face')));
        await visitor.shot('demo-1-welcome.png');

        await visitor.click('Demo ausprobieren');
        await waitFor(async () => (await visitor.path()).startsWith('/board/'), 'demo board');
        await visitor.online();
        const welcome = await visitor.settled();
        check('the demo starts on a board with the welcome drawing', welcome > 0, `${welcome} px`);
        check('the board says that it is a demo', /Demo/.test(await visitor.text('.demo-note')), await visitor.text('.demo-note'));
        check('pictures cannot be added in the demo', !(await shown(visitor, '.file-tool')));
        await visitor.shot('demo-2-board.png');

        await visitor.click('Verstanden');
        await waitFor(async () => !(await visitor.has('.demo-note')), 'note closed');
        const s = await visitor.sheet();
        await visitor.drag(line(s.x + s.w * 0.2, s.y + s.h * 0.75, s.x + s.w * 0.8, s.y + s.h * 0.8));
        const drawn = await visitor.settled();
        check('the guest can draw', drawn > welcome, `${welcome} -> ${drawn} px`);
        await visitor.shot('demo-3-drawn.png');

        await visitor.eval(`location.assign('/profil')`);
        await waitFor(() => visitor.has('.recovery'), 'profile page');
        check('the guest has a name', /^Gast \d{4}$/.test(await visitor.eval(`document.querySelector('.profile input[type=text]').value`)));
        check('the profile offers no picture in the demo', !(await shown(visitor, '.face-pick')));
        check('no script errors', visitor.errors.length === 0, visitor.errors.join(' | ').slice(0, 600));

        // the demo restarts with an empty data folder: the server no longer knows this device
        const keptBoards = () => visitor.eval(`new Promise(done => { const open = indexedDB.open('boratio'); open.onsuccess = () => { const keys = open.result.transaction('boards').objectStore('boards').getAllKeys(); keys.onsuccess = () => done(keys.result.length); }; })`);
        check('the device keeps the board for offline use', (await keptBoards()) === 1);
        await visitor.send('Network.clearBrowserCookies');
        await visitor.eval(`location.assign('/')`);
        await waitFor(async () => (await visitor.path()) === '/willkommen' && await visitor.has('.demo-start'), 'welcome page again');
        await waitFor(async () => (await keptBoards()) === 0, 'offline store emptied').catch(() => { });
        check('a device the server no longer knows forgets what it kept', (await keptBoards()) === 0);
    } catch (e) {
        check('run completed', false, String(e));
        if (visitor) console.log('errors:', visitor.errors, '\nbody:', await visitor.eval('document.body.innerText.slice(0, 400)').catch(String));
    } finally {
        browser.kill();
    }
    process.exit(results.every(Boolean) ? 0 : 1);
}

let a, b, c;
try {
    await waitFor(async () => (await fetch(`http://127.0.0.1:${PORT}/json/version`)).ok, 'browser');
    await relay.up();
    a = await Page.open(relay.url());
    b = await Page.open(baseUrl, true);

    // --- profiles: without one, the app asks for a name
    await waitFor(async () => (await a.path()) === '/willkommen', 'welcome page');
    await a.register('Anna');
    await b.register('Ben');
    check('a new device gets a profile by entering a name', (await a.text('.hello')) === 'Hallo Anna' && (await b.text('.hello')) === 'Hallo Ben');
    check('a new profile has no boards', await a.has('.empty') && !(await a.has('.board-card')));

    // --- Anna creates a board, Ben joins with the invite code
    await a.click('Neues Board');
    await a.type('.sheet input', 'Testboard');
    await a.click('Board erstellen');
    await a.online();
    const boardPath = await a.path();
    await a.tap('.menu-toggle');
    await sleep(450);
    await a.shot('0-menu.png');
    check('the board info shows name and the only member', (await a.text('.board-menu h1')) === 'Testboard' && (await a.text('.menu-sub')) === 'Nur du');
    await a.click('Einladen');
    const invite = await waitFor(async () => { const c = await a.text('.invite-code'); return /^[2-9A-Z]{4}-[2-9A-Z]{4}$/.test(c) ? c : ''; }, 'invite code');
    await a.click('Schließen');
    await b.click('Code eingeben');
    await b.type('.sheet input', 'XXXX-YYYY');
    await b.click('Beitreten');
    await waitFor(() => b.has('.form-error'), 'error for a wrong code');
    check('a wrong invite code is refused with a message', (await b.path()) === '/');
    await b.eval(`document.querySelector('.sheet input').select()`);
    await b.type('.sheet input', invite.toLowerCase());
    await b.click('Beitreten');
    await b.online();
    check('the invite code leads into the same board', (await b.path()) === boardPath, invite);
    check('both pages load and connect', true);

    // --- presence
    await waitFor(() => a.has('.here-dot'), 'presence dot on A');
    await a.tap('.menu-toggle');
    await sleep(450);
    check('Anna sees that Ben is in the board', (await a.text('.menu-sub')) === '2 Mitglieder · Ben ist gerade hier', await a.text('.menu-sub'));
    await a.tap('.catcher');
    await sleep(450);
    check('tapping beside the board info closes it', !(await a.has('.board-menu.is-open')));
    const both = async (name) => {
        const [x, y] = [await a.settled(), await b.settled()];
        check(name, x === y, `A ${x} px, B ${y} px`);
        return x;
    };

    const s0 = await a.sheet();
    check('board is shown whole and centered', s0.w > 300 && s0.w <= 390 && Math.abs(s0.x + s0.w / 2 - 195) < 1, JSON.stringify(s0));
    check('nothing to undo or redo on a fresh board', await a.disabled('Rückgängig') && await a.disabled('Wiederholen'));

    // --- pen: B sees the stroke while A is still drawing
    await a.touch('touchStart', [[80, 200]]);
    for (let i = 1; i <= 20; i++) { await a.touch('touchMove', [[80 + i * 11, 200 + Math.sin(i / 3) * 40]]); await sleep(12); }
    const liveMid = await waitFor(() => b.pixels(1), 'live stroke on B', 5000).catch(() => 0);
    check('B sees the stroke while A is still drawing', liveMid > 0, `live px ${liveMid}`);
    check('...with a name tag at its end', (await b.text('.b-tag')) === 'Anna');
    check('...and it is not stored yet', (await b.pixels(0)) === 0);
    await a.touch('touchEnd', []);
    await waitFor(() => b.pixels(0), 'committed stroke on B', 5000).catch(() => 0);
    const afterStroke = await both('finished stroke looks the same on both');
    check('live layers are clear again and the name tag is gone', (await a.pixels(1)) === 0 && (await b.pixels(1)) === 0 && !(await b.has('.b-tag')));
    check('undo is available now', !(await a.disabled('Rückgängig')));

    // --- B draws a thick red line crossing it
    check('colours and widths are hidden until the pen is tapped', !(await b.has('.tool-options.is-open')));
    await b.click('Stift');
    await sleep(350);
    check('tapping the pen shows colours and widths', await b.has('.tool-options.is-open'));
    await b.eval(`document.querySelectorAll('.swatch')[2].click(), document.querySelectorAll('.size')[3].click()`);
    await sleep(150);
    await b.shot('1a-palette-dark.png');
    await b.click('Stift');
    await sleep(350);
    check('tapping the pen again hides them', !(await b.has('.tool-options.is-open')));
    await b.drag(line(60, 330, 330, 330));
    await waitFor(async () => (await a.pixels(0)) > afterStroke, 'stroke from B on A', 5000).catch(() => 0);
    const twoStrokes = await both('stroke from B arrives on A');
    await a.shot('1-two-strokes.png');

    // --- sponge on A wipes a vertical band through both strokes, live on B
    await a.click('Schwamm');
    await sleep(350);
    check('choosing the sponge shows its sizes', await a.has('.tool-options.is-open .ring'));
    await a.click('Schwamm');
    await sleep(350);
    await a.touch('touchStart', [[195, 120]]);
    for (const p of line(195, 120, 195, 300, 12).slice(1)) { await a.touch('touchMove', [p]); await sleep(12); }
    const midWipe = await waitFor(async () => { const n = await b.pixels(0); return n < twoStrokes ? n : 0; }, 'live wipe on B', 5000).catch(() => 0);
    check('B sees the sponge wiping while A is still wiping', midWipe > 0 && midWipe < twoStrokes, `${twoStrokes} -> ${midWipe} px`);
    for (const p of line(195, 300, 195, 420, 8).slice(1)) { await a.touch('touchMove', [p]); await sleep(12); }
    await a.touch('touchEnd', []);
    await sleep(300);
    const wiped = await both('sponge trail looks the same on both');
    check('the sponge wiped parts of both strokes, not whole strokes', wiped < twoStrokes - 300 && wiped > twoStrokes * 0.5, `${twoStrokes} -> ${wiped} px`);
    await a.shot('2-wiped.png');

    // --- undo / redo of the sponge trail
    check('undo button works', await a.click('Rückgängig'));
    await sleep(300);
    check('undo brings back what the sponge wiped', (await both('undo looks the same on both')) === twoStrokes);
    check('redo is available after undo', !(await a.disabled('Wiederholen')));
    await a.click('Wiederholen');
    await sleep(300);
    check('redo wipes again', (await both('redo looks the same on both')) === wiped);
    check('redo is used up', await a.disabled('Wiederholen'));

    // --- undo only touches own actions: A takes back sponge and own stroke, B's line stays
    await a.click('Rückgängig');
    await sleep(200);
    await a.click('Rückgängig');
    await sleep(300);
    const onlyB = await both('after A took back everything of its own');
    check('B\'s stroke is still there, A\'s is gone', onlyB > 0 && onlyB < twoStrokes && await a.disabled('Rückgängig'), `${onlyB} px`);
    await a.click('Wiederholen');
    await sleep(200);
    await a.click('Wiederholen');
    await sleep(300);
    check('redo twice restores stroke and sponge trail', (await both('redo twice looks the same')) === wiped);

    // --- clear the board (with confirmation) and take that back
    await a.tap('.menu-toggle');
    await a.tap('.board-menu .btn.quiet');
    await waitFor(() => a.has('.sheet'), 'question before clearing');
    await a.click('Abbrechen');
    await sleep(300);
    check('declining the confirmation keeps the board', (await a.settled()) === wiped && !(await a.has('.sheet')));
    await a.tap('.menu-toggle');
    await a.tap('.board-menu .btn.quiet');
    await waitFor(() => a.has('.sheet'), 'question before clearing');
    await a.tap('.sheet .btn.danger');
    await sleep(500);
    check('clearing empties the board for everybody', (await both('cleared on both')) === 0);
    await b.drag(line(100, 500, 300, 520));
    await sleep(300);
    const afterClear = await both('drawing after the clear');
    await a.click('Rückgängig');
    await sleep(400);
    const unclear = await both('clear undone on both');
    check('undoing the clear brings everything back, newer strokes stay', unclear > wiped && unclear > afterClear, `${unclear} px`);

    // --- pictures: A picks one, moves, turns and resizes it, cancels; then places one for good
    const pictureFile = path.join(outDir, 'picture.png');
    writeFileSync(pictureFile, Buffer.from(await a.eval(`(() => {
        const c = document.createElement('canvas'); c.width = 300; c.height = 200;
        const x = c.getContext('2d'); x.fillStyle = '#e5383b'; x.fillRect(0, 0, 300, 200); x.fillStyle = '#1c7ed6'; x.fillRect(0, 0, 150, 200);
        return c.toDataURL('image/png').split(',')[1]; })()`), 'base64'));
    const noPicture = await both('before the picture');
    // where the picture's own colours (red and blue, not the frame or the handle) are on the overlay, in screen pixels
    const liveBox = () => a.eval(`(() => { const c = document.querySelectorAll('canvas')[1], d = c.getContext('2d').getImageData(0, 0, c.width, c.height).data;
        let x0 = 1e9, x1 = -1, y0 = 1e9, y1 = -1;
        for (let y = 0; y < c.height; y += 2) for (let x = 0; x < c.width; x += 2) {
            const i = (y * c.width + x) * 4;
            if (d[i + 3] === 255 && ((d[i] > 200 && d[i + 2] < 110) || (d[i + 2] > 180 && d[i] < 80))) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
        }
        return { x: (x0 + x1) / 4, y: (y0 + y1) / 4, w: (x1 - x0) / 2, h: (y1 - y0) / 2 }; })()`);

    await a.chooseFile('.file-tool input', pictureFile);
    await waitFor(() => a.has('.place-bar'), 'bar for placing the picture');
    await sleep(400);
    const box0 = await liveBox();
    check('a chosen picture lies on the middle of the board, ready to be placed', Math.abs(box0.x - 195) < 4 && box0.w > 200 && Math.abs(box0.w / box0.h - 1.5) < 0.05 && await a.has('.dock.is-away'), JSON.stringify(box0));
    check('...it is not on the board yet and nobody else sees it', (await a.pixels(0)) === noPicture && (await b.settled()) === noPicture);
    await a.shot('2a-placing.png');

    await a.drag(line(box0.x + box0.w / 2, box0.y + box0.h / 2, box0.x + box0.w * 0.4, box0.y + box0.h * 0.4));
    await sleep(100);
    const boxH = await liveBox();
    check('the round handle at the corner resizes it around its centre', Math.abs(boxH.w / box0.w - 0.8) < 0.03 && Math.abs(boxH.x - box0.x) < 3 && Math.abs(boxH.y - box0.y) < 3, JSON.stringify(boxH));

    await a.drag(line(195, 380, 155, 320));
    await sleep(100);
    const box1 = await liveBox();
    check('one finger moves the picture', Math.abs(box1.x - boxH.x + 40) < 4 && Math.abs(box1.y - boxH.y + 60) < 4 && Math.abs(box1.w - boxH.w) < 3, JSON.stringify(box1));

    await a.touch('touchStart', [[95, 320]]);
    await a.touch('touchStart', [[95, 320], [215, 320]]);
    for (let i = 1; i <= 10; i++) { await a.touch('touchMove', [[95 + i * 2, 320], [215 - i * 2, 320]]); await sleep(12); }
    await a.touch('touchEnd', []);
    await sleep(100);
    const box2 = await liveBox();
    check('two fingers resize it around their middle', Math.abs(box2.w / box1.w - 2 / 3) < 0.03 && Math.abs(box2.x - box1.x) < 4, `${box1.w} -> ${box2.w}`);

    await a.touch('touchStart', [[115, 320]]);
    await a.touch('touchStart', [[115, 320], [195, 320]]);
    for (let i = 1; i <= 12; i++) { const t = i / 12 * Math.PI / 2; await a.touch('touchMove', [[155 - 40 * Math.cos(t), 320 - 40 * Math.sin(t)], [155 + 40 * Math.cos(t), 320 + 40 * Math.sin(t)]]); await sleep(12); }
    await a.touch('touchEnd', []);
    await sleep(100);
    const box3 = await liveBox();
    check('two fingers turn it (a quarter turn swaps width and height)', Math.abs(box3.w - box2.h) < 4 && Math.abs(box3.h - box2.w) < 4, JSON.stringify(box3));
    check('moving, turning and resizing draw nothing', (await a.pixels(0)) === noPicture);
    await a.shot('2b-placing-turned.png');

    await a.click('Abbrechen');
    await sleep(400);
    check('cancelling takes the picture away again', !(await a.has('.place-bar')) && (await a.pixels(1)) === 0 && (await a.pixels(0)) === noPicture && !(await a.has('.dock.is-away')));

    await a.chooseFile('.file-tool input', pictureFile);
    await waitFor(() => a.has('.place-bar'), 'bar for placing the picture');
    await sleep(300);
    const spot = await liveBox();
    await a.click('Platzieren');
    await waitFor(async () => !(await a.has('.place-bar')), 'picture placed');
    await waitFor(async () => (await b.pixels(0)) > noPicture, 'picture on B', 8000).catch(() => 0);
    const withPicture = await both('a placed picture looks the same on both');
    const [left, right] = [await b.inkAt(spot.x - spot.w / 4, spot.y), await b.inkAt(spot.x + spot.w / 4, spot.y)];
    check('the picture arrives on the other device', withPicture > noPicture && left[2] > 180 && left[0] < 80 && right[0] > 180 && right[2] < 110, `left ${left} right ${right}`);
    check('...and the overlay is clear again', (await a.pixels(1)) === 0);
    await a.shot('2c-picture.png');

    // a placed picture is fixed: a finger on it draws instead of moving it
    await a.click('Stift');
    await sleep(350);
    await a.click('Stift');
    await a.drag(line(spot.x - 40, spot.y + 30, spot.x + 40, spot.y + 30));
    await sleep(300);
    await both('drawing on the picture');
    const stays = await b.inkAt(spot.x + spot.w / 4, spot.y);
    check('a placed picture cannot be moved any more', stays[0] > 180 && stays[2] < 110, `${stays}`);
    await a.click('Rückgängig');
    await sleep(300);

    // the sponge wipes the picture like anything else
    await b.click('Schwamm');
    await sleep(350);
    await b.click('Schwamm');
    await b.drag(line(spot.x, spot.y - spot.h / 2 - 20, spot.x, spot.y + spot.h / 2 + 20, 14));
    await sleep(400);
    const wipedPicture = await both('the sponge on the picture looks the same on both');
    const hole = await a.inkAt(spot.x, spot.y);
    check('the sponge wipes the part of the picture it passes over', wipedPicture < withPicture && hole[3] === 0 && (await a.inkAt(spot.x + spot.w / 4, spot.y))[3] === 255, `${withPicture} -> ${wipedPicture} px`);
    await a.shot('2d-picture-wiped.png');
    await b.click('Stift');
    await sleep(350);
    await b.click('Stift');

    // undo takes the own picture away, redo brings it back below the sponge trail
    await a.click('Rückgängig');
    await sleep(400);
    const pictureGone = await both('picture taken back on both');
    check('undo removes the own picture', pictureGone < wipedPicture && (await b.inkAt(spot.x + spot.w / 4, spot.y))[0] < 180, `${pictureGone} px`);
    await a.click('Wiederholen');
    await sleep(400);
    check('redo brings it back where it was', (await both('picture restored on both')) === wipedPicture);
    await a.click('Schwamm');
    await sleep(350);
    await a.click('Schwamm');

    // --- two fingers zoom on A, must not draw
    await a.click('Stift');
    await sleep(350);
    await a.click('Stift'); // hide the options again
    await a.touch('touchStart', [[150, 300]]);
    await a.touch('touchStart', [[150, 300], [250, 300]]);
    for (let i = 1; i <= 10; i++) { await a.touch('touchMove', [[150 - i * 10, 300], [250 + i * 10, 300]]); await sleep(16); }
    await a.touch('touchEnd', []);
    const s1 = await a.sheet();
    check('pinch zooms in', s1.w > s0.w * 2.5, `width ${Math.round(s0.w)} -> ${Math.round(s1.w)}`);
    await a.settled();
    await a.shot('3-zoomed.png');
    await a.touch('touchStart', [[190, 300]]);
    await a.touch('touchStart', [[190, 300], [200, 300]]);
    for (let i = 1; i <= 18; i++) { await a.touch('touchMove', [[190 - i * 10, 300], [200 + i * 10, 300]]); await sleep(8); }
    await a.touch('touchEnd', []);
    const s2 = await a.sheet();
    check('zoom stops at 10x', Math.abs(s2.w / s0.w - 10) < 0.01, `factor ${(s2.w / s0.w).toFixed(2)}`);
    await a.settled();

    // pen is measured on screen: a stroke drawn at 10x is tiny on the unzoomed device
    const bInk0 = await b.settled();
    await a.drag(line(100, 500, 300, 500, 20), 8);
    const bInk1 = await waitFor(async () => { const n = await b.pixels(0); return n !== bInk0 ? n : 0; }, 'zoomed stroke on B', 5000).catch(() => bInk0);
    check('stroke drawn at 10x is tiny on the unzoomed device', Math.abs(bInk1 - bInk0) > 0 && Math.abs(bInk1 - bInk0) < 500, `${bInk1 - bInk0} px`);
    check('the zoom chip shows the zoom factor', (await a.text('.zoom-chip')) === '10,0×' && await a.has('.zoom-chip.is-shown'), await a.text('.zoom-chip'));
    await a.tap('.zoom-chip');
    await sleep(200);
    check('tapping the zoom chip shows the whole board again', Math.abs((await a.sheet()).w - s0.w) < 0.5);
    await both('same picture after zooming and drawing zoomed in');

    // --- reload: everything comes back from the database
    const beforeReload = await a.settled();
    await b.send('Page.reload');
    await sleep(500);
    await b.online();
    check('everything survives a reload', (await b.settled()) === beforeReload, `${beforeReload} px`);
    check('undo survives a reload (redo is offered only after undo)', !(await a.disabled('Rückgängig')) && await b.disabled('Wiederholen'));

    // --- offline: A loses its connection, goes on drawing, and nothing changed meanwhile -> sent at once
    await sleep(2200); // the device keeps the state it has seen a moment after each change
    const worker = await waitFor(() => a.eval(`!!navigator.serviceWorker.controller`), 'service worker', 8000).catch(() => false);
    check('the app has a service worker (needed to start without a connection)', worker);
    const start0 = await both('before going offline');
    await relay.down();
    await waitFor(() => a.has('.status-pill'), 'A notices the lost connection');
    await a.drag(line(60, 560, 200, 580));
    await sleep(200);
    const offline1 = await a.settled();
    await waitFor(async () => /Offline/.test(await a.text('.status-pill')), 'A says it is offline', 8000).catch(() => 0);
    check('without a connection drawing goes on, and nothing reaches the others', offline1 > start0 && (await b.settled()) === start0 && /Offline/.test(await a.text('.status-pill')), await a.text('.status-pill'));
    await a.click('Rückgängig');
    await sleep(200);
    const offlineUndone = await a.settled();
    await a.click('Wiederholen');
    await sleep(200);
    check('undo and redo work offline for what was drawn offline', offlineUndone === start0 && (await a.settled()) === offline1 && await a.disabled('Wiederholen'));
    await relay.up();
    await a.online();
    await waitFor(async () => (await b.pixels(0)) > start0, 'offline stroke on B', 8000).catch(() => 0);
    check('back online with an unchanged board, the changes are sent without asking', (await both('after the short gap')) === offline1 && !(await a.has('.place-bar')));

    // --- offline for longer: stroke and picture on A, the app is closed and opened again, B draws meanwhile
    await sleep(2200);
    await relay.down();
    await waitFor(() => a.has('.status-pill'), 'A notices the lost connection');
    await a.drag(line(220, 560, 330, 575));
    await a.chooseFile('.file-tool input', pictureFile);
    await waitFor(() => a.has('.place-bar'), 'bar for placing the picture');
    await sleep(300);
    const offSpot = await liveBox();
    await a.drag(line(offSpot.x, offSpot.y, offSpot.x, offSpot.y - 140));
    await a.click('Platzieren');
    await waitFor(async () => !(await a.has('.place-bar')), 'picture placed offline');
    const offline2 = await a.settled();
    check('a picture can be placed without a connection', offline2 > offline1 && (await a.inkAt(offSpot.x - offSpot.w / 4, offSpot.y - 140))[2] > 180, `${offline1} -> ${offline2} px`);
    await b.drag(line(60, 595, 330, 600));
    await sleep(300);
    const bChanged = await b.settled();
    await sleep(500);

    await a.send('Page.reload');
    await waitFor(async () => await a.has('.b-sheet') && /Offline/.test(await a.text('.status-pill')), 'app started without a connection', 30000);
    await sleep(500);
    const reopened = await a.settled().catch(() => -1);
    check('the app starts without a connection and shows the last state with the unsent changes', reopened === offline2, `${offline2} vs ${reopened} px`);
    check('...including the name of the board', (await a.eval('document.title')).startsWith('Testboard'), await a.eval('document.title'));
    await a.shot('3a-offline.png');

    await relay.up();
    await waitFor(() => a.has('.place-bar'), 'preview of the unsent changes', 30000);
    await a.online();
    await sleep(400);
    check('back online after others changed the board, nothing is sent: a preview asks first',
        (await a.settled()) === bChanged && (await b.settled()) === bChanged && (await a.pixels(1)) > 0 && /2 Änderungen/.test(await a.text('.place-hint')), await a.text('.place-hint'));
    check('...and drawing tools make room for "Verwerfen" and "Absenden"', await a.has('.dock.is-away') && await a.disabled('Rückgängig'));
    await a.drag(line(120, 450, 150, 490));
    await sleep(150);
    await a.shot('3b-review.png');
    check('moving the preview sends nothing either', (await b.settled()) === bChanged);
    await a.click('Absenden');
    await waitFor(async () => !(await a.has('.place-bar')), 'changes sent');
    await waitFor(async () => (await b.pixels(0)) > bChanged, 'sent changes on B', 8000).catch(() => 0);
    await both('after sending the moved changes');
    const [movedLeft, movedRight, oldPlace] = [
        await b.inkAt(offSpot.x + 30 - offSpot.w / 4, offSpot.y - 100), await b.inkAt(offSpot.x + 30 + offSpot.w / 4, offSpot.y - 100),
        await b.inkAt(offSpot.x - offSpot.w / 2 + 8, offSpot.y - 140)];
    check('the changes arrive where the preview was moved to', movedLeft[2] > 180 && movedLeft[0] < 80 && movedRight[0] > 180 && movedRight[2] < 110 && !(oldPlace[2] > 180 && oldPlace[0] < 80), `left ${movedLeft} right ${movedRight} old ${oldPlace}`);
    check('the tools are back and the sent changes can be taken back', !(await a.has('.dock.is-away')) && !(await a.disabled('Rückgängig')));

    // --- discarding instead
    await sleep(2200);
    const beforeDiscard = await both('before the third gap');
    await relay.down();
    await waitFor(() => a.has('.status-pill'), 'A notices the lost connection');
    await a.drag(line(60, 140, 150, 145));
    await b.drag(line(200, 140, 330, 145));
    await sleep(300);
    const bAlone = await b.settled();
    await relay.up();
    await waitFor(() => a.has('.place-bar'), 'preview of the unsent change', 30000);
    await a.online();
    await a.click('Verwerfen');
    await waitFor(() => a.has('.sheet .btn.danger'), 'question before discarding');
    await a.tap('.sheet .btn.danger');
    await waitFor(async () => !(await a.has('.place-bar')), 'changes discarded');
    await sleep(300);
    check('discarded changes are gone and never reach the others', (await both('after discarding')) === bAlone && bAlone > beforeDiscard && (await a.pixels(1)) === 0);

    // --- a big board: 3000 more actions over a second connection of Anna, most of them end up frozen in chunks
    const N = 3000;
    const seedMs = await a.eval(`(async () => {
        const id = () => ([1e7]+-1e3+-4e3+-8e3+-1e11).replace(/[018]/g, c => (c ^ crypto.getRandomValues(new Uint8Array(1))[0] & 15 >> c / 4).toString(16));
        const conn = new signalR.HubConnectionBuilder().withUrl('/hubs/board').build();
        await conn.start();
        await conn.invoke('Join', Number(location.pathname.split('/').pop()));
        const t0 = performance.now();
        let seed = 7; const rnd = () => (seed = seed * 16807 % 2147483647) / 2147483647;
        for (let i = 0; i < ${N}; i++) {
            const pts = new Uint16Array(60);
            let x = 500 + rnd() * 11000, y = 500 + rnd() * 15000;
            for (let k = 0; k < 30; k++) { x = Math.min(12000, Math.max(0, x + (rnd() - 0.5) * 300)); y = Math.min(16000, Math.max(0, y + (rnd() - 0.5) * 300)); pts[2 * k] = x; pts[2 * k + 1] = y; }
            const u8 = new Uint8Array(pts.buffer);
            await conn.invoke('Commit', { clientId: id(), type: i % 25 === 24 ? 2 : 1, color: i % 10, width: i % 25 === 24 ? 400 : 20 + (i % 4) * 25, points: btoa(String.fromCharCode(...u8)) });
        }
        await conn.stop();
        return Math.round(performance.now() - t0);
    })()`, 180000);
    console.log(`      (${N} actions stored in ${seedMs} ms, ${(seedMs / N).toFixed(1)} ms each)`);
    const big = await both(`${N} actions received live look the same on both`);

    const t0 = Date.now();
    await b.send('Page.reload');
    await sleep(300);
    await b.online();
    const tOnline = Date.now() - t0;
    const reloadedBig = await b.settled();
    const tDone = Date.now() - t0;
    check('big board from chunks equals the live picture', reloadedBig === big, `${big} vs ${reloadedBig} px`);
    check('big board loads quickly', tDone < 4000 * SLOW, `online after ${tOnline} ms, sharp after ${tDone} ms (includes app start)`);
    const net = await b.eval(`(() => { const s = performance.getEntriesByType('resource').filter(r => r.name.includes('/chunks/')); return { chunks: s.length, bytes: s.reduce((n, r) => n + r.transferSize, 0), raw: s.reduce((n, r) => n + r.decodedBodySize, 0) }; })()`);
    check('frozen actions come as a few compressed chunks', net.chunks >= 1 && net.chunks <= 6 && net.bytes < net.raw, JSON.stringify(net));

    // zooming a big board: the bitmap is rescaled at once, the sharp picture follows
    const z0 = Date.now();
    await b.touch('touchStart', [[150, 300]]);
    await b.touch('touchStart', [[150, 300], [250, 300]]);
    for (let i = 1; i <= 10; i++) { await b.touch('touchMove', [[150 - i * 10, 300], [250 + i * 10, 300]]); await sleep(16); }
    await b.touch('touchEnd', []);
    await b.settled();
    check('big board is sharp again soon after zooming', Date.now() - z0 < 3500 * SLOW, `${Date.now() - z0} ms incl. gesture and measuring`);
    await b.shot('4-big-zoomed-dark.png');
    await a.shot('5-big-light.png');

    // --- start page: the board with a preview picture and who is in it
    await a.tap('.board-back');
    await waitFor(() => a.has('.board-card'), 'board list');
    check('the board list shows who is in the board', (await a.text('.board-here')) === 'Ben ist gerade hier', await a.text('.board-here'));
    const thumb = await waitFor(() => a.eval(`(() => { const i = document.querySelector('.thumb img'); return i && i.complete && i.naturalWidth > 0 ? i.naturalWidth + 'x' + i.naturalHeight : ''; })()`), 'preview picture', 40000).catch(() => '');
    check('the board list shows a preview picture of the board', thumb === '234x312', thumb);
    await a.shot('6-home-light.png');

    // --- profile: name, recovery code, QR code
    await a.tap('.profile-link');
    await waitFor(() => a.has('.recovery-code'), 'profile page');
    const recovery = await a.eval(`[...document.querySelectorAll('.recovery-code span')].map(s => s.textContent).join('-')`);
    const qr = await waitFor(() => a.eval(`(() => { const i = document.querySelector('.qr'); return i.complete && i.naturalWidth > 0; })()`), 'QR code').catch(() => false);
    check('the profile shows the recovery code and its QR code', /^[2-9A-Z]{4}(-[2-9A-Z]{4}){2}$/.test(recovery) && qr, recovery);
    await a.eval(`document.querySelector('.profile input[type=text]').select()`);
    await a.type('.profile input[type=text]', 'Anna B');
    await a.eval(`document.querySelector('.profile input[type=text]').blur()`);
    await waitFor(() => a.has('.form-ok'), 'name saved');
    await a.shot('7-profile-light.png');

    // --- a third device scans the QR code: same profile, same boards
    c = await Page.open(baseUrl + 'willkommen#' + recovery);
    await waitFor(() => c.has('.board-card'), 'restored profile');
    check('the recovery code brings profile and boards to another device', (await c.text('.hello')) === 'Hallo Anna B' && (await c.text('.board-name')) === 'Testboard', await c.text('.hello'));
    check('the code is not left in the address', (await c.eval('location.hash')) === '');

    // --- the creator removes Ben, whose board closes at once
    await c.tap('.board-card');
    await c.online();
    await c.tap('.menu-toggle');
    await c.click('Board verwalten');
    await waitFor(() => c.has('.manage-people'), 'manage sheet');
    await c.click('Entfernen');
    await waitFor(() => c.has('.sheet .btn.danger'), 'question before removing');
    await c.tap('.sheet .btn.danger');
    await waitFor(async () => (await b.path()) === '/' && await b.has('.toast'), 'Ben back on the start page');
    check('a removed member is sent back to the start page with a note', /entfernt/.test(await b.text('.toast')) && await b.has('.empty'), await b.text('.toast'));
    await b.shot('8-removed-dark.png');
    await sleep(300);
    check('the board info no longer lists Ben', (await c.text('.menu-sub')) === 'Nur du', await c.text('.menu-sub'));

    // what the realtime library reports while the connection is cut on purpose is not a script error
    const errors = [...a.errors, ...b.errors, ...c.errors].filter(e => !/Failed to (start|complete|fetch)|negotiat|WebSocket|Connection disconnected|connection/i.test(String(e)));
    check('no script errors', errors.length === 0, errors.join(' | ').slice(0, 600));
} catch (e) {
    check('run completed', false, String(e));
    for (const p of [a, b, c]) if (p) console.log('errors:', p.errors, '\nbody:', await p.eval('document.body.innerText.slice(0, 400)').catch(String));
} finally {
    browser.kill();
}
process.exit(results.every(Boolean) ? 0 : 1);
