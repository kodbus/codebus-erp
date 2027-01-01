/* تبويبات الشاشات (طلب المالك ٢٩ ديسمبر).
   التبويب الأول هو الصفحة الحالية نفسها (بلا إطار، فتحفظ حالتها كما هي)،
   وأي شاشة تُفتح بعده تعيش في إطار مستقل يبقى حيًّا — فلا يضيع نموذج ولا بحث ولا تمرير.
   التبويبات تُحفظ لكل مستخدم على حدة، وتبقى بعد تحديث الصفحة وبعد الخروج والعودة. */
(function () {
    'use strict';
    if (window.self !== window.top) return;

    var strip = document.getElementById('cbTabStrip');
    var frames = document.getElementById('tabFrames');
    var menu = document.getElementById('cbTabMenu');
    if (!strip || !frames) return;

    var HOME_ID = 'home';
    var keyTabs, keyActive;
    try {
        var uid = (document.body.getAttribute('data-uid') || 'anon');
        keyTabs = 'cb.tabs.' + uid;
        keyActive = 'cb.tabs.active.' + uid;
    } catch (e) { keyTabs = 'cb.tabs'; keyActive = 'cb.tabs.active'; }

    var tabs = [];      // [{id,url,title,icon,iframe|null}]
    var activeId = null;   // لا تبويب افتراضي (أمر المالك ٢٩ ديسمبر)

    function pathOf(url) {
        try { var u = new URL(url, location.origin); return u.pathname.replace(/\/+$/, '').toLowerCase() || '/'; }
        catch (e) { return String(url).toLowerCase(); }
    }
    function titleOf(url) {
        // الاسم العربي من القائمة أولًا — مطابقة بالمسار لا بالنص الحرفي (‎/Trips و‎/Trips/Index سواء).
        var p = pathOf(url);
        var links = [].slice.call(document.querySelectorAll('#mainNav a.nav-link'));
        var hit = links.filter(function (a) {
            var hp = pathOf(a.getAttribute('href') || '');
            return hp === p || hp.replace('/index', '') === p.replace('/index', '');
        })[0];
        if (!hit) {
            var seg = function (x) { return (x || '').split('/').filter(Boolean)[0] || ''; };
            hit = links.filter(function (a) {
                var hs = seg(pathOf(a.getAttribute('href') || ''));
                return hs && hs === seg(p);
            })[0];
        }
        if (hit) {
            var txt = (hit.textContent || '').replace(/\s+/g, ' ').trim();
            var ico = hit.querySelector('.ico');
            var icoTxt = ico ? ico.textContent.trim() : '';
            // الرموز النصية غير العربية تُهمل (كانت تظهر مربعًا أسود)، والأيقونات SVG لا تُنسخ.
            if (/[\u0000-\u001F\u25A0-\u25FF\uFFFD]/.test(icoTxt) || !icoTxt) icoTxt = '';
            if (txt) return { title: txt, icon: icoTxt };
        }
        // احتياط ثانٍ: عنوان الصفحة نفسه (بلا «— كود باص»)، وأخيرًا «شاشة».
        var here = pathOf(location.href);
        var dt = (p === here || p.replace('/index', '') === here.replace('/index', ''))
            ? (document.title || '').replace(/\s*[—|·\-]\s*كود باص.*$/, '').replace(/\s+/g, ' ').trim()
            : '';
        if (dt && dt.length > 1 && /[\u0600-\u06FF]/.test(dt)) return { title: dt, icon: '' };
        return { title: 'شاشة', icon: '' };
    }
    function save() {
        try {
            var list = tabs.filter(function (t) { return t.id !== HOME_ID; })
                .map(function (t) { return { id: t.id, url: t.url, title: t.title, icon: t.icon }; });
            localStorage.setItem(keyTabs, JSON.stringify(list));
            try { localStorage.setItem(keyActive, activeId || ''); } catch (e) { }
        } catch (e) { }
    }
    function load() {
        try { return JSON.parse(localStorage.getItem(keyTabs) || '[]') || []; } catch (e) { return []; }
    }

    function paint() {
        strip.innerHTML = '';
        tabs.forEach(function (t) {
            var el = document.createElement('div');
            el.className = 'cbtab' + (t.id === activeId ? ' active' : '');
            el.setAttribute('role', 'tab');
            el.setAttribute('data-id', t.id);
            el.title = t.title;
            var ico = document.createElement('span'); ico.className = 'ico'; ico.textContent = t.icon || '';
            var tx = document.createElement('span'); tx.className = 't'; tx.textContent = t.title;
            el.appendChild(ico); el.appendChild(tx);
            if (true) {
                var x = document.createElement('button');
                x.type = 'button'; x.className = 'x'; x.textContent = '×'; x.title = 'إغلاق التبويب';
                x.addEventListener('click', function (ev) { ev.stopPropagation(); closeTab(t.id); });
                el.appendChild(x);
            }
            el.addEventListener('click', function () { activate(t.id); });
            el.addEventListener('contextmenu', function (ev) { ev.preventDefault(); openMenu(t.id, ev.clientX, ev.clientY); });
            strip.appendChild(el);
        });
        var act = strip.querySelector('.cbtab.active');
        // أمر المالك ٣٠ ديسمبر: إظهار التبويب النشط يتمرّر داخل الشريط وحده.
        // scrollIntoView كان يزيح الصفحة والشريط معًا عند كثرة التبويبات، فيبدو أن «الشاشة تنحرف».
        if (act && act.scrollIntoView) {
            var se = document.scrollingElement || document.documentElement;
            var keepX = se ? se.scrollLeft : 0, keepY = se ? se.scrollTop : 0;
            var bar = document.getElementById('cbTabs');
            var barX = bar ? bar.scrollLeft : 0;
            act.scrollIntoView({ block: 'nearest', inline: 'center' });
            if (se) { se.scrollLeft = keepX; se.scrollTop = keepY; }
            if (bar) bar.scrollLeft = barX;
        }
    }

    function activate(id) {
        // أمر المالك ٢٩ ديسمبر (298760158): لا تبويب افتراضي. الشريط فارغ عند الدخول،
        // وصفحة القائمة هي الأساس. التبويبات تُفتح بضغطة المالك وتُغلق كلها فيعود الأساس.
        activeId = id || null;
        if (menu) menu.hidden = true;
        var main = document.querySelector('main.content');
        if (main) main.hidden = !!activeId;
        tabs.forEach(function (t) {
            if (t.iframe) t.iframe.hidden = (t.id !== activeId);
        });
        paint(); save();
    }

    // أمر المالك ٢٩ ديسمبر: مؤشر تحميل يظهر فور الضغطة (CSS فقط) — لا فراغ أبيض بين الشاشات.
    function showLoading() {
        if (!frames) return;
        if (document.getElementById('cbTabLoad')) return;
        if (getComputedStyle(frames).position === 'static') frames.style.position = 'relative';
        var d = document.createElement('div');
        d.id = 'cbTabLoad';
        d.innerHTML = '<div class="cbSpin"></div>';
        frames.appendChild(d);
    }
    function hideLoading() {
        var d = document.getElementById('cbTabLoad');
        if (d && d.parentNode) d.parentNode.removeChild(d);
    }

    // تحميل مسبق عند مرور المؤشر أو لمس الرابط: الصفحة تُجهَّز قبل الضغطة، والضغطة تُظهرها كما هي.
    var pfCache = {};
    function prefetchBox() {
        var box = document.getElementById('cbPrefetch');
        if (!box) {
            box = document.createElement('div');
            box.id = 'cbPrefetch';
            box.setAttribute('aria-hidden', 'true');
            box.style.cssText = 'position:absolute;width:1px;height:1px;overflow:hidden;left:-9999px;top:0';
            document.body.appendChild(box);
        }
        return box;
    }
    // أمر المالك ٢٩ ديسمبر: الصفحة داخل التبويب تُرسم بلا شريط جانبي ولا شريط علوي،
    // فلا يظهر شريطان في نفس الوقت. embed=1 يعرف به التخطيط أنه داخل إطار.
    function embedUrl(u) {
        if (!u) return u;
        if (/[?&]embed=1/.test(u)) return u;
        return u + (u.indexOf('?') >= 0 ? '&' : '?') + 'embed=1';
    }
    function prefetchPage(url) {
        if (!url) return;
        var p = pathOf(url);
        if (pfCache[p]) return;
        if (tabs.some(function (t) { return pathOf(t.url) === p; })) return;
        var iframe = document.createElement('iframe');
        iframe.src = embedUrl(url);
        iframe.title = 'تحميل مسبق';
        iframe.style.cssText = 'width:1280px;height:900px;border:0';
        prefetchBox().appendChild(iframe);
        pfCache[p] = { url: url, iframe: iframe };
        var keys = Object.keys(pfCache);
        if (keys.length > 3) { var k = keys[0]; try { pfCache[k].iframe.remove(); } catch (e) { } delete pfCache[k]; }
    }
    function takePrefetched(url) {
        var p = pathOf(url), hit = pfCache[p];
        if (!hit) return null;
        delete pfCache[p];
        return hit.iframe;
    }

    function openTab(url, title, icon) {
        var p = pathOf(url);
        var existing = tabs.filter(function (t) { return pathOf(t.url) === p; })[0];
        if (existing) { activate(existing.id); return existing.id; }
        var meta = title ? { title: title, icon: icon || '' } : titleOf(url);
        var id = 't' + Date.now() + Math.floor(Math.random() * 1000);
        showLoading();
        var iframe = takePrefetched(url) || document.createElement('iframe');
        if (!iframe.src) iframe.src = embedUrl(url);
        iframe.title = meta.title; iframe.hidden = true;
        iframe.style.cssText = '';
        iframe.setAttribute('loading', 'eager');
        frames.appendChild(iframe);
        iframe.addEventListener('load', function () {
            hideLoading();
            // عنوان التبويب من داخل الإطار نفسه: عنوان الصفحة الأم يخصّ التبويب الأول فقط،
            // فكان يسمّي شاشتي المحاسبة والتقارير «الرحلات» (خطأ ظهر في لقطة ٣٠ ديسمبر).
            try {
                var dt = (iframe.contentDocument && iframe.contentDocument.title || '')
                    .replace(/\s*[—|·\-]\s*كود باص.*$/, '').replace(/\s+/g, ' ').trim();
                if (dt && dt.length > 1 && /[\u0600-\u06FF]/.test(dt)) {
                    var t = null;
                    for (var i = 0; i < tabs.length; i++) { if (tabs[i].id === id) { t = tabs[i]; break; } }
                    if (t && t.title !== dt) { t.title = dt; paint(); save(); }
                }
            } catch (e) { }
        }, { once: true });
        setTimeout(hideLoading, 8000);
        tabs.push({ id: id, url: url, title: meta.title, icon: meta.icon, iframe: iframe });
        activate(id);
        return id;
    }

    function closeTab(id) {
        var idx = tabs.findIndex(function (t) { return t.id === id; });
        if (idx < 0) return;
        var t = tabs[idx];
        if (t.iframe && t.iframe.parentNode) t.iframe.parentNode.removeChild(t.iframe);
        tabs.splice(idx, 1);
        if (tabs.length === 0) { activate(null); return; }
        if (activeId === id) activate(tabs[Math.max(0, idx - 1)].id);
        else { paint(); save(); }
    }

    function openMenu(id, x, y) {
        menu.hidden = false;
        menu.style.left = Math.max(8, Math.min(x, window.innerWidth - 170)) + 'px';
        menu.style.top = (strip.getBoundingClientRect().bottom) + 'px';
        menu.dataset.target = id;
    }
    menu.addEventListener('click', function (ev) {
        var act = ev.target.getAttribute('data-act');
        var id = menu.dataset.target;
        if (!act) return;
        if (act === 'close') closeTab(id);
        if (act === 'others') tabs.slice().forEach(function (t) { if (t.id !== id) closeTab(t.id); });
        if (act === 'all') { tabs.slice().forEach(function (t) { closeTab(t.id); }); activate(null); }
        menu.hidden = true;
    });
    document.addEventListener('click', function (ev) { if (!menu.contains(ev.target)) menu.hidden = true; });

    // أمر المالك ٢٩ ديسمبر (301051681): تُستعاد التبويبات المفتوحة بعد أي تحديث للصفحة،
    // ولا يُزرع تبويب افتراضي. الشريط يبقى فارغًا إن لم يكن للمستخدم تبويبات محفوظة.
    (function initRestore() {
        var saved = load();
        if (!saved || !saved.length) { activate(null); return; }
        saved.forEach(function (t) {
            var iframe = document.createElement('iframe');
            iframe.src = embedUrl(t.url);
            iframe.title = t.title || '';
            iframe.hidden = true;
            iframe.setAttribute('loading', 'eager');
            frames.appendChild(iframe);
            tabs.push({ id: t.id, url: t.url, title: t.title || '', icon: t.icon || '', iframe: iframe });
        });
        var want = null;
        try { want = localStorage.getItem(keyActive); } catch (e) { }
        var act = tabs.filter(function (x) { return x.id === want; })[0] || tabs[tabs.length - 1];
        activate(act.id);
    })();

    // تحويل روابط القائمة والتبويبات الداخلية إلى تبويبات
    var lastTouchAt = 0;
    function openFromLink(a, ev) {
        if (!a) return false;
        if (a.target === '_blank' || a.hasAttribute('download') || a.hasAttribute('data-no-tab')) return false;
        var href = a.getAttribute('href') || '';
        if (!href || href.charAt(0) === '#' || href.indexOf('javascript:') === 0) return false;
        if (href.indexOf('mailto:') === 0 || href.indexOf('tel:') === 0) return false;
        if (!(a.closest('#mainNav') || a.closest('.bigtabs') || a.hasAttribute('data-tab'))) return false;
        var url;
        try { url = new URL(href, location.origin); } catch (e) { return false; }
        if (url.origin !== location.origin) return false;
        if (ev && ev.preventDefault) ev.preventDefault();
        var meta = titleOf(url.pathname);
        openTab(url.pathname + url.search, (a.textContent || '').trim() || meta.title, meta.icon);
        return true;
    }
    document.addEventListener('click', function (ev) {
        if (Date.now() - lastTouchAt < 700) return;   // عولجت باللمس للتوّ
        var a = ev.target.closest && ev.target.closest('a[href]');
        if (!a) return;
        if (ev.ctrlKey || ev.metaKey || ev.shiftKey || ev.button !== 0) return;
        openFromLink(a, ev);
    });
    // لمس مباشر (أمر المالك ٣٠ ديسمبر: على الهاتف كان القائمة تنقل الصفحة بدل فتح تبويب).
    // نفتح التبويب عند رفع الإصبع ونمنع الانتقال، ثم نتجاهل ضغطة المتصفح التالية.
    // حارس التمرير (أمر المالك ٣٠ ديسمبر): تمرير القائمة بإصبع كان يُحسب لمسة فيفتح شاشات
    // من نفسها ويتراكم التبويبات. لا يُفتح البند إلا بلمسة قصيرة في مكانها:
    // تحرّك الإصبع أكثر من ١٠ بكسل = تمرير ولا يفتح شيئًا.
    var touchStart = null, lastOpenAt = 0;
    document.addEventListener('touchstart', function (ev) {
        if (!ev.touches || ev.touches.length !== 1) { touchStart = null; return; }
        var t = ev.touches[0];
        touchStart = { x: t.clientX, y: t.clientY, at: Date.now(), moved: false };
    }, { passive: true });
    document.addEventListener('touchmove', function (ev) {
        if (!touchStart) return;
        var t = ev.touches && ev.touches[0];
        if (!t) return;
        if (Math.abs(t.clientX - touchStart.x) > 10 || Math.abs(t.clientY - touchStart.y) > 10) touchStart.moved = true;
    }, { passive: true });
    document.addEventListener('touchcancel', function () { touchStart = null; }, { passive: true });
    document.addEventListener('touchend', function (ev) {
        var st = touchStart; touchStart = null;
        if (!st) return;                       // لمسة بدأت قبل تحميل الصفحة أو متعددة
        if (st.moved) return;                  // تمرير — لا يفتح شيئًا
        if (Date.now() - st.at > 800) return;  // ضغطة طويلة ليست فتحًا
        if (Date.now() - lastOpenAt < 400) return; // لا يُفتح بندان من نفس اللمسة
        var a = ev.target.closest && ev.target.closest('a[href]');
        if (!a) return;
        if (!(a.closest('#mainNav') || a.closest('.bigtabs') || a.hasAttribute('data-tab'))) return;
        if (openFromLink(a, ev)) { lastTouchAt = Date.now(); lastOpenAt = Date.now(); }
    }, { passive: false });

    // تحميل مسبق: مرور المؤشر (حاسب) أو أول لمس (هاتف) على أي بند في القائمة.
    document.addEventListener('mouseover', function (ev) {
        var a = ev.target.closest && ev.target.closest('#mainNav a[href]');
        if (a) prefetchPage(a.getAttribute('href'));
    }, { passive: true });
    document.addEventListener('touchstart', function (ev) {
        var a = ev.target.closest && ev.target.closest('#mainNav a[href]');
        if (a) prefetchPage(a.getAttribute('href'));
    }, { passive: true });

    window.CBTabs = { open: openTab, close: closeTab, list: function () { return tabs.map(function (t) { return { id: t.id, title: t.title, url: t.url }; }); } };
})();
