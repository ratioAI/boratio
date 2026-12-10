// Boratio service worker: lets the app start and show what it last loaded without a connection.
//
// Everything the app fetches with GET from its own server (the app itself, profile, board list,
// frozen chunks, pictures) is asked from the network first and kept; when the network does not
// answer, the kept copy is used. So with a connection nothing is ever stale, and without one the
// app shows the last state it has seen. Changes (POST, PUT, DELETE) and the realtime channel are
// never touched here. The page empties the store when the profile is signed out (see app.js).

const CACHE = 'boratio-v1';
const PATIENCE_MS = 4000;   // how long a kept copy waits for the network before it is used
const SHELL = '/';          // every page of the app is the same document

self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', event => event.waitUntil(self.clients.claim()));

function mine(request) {
    if (request.method !== 'GET') return null;
    const url = new URL(request.url);
    if (url.origin !== self.location.origin || url.pathname.startsWith('/hubs/')) return null;
    return url;
}

function keep(response) {
    return response.status === 200 && response.type === 'basic'
        && !/no-store/i.test(response.headers.get('Cache-Control') ?? '');
}

self.addEventListener('fetch', event => {
    const request = event.request;
    if (!mine(request)) return;
    event.respondWith(answer(request, request.mode === 'navigate' ? SHELL : request));
});

async function answer(request, key) {
    const cache = await caches.open(CACHE);
    const kept = await cache.match(key);
    const fresh = fetch(request).then(async response => {
        if (keep(response)) await cache.put(key, response.clone());
        // "not signed in" or "gone": the old copy must not come back later
        else if (response.status === 401 || response.status === 404) await cache.delete(key);
        return response;
    });
    if (!kept) return fresh;
    const old = marked(kept, request);

    let timer = 0;
    const late = new Promise(resolve => { timer = setTimeout(() => resolve(old), PATIENCE_MS); });
    try {
        return await Promise.race([fresh, late]);
    } catch {
        return old;
    } finally {
        clearTimeout(timer);
        fresh.catch(() => { });
    }
}

// What the server said last time, handed out because it does not answer now. Answers of the API
// say so in a header, so the app can tell the user that this is not the current state.
function marked(kept, request) {
    if (!new URL(request.url).pathname.startsWith("/api/")) return kept;
    const headers = new Headers(kept.headers);
    headers.set("X-Boratio-Kept", "1");
    return new Response(kept.body, { status: kept.status, statusText: kept.statusText, headers });
}

// The page tells which files it has loaded: on the very first visit they were fetched before this
// worker was in charge. Framework files of older versions of the app are dropped.
self.addEventListener('message', event => {
    const data = event.data;
    if (!data || data.type !== 'warm' || !Array.isArray(data.urls)) return;
    event.waitUntil((async () => {
        const cache = await caches.open(CACHE);
        const wanted = new Set([new URL(SHELL, self.location.origin).href]);
        for (const u of data.urls) {
            try {
                const url = new URL(u, self.location.origin);
                if (url.origin === self.location.origin && !url.pathname.startsWith('/hubs/')) wanted.add(url.href);
            } catch { /* not an address */ }
        }
        for (const href of wanted) {
            try {
                if (await cache.match(href)) continue;
                const response = await fetch(href, { credentials: 'same-origin' });
                if (keep(response)) await cache.put(href, response);
            } catch { /* no connection right now */ }
        }
        if (!data.complete) return;
        for (const request of await cache.keys()) {
            if (new URL(request.url).pathname.startsWith('/_framework/') && !wanted.has(request.url)) await cache.delete(request);
        }
    })());
});
