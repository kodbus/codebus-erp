/* كود باص — عامل الخدمة: يجعل التطبيق قابلًا للتثبيت، ويعمل عند انقطاع الشبكة بصفحة بديلة. */
const CACHE = 'codebus-shell-v3';
const SHELL = ['/offline.html', '/img/icon-192.png', '/img/icon-512.png', '/img/logo.png', '/manifest.json'];

self.addEventListener('install', function (e) {
    self.skipWaiting();
    e.waitUntil(caches.open(CACHE).then(function (c) { return c.addAll(SHELL); }).catch(function () { }));
});

self.addEventListener('activate', function (e) {
    e.waitUntil(
        caches.keys().then(function (keys) {
            return Promise.all(keys.filter(function (k) { return k !== CACHE; }).map(function (k) { return caches.delete(k); }));
        }).then(function () { return self.clients.claim(); })
    );
});

self.addEventListener('fetch', function (e) {
    var req = e.request;
    if (req.method !== 'GET') return;
    var url = new URL(req.url);
    if (url.origin !== location.origin) return;
    // صفحات النظام تحتاج الشبكة (بيانات حيّة)؛ عند الانقطاع نعرض صفحة بديلة.
    if (req.mode === 'navigate') {
        e.respondWith(fetch(req).catch(function () { return caches.match('/offline.html'); }));
        return;
    }
    // ملفات ثابتة: الشبكة أولًا (فيتحدّث التصميم عند كل نشر)، والكاش بديل عند انقطاع الشبكة.
    if (/^\/(css|js|img)\//.test(url.pathname)) {
        e.respondWith(fetch(req).then(function (res) {
            var copy = res.clone();
            caches.open(CACHE).then(function (c) { c.put(req, copy); }).catch(function () { });
            return res;
        }).catch(function () { return caches.match(req); }));
    }
});
