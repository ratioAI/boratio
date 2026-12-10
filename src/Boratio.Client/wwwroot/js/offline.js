// Registers the service worker (needs HTTPS, or localhost) and tells it which files the app
// has loaded, so that the app can start without a connection next time. Plain script, loaded
// by index.html before the app itself.
(() => {
    'use strict';
    const BUFFER = 2000;
    try { performance.setResourceTimingBufferSize(BUFFER); } catch { /* old browser */ }
    if (!('serviceWorker' in navigator)) return;

    function warm() {
        const worker = navigator.serviceWorker.controller;
        if (!worker || !navigator.onLine) return;
        const entries = performance.getEntriesByType('resource');
        const urls = entries.map(e => e.name).filter(u => u.startsWith(location.origin + '/') && !u.includes('/hubs/'));
        // Only a complete list of a started app may be used to drop files of older versions.
        const started = !document.querySelector('#app > .loading');
        worker.postMessage({ type: 'warm', urls, complete: started && entries.length < BUFFER && urls.some(u => u.includes('/_framework/')) });
    }

    window.addEventListener('load', async () => {
        try {
            await navigator.serviceWorker.register('service-worker.js', { scope: './' });
            await navigator.serviceWorker.ready;
        } catch {
            return; // not allowed here (plain HTTP in the WLAN): the app works, only not offline
        }
        const whenStarted = () => {
            if (document.querySelector('#app > .loading')) { setTimeout(whenStarted, 500); return; }
            setTimeout(warm, 1500);
        };
        whenStarted();
        document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'hidden') warm(); });
    });
})();
