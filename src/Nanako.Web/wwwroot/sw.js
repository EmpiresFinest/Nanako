// Nanako always needs its server, so nothing is cached except a page that says so when
// the server can't be reached. Everything else goes straight to the network.
const OFFLINE = "offline.html";

self.addEventListener("install", e => {
    e.waitUntil(caches.open("nanako-offline").then(c => c.add(new Request(OFFLINE, { cache: "reload" }))).then(() => self.skipWaiting()));
});

self.addEventListener("activate", e => e.waitUntil(self.clients.claim()));

self.addEventListener("fetch", e => {
    if (e.request.mode === "navigate") {
        e.respondWith(fetch(e.request).catch(() => caches.match(OFFLINE)));
    }
});
