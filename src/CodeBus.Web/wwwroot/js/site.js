/* أمر المالك ٢٩ ديسمبر (301051681): شريط هادئ للتحديث — القرار بيد المستخدم، بلا إعادة تحميل تلقائية. */
window.cbOfferRefresh = function (msg) {
    if (document.getElementById('cbRefreshBar')) return;
    var bar = document.createElement('div');
    bar.id = 'cbRefreshBar';
    bar.style.cssText = 'position:fixed;inset-inline-start:50%;transform:translateX(-50%);bottom:14px;z-index:9999;background:#0b1f3a;color:#fff;padding:8px 12px;border-radius:10px;display:flex;gap:10px;align-items:center;font-size:13px;box-shadow:0 6px 20px rgba(0,0,0,.25)';
    var t = document.createElement('span');
    t.textContent = msg || 'التحديث جاهز';
    var btn = document.createElement('button');
    btn.type = 'button';
    btn.textContent = 'تحديث الآن';
    btn.style.cssText = 'background:#f5a623;color:#0b1f3a;border:0;border-radius:8px;padding:5px 10px;font-weight:700;cursor:pointer';
    btn.onclick = function () { location.reload(); };
    var x = document.createElement('button');
    x.type = 'button';
    x.textContent = '×';
    x.setAttribute('aria-label', 'إخفاء');
    x.style.cssText = 'background:transparent;border:0;color:#fff;font-size:16px;cursor:pointer';
    x.onclick = function () { bar.remove(); };
    bar.appendChild(t); bar.appendChild(btn); bar.appendChild(x);
    document.body.appendChild(bar);
};

// سلوك بسيط: اختيار الكرسي من المخطط يملأ حقل رقم الكرسي، وإبراز الكرسي المختار.
(function () {
    var seats = document.querySelectorAll('.seat.free');
    var input = document.getElementById('SeatNumber');
    if (!seats.length || !input) return;

    function highlight(value) {
        seats.forEach(function (s) {
            s.classList.toggle('selected', s.getAttribute('data-seat') === String(value));
        });
    }

    seats.forEach(function (seat) {
        seat.addEventListener('click', function () {
            var num = seat.getAttribute('data-seat');
            input.value = num;
            highlight(num);
            var name = document.getElementById('PassengerName');
            if (name) name.focus();
        });
    });

    input.addEventListener('input', function () { highlight(input.value); });
    if (input.value) highlight(input.value);
})();


// زر واتساب التذكرة: يرسل ملف التذكرة PDF وحده، بلا أي كلام (قاعدة المالك).
// على جهاز يدعم مشاركة الملفات تُفتح نافذة المشاركة بالملف وحده؛ وإلا يُنزَّل الملف وتُفتح محادثة الراكب فارغة لإرفاقه.
(function () {
    function digits(raw) {
        var d = (raw || '').replace(/\D/g, '');
        if (!d) return '';
        if (d.charAt(0) === '0') d = '20' + d.slice(1);
        else if (d.length === 10 && d.charAt(0) === '1') d = '20' + d;
        return d;
    }
    function note(text) {
        try {
            var el = document.getElementById('waPdfNote');
            if (!el) {
                el = document.createElement('div');
                el.id = 'waPdfNote';
                el.style.cssText = 'position:fixed;inset-inline:0;bottom:18px;margin:auto;max-width:420px;background:#0b1f3a;color:#fff;padding:10px 14px;border-radius:12px;font-size:13px;text-align:center;z-index:9999';
                document.body.appendChild(el);
            }
            el.textContent = text;
            el.style.display = 'block';
            setTimeout(function () { el.style.display = 'none'; }, 6000);
        } catch (e) { }
    }
    function save(blob, name) {
        try {
            var url = URL.createObjectURL(blob);
            var a = document.createElement('a');
            a.href = url; a.download = name;
            document.body.appendChild(a); a.click(); a.remove();
            setTimeout(function () { try { URL.revokeObjectURL(url); } catch (e) { } }, 10000);
        } catch (e) { }
    }
    function openChat(ph) {
        try { window.open('https://wa.me/' + ph, '_blank', 'noopener'); } catch (e) { }
    }
    function log(id, tripId, ph, how) {
        try {
            var tok = document.querySelector('input[name=__RequestVerificationToken]');
            var body = new URLSearchParams({
                kind: 'ticket-pdf', ticketId: id || '', tripId: tripId || '', name: '', phone: ph || '',
                message: '', status: how || 'opened'
            });
            if (tok) body.append('__RequestVerificationToken', tok.value);
            fetch('/Notifications/Log', { method: 'POST', body: body, headers: { 'Content-Type': 'application/x-www-form-urlencoded' } }).catch(function () { });
        } catch (e) { }
    }
    window.waTicketPdf = function (btn) {
        var host = btn.getAttribute('data-wa-ticketid') ? btn : (btn.closest('#waBar') || btn);
        var id = host.getAttribute('data-wa-ticketid');
        if (!id) return false;
        var ph = digits(host.getAttribute('data-wa-phone'));
        var tripId = host.getAttribute('data-wa-tripid') || '';
        var name = 'ticket-' + (host.getAttribute('data-wa-ticket') || id) + '.pdf';
        fetch('/Tickets/Pdf/' + id).then(function (r) { return r.blob(); }).then(function (b) {
            var f = null;
            try { f = new File([b], name, { type: 'application/pdf' }); } catch (e) { f = null; }
            if (f && navigator.canShare && navigator.canShare({ files: [f] })) {
                navigator.share({ files: [f] }).then(function () { log(id, tripId, ph, 'shared'); })
                    .catch(function (err) {
                        if (err && err.name === 'AbortError') { log(id, tripId, ph, 'cancelled'); return; }
                        save(b, name); openChat(ph); log(id, tripId, ph, 'opened');
                        note('نُزّل ملف التذكرة PDF — أرفقه في المحادثة بـ 📎');
                    });
                return;
            }
            save(b, name);
            openChat(ph);
            log(id, tripId, ph, 'opened');
            note('نُزّل ملف التذكرة PDF — أرفقه في المحادثة بـ 📎');
        }).catch(function () { openChat(ph); log(id, tripId, ph, 'opened'); });
        return false;
    };
})();


// زر «إرسال صورة»: يُرسل التذكرة كما هي بالألوان كصورة PNG وحده، بلا أي كلام (قاعدة المالك).
// الطريقة: نأخذ بطاقة التذكرة من الشاشة، نضمّن الشعار ورمز QR كبيانات داخل الصورة،
// نرسمها داخل SVG ثم على canvas، ونُشارك الملف وحده.
(function () {
    function note(text) {
        try {
            var el = document.getElementById('waPdfNote');
            if (!el) {
                el = document.createElement('div');
                el.id = 'waPdfNote';
                el.style.cssText = 'position:fixed;inset-inline:0;bottom:18px;margin:auto;max-width:420px;background:#0b1f3a;color:#fff;padding:10px 14px;border-radius:12px;font-size:13px;text-align:center;z-index:9999';
                document.body.appendChild(el);
            }
            el.textContent = text;
            el.style.display = 'block';
            setTimeout(function () { el.style.display = 'none'; }, 6000);
        } catch (e) { }
    }
    function dataUrl(blob) {
        return new Promise(function (res, rej) {
            var r = new FileReader();
            r.onload = function () { res(r.result); };
            r.onerror = rej;
            r.readAsDataURL(blob);
        });
    }
    function inlineImages(root) {
        var imgs = [].slice.call(root.querySelectorAll('img'));
        return Promise.all(imgs.map(function (img) {
            var src = img.getAttribute('src') || '';
            if (!src || src.indexOf('data:') === 0) return Promise.resolve();
            return fetch(src).then(function (r) { return r.blob(); }).then(dataUrl)
                .then(function (d) { img.setAttribute('src', d); })
                .catch(function () { });
        }));
    }
    function ticketCss() {
        var out = '';
        [].slice.call(document.querySelectorAll('style')).forEach(function (st) {
            var t = st.textContent || '';
            if (t.indexOf('.tk-') >= 0) out += t;
        });
        return out;
    }
    function renderPng(sheet, scale) {
        var rect = sheet.getBoundingClientRect();
        // نأخذ أوسع/أطول ما في البطاقة فعليًا حتى لا يُقتطع شيء من الصورة.
        var w = Math.max(240, Math.round(Math.max(rect.width, sheet.scrollWidth)));
        var h = Math.max(320, Math.round(Math.max(rect.height, sheet.scrollHeight)));
        var clone = sheet.cloneNode(true);
        clone.querySelectorAll('.no-print').forEach(function (n) { n.remove(); });
        // نُثبّت عرض البطاقة كما هو على الشاشة، ونسمح للنص بالالتفاف، حتى لا يُقتطع صف QR.
        clone.style.width = Math.round(rect.width) + 'px';
        clone.style.boxSizing = 'border-box';
        return inlineImages(clone).then(function () {
            var css = ticketCss()
                + ' .tk-qrbox{display:flex;align-items:center;justify-content:space-between;gap:12px}'
                + ' .tk-qrbox>div{flex:1 1 auto;min-width:0}'
                + ' .tk-scan,.tk-no{white-space:normal;word-break:break-word}'
                + ' .tk-sheet{box-sizing:border-box}';
            var html = new XMLSerializer().serializeToString(clone);
            var svg = '<svg xmlns="http://www.w3.org/2000/svg" width="' + w + '" height="' + h + '">'
                + '<foreignObject x="0" y="0" width="' + w + '" height="' + h + '">'
                + '<div xmlns="http://www.w3.org/1999/xhtml" dir="rtl" style="background:#fff;width:' + w + 'px;direction:rtl">'
                + '<style>' + css + '</style>' + html + '</div></foreignObject></svg>';
            var url = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(svg);
            return new Promise(function (res, rej) {
                var img = new Image();
                img.onload = function () {
                    var c = document.createElement('canvas');
                    c.width = Math.round(w * scale);
                    c.height = Math.round(h * scale);
                    var ctx = c.getContext('2d');
                    ctx.fillStyle = '#fff';
                    ctx.fillRect(0, 0, c.width, c.height);
                    ctx.drawImage(img, 0, 0, c.width, c.height);
                    c.toBlob(function (b) { b ? res(b) : rej(new Error('png')); }, 'image/png');
                };
                img.onerror = function () { rej(new Error('svg')); };
                img.src = url;
                setTimeout(function () { rej(new Error('timeout')); }, 8000);
            });
        });
    }
    // الصورة تُبنى مرة واحدة عند فتح شاشة التذكرة، فيكون الملف جاهزًا قبل الضغط،
    // فتُستدعى مشاركة الملف في نفس لحظة الضغط بلا انتظار (شرط أن يستقبل واتساب الصورة مرفقة).
    var readyImage = null;   // { id, file }
    function buildReadyImage() {
        var bar = document.getElementById('waBar');
        var sheet = document.getElementById('ticket-sheet');
        if (!bar || !sheet) return;
        var id = bar.getAttribute('data-wa-ticketid');
        if (!id) return;
        var name = 'ticket-' + (bar.getAttribute('data-wa-ticket') || id) + '.png';
        renderPng(sheet, 2).then(function (blob) {
            readyImage = { id: id, blob: blob, file: new File([blob], name, { type: 'image/png' }) };
        }).catch(function () { readyImage = null; });
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', buildReadyImage);
    else buildReadyImage();

    function openChat(phone) {
        if (!phone) return;
        try { window.open('https://wa.me/' + phone, '_blank', 'noopener'); } catch (e) { }
    }
    function fallbackShare(phone, name) {
        var done = function (blob) {
            if (blob) download(blob, name);
            openChat(phone);
            note('نُزّلت صورة التذكرة وفُتحت محادثة الراكب — أرفق الصورة من المحادثة');
        };
        if (readyImage && readyImage.blob) { done(readyImage.blob); return; }
        var sheet = document.getElementById('ticket-sheet');
        if (!sheet) { done(null); return; }
        renderPng(sheet, 2).then(done).catch(function () { done(null); });
    }

    window.waTicketImage = function (btn) {
        var host = btn.getAttribute('data-wa-ticketid') ? btn : (btn.closest('#waBar') || btn);
        var id = host.getAttribute('data-wa-ticketid');
        if (!id) return false;
        var phone = (host.getAttribute('data-wa-phone') || '').replace(/\D/g, '');
        if (phone.charAt(0) === '0') phone = '20' + phone.slice(1);
        var name = 'ticket-' + (host.getAttribute('data-wa-ticket') || id) + '.png';

        // مشاركة الملف في نفس الضغطة بلا انتظار — وإلا فقد المتصفح إذن الضغط ولم يصل الملف إلى واتساب.
        if (readyImage && readyImage.id === id && navigator.canShare && navigator.canShare({ files: [readyImage.file] })) {
            navigator.share({ files: [readyImage.file] }).catch(function (err) {
                if (err && err.name === 'AbortError') return;
                fallbackShare(phone, name);
            });
            return false;
        }
        fallbackShare(phone, name);
        return false;
    };
    function download(blob, name) {
        try {
            var u = URL.createObjectURL(blob);
            var a = document.createElement('a');
            a.href = u; a.download = name;
            document.body.appendChild(a); a.click(); a.remove();
            setTimeout(function () { try { URL.revokeObjectURL(u); } catch (e) { } }, 10000);
        } catch (e) { }
    }
})();

/* ===== حالة الاتصال: مؤشر صادق + لافتة + منع البيع بلا شبكة ===== */
(function () {
    var pill = document.getElementById('netPill');
    var banner = document.getElementById('offlineBanner');
    var stale = document.getElementById('staleBar');
    var online = true, checking = false;

    function toast(msg, warn) {
        var t = document.createElement('div');
        t.className = 'net-toast' + (warn ? ' warn' : '');
        t.textContent = msg;
        document.body.appendChild(t);
        setTimeout(function () { t.remove(); }, 4000);
    }

    function paint(state) {
        online = (state === 'online');
        if (pill) { pill.hidden = false; pill.dataset.state = state; pill.textContent = state === 'online' ? '● متصل' : (state === 'offline' ? '● لا يوجد اتصال' : '● جارٍ الفحص…'); }
        document.body.classList.toggle('net-offline', state === 'offline');
        if (banner) banner.hidden = (state !== 'offline');
        if (stale) stale.hidden = (state !== 'offline');
    }

    function probe(done) {
        if (checking) return; checking = true;
        var ctl = ('AbortController' in window) ? new AbortController() : null;
        var to = setTimeout(function () { if (ctl) ctl.abort(); }, 5000);
        fetch('/Home/Ping?t=' + Date.now(), { cache: 'no-store', credentials: 'same-origin', signal: ctl ? ctl.signal : undefined })
            .then(function (r) { return r.ok ? r.json() : Promise.reject(new Error('bad ' + r.status)); })
            .then(function (j) { clearTimeout(to); checking = false; done(!!(j && j.ok)); })
            .catch(function () { clearTimeout(to); checking = false; done(false); });
    }

    // أمر المالك ٣٠ ديسمبر: لا تُعلَن «لا يوجد اتصال» من فشل واحد (شبكة الهاتف تتباطأ ثانية فتُقلب الحالة)،
    // ولا يظهر الشريط داخل إطار تبويب لأن الصفحة الأم تعرضه بالفعل.
    var inFrame = false;
    try { inFrame = (window.self !== window.top); } catch (e) { inFrame = true; }
    var misses = 0;
    function apply(ok, initial) {
        var was = online;
        if (ok) { misses = 0; } else { misses++; if (misses < 2 && !initial) { return; } }
        paint(ok ? 'online' : 'offline');
        if (banner && inFrame) banner.hidden = true;
        if (!ok) return;
        if (!initial && was === false) {
            // أمر المالك ٢٩ ديسمبر (301051681): ممنوع إعادة التحميل التلقائي — كانت تمسح الشاشة
            // والتبويبات وتُرجع المالك إلى الرئيسية عند كل انقطاع شبكة أو نافذة نشر.
            toast('عاد الاتصال');
            if (window.cbOfferRefresh) window.cbOfferRefresh('عاد الاتصال — التحديث جاهز');
        }
    }

    function tick() { probe(function (ok) { apply(ok, false); }); }

    window.addEventListener('offline', function () { misses = 1; });   // لا تُعلن الانقطاع من حدث المتصفح وحده
    window.addEventListener('online', function () { misses = 0; paint('online'); probe(function (ok) { apply(ok, false); }); });
    document.addEventListener('visibilitychange', function () { if (!document.hidden) tick(); });
    setInterval(tick, 20000);
    probe(function (ok) { apply(ok, true); });

    // بلا اتصال: يُمنع الإلغاء والاسترداد والخزينة، ويُسمح بالحجز فيُحفظ في الطابور المحلي.
    var BLOCKED = /(Cancel|Refund|Settle|Treasury|Shift|Remit|Payout|Collect)/i;
    document.addEventListener('submit', function (e) {
        if (online) return;
        var f = e.target;
        var act = (f.getAttribute('action') || '') + ' ' + (f.id || '');
        if (f.id === 'tmForm') { e.preventDefault(); e.stopPropagation(); if (window.codebusOffline) window.codebusOffline.queue(f); return; }
        if (BLOCKED.test(act)) {
            e.preventDefault(); e.stopPropagation();
            toast('لا يوجد اتصال — الإلغاء والاسترداد وحركات الخزينة متوقفة حتى تعود الشبكة', true);
            paint('offline');
        }
    }, true);

    window.codebusNet = { isOnline: function () { return online; }, check: tick };
})();

/* ===== طابور الحجوزات بلا اتصال (IndexedDB) — مواصفة المالك ٢٦ ديسمبر ===== */
(function () {
    var DB = 'codebus-offline', STORE = 'tickets', dbp = null;

    function toast(msg, warn) {
        var t = document.createElement('div');
        t.className = 'net-toast' + (warn ? ' warn' : '');
        t.textContent = msg;
        document.body.appendChild(t);
        setTimeout(function () { t.remove(); }, 4500);
    }

    function open() {
        if (dbp) return dbp;
        dbp = new Promise(function (res, rej) {
            var r = indexedDB.open(DB, 1);
            r.onupgradeneeded = function () {
                var d = r.result;
                if (!d.objectStoreNames.contains(STORE)) d.createObjectStore(STORE, { keyPath: 'clientId' });
            };
            r.onsuccess = function () { res(r.result); };
            r.onerror = function () { rej(r.error); };
        });
        return dbp;
    }

    function tx(mode, fn) {
        return open().then(function (d) {
            return new Promise(function (res, rej) {
                var t = d.transaction(STORE, mode), st = t.objectStore(STORE), out = fn(st);
                t.oncomplete = function () { res(out && out.result !== undefined ? out.result : out); };
                t.onerror = function () { rej(t.error); };
            });
        });
    }

    function count() { return tx('readonly', function (st) { return st.count(); }).catch(function () { return 0; }); }
    function all() { return tx('readonly', function (st) { return st.getAll(); }).catch(function () { return []; }); }
    function put(o) { return tx('readwrite', function (st) { st.put(o); }); }
    function del(id) { return tx('readwrite', function (st) { st.delete(id); }); }

    function paintCount(n) {
        var el = document.getElementById('netQueueCount');
        if (!el) return;
        if (n > 0) { el.hidden = false; el.textContent = 'تذاكر لم تُزامن بعد: ' + n; }
        else { el.hidden = true; el.textContent = ''; }
    }
    function refresh() { count().then(paintCount); }

    function num(f, n) { var e = f.elements[n]; return e ? (parseFloat(e.value) || 0) : 0; }
    function val(f, n) { var e = f.elements[n]; return e ? (e.value || '') : ''; }

    function queueTicket(form) {
        var now = new Date().toISOString();
        var item = {
            clientId: 'q-' + Date.now() + '-' + Math.random().toString(36).slice(2, 8),
            TripId: parseInt(val(form, 'Booking.TripId') || '0', 10),
            SeatNumber: parseInt(val(form, 'Booking.SeatNumber') || (val(form, 'Booking.SeatList') || '').split(',')[0] || '0', 10),
            PassengerName: val(form, 'Booking.PassengerName') || '',
            PassengerPhone: val(form, 'Booking.PassengerPhone') || '',
            PaidAmount: num(form, 'Booking.PaidCash') + num(form, 'Booking.PaidWallet') + num(form, 'Booking.PaidInsta'),
            PayMethod: val(form, 'Booking.PayMethod') || 'cash',
            EmployeeName: (document.querySelector('[data-employee-name]') || {}).dataset ? document.querySelector('[data-employee-name]').dataset.employeeName : '',
            IssuedAtUtc: now,
            Bags: parseInt(val(form, 'Booking.Bags') || '0', 10),
            BagAmount: num(form, 'Booking.BagAmount')
        };
        if (!item.TripId || !item.SeatNumber) {
            toast('اختر المقعد أولًا ثم أعد المحاولة', true);
            return;
        }
        put(item).then(function () {
            refresh();
            toast('لا يوجد اتصال — حُفظ الحجز على الجهاز وسيُزامن عند عودة الشبكة');
        }).catch(function () { toast('تعذّر حفظ الحجز على الجهاز', true); });
    }

    var syncing = false;
    function sync() {
        if (syncing) return Promise.resolve();
        syncing = true;
        return all().then(function (items) {
            if (!items || !items.length) return;
            return fetch('/Offline/Sync', {
                method: 'POST', credentials: 'same-origin',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ Items: items })
            }).then(function (r) { return r.ok ? r.json() : Promise.reject(new Error('bad ' + r.status)); })
              .then(function (j) {
                  var results = (j && j.results) || [];
                  var issued = 0, pending = 0, rejected = 0;
                  var ops = results.map(function (x) {
                      if (x.status === 'issued') issued++;
                      else if (x.status === 'pending') pending++;
                      else rejected++;
                      return del(x.clientId);
                  });
                  return Promise.all(ops).then(function () {
                      refresh();
                      var msg = 'تمت المزامنة: ' + issued + ' تذكرة';
                      if (pending) msg += ' · ' + pending + ' معلّقة للمراجعة';
                      if (rejected) msg += ' · ' + rejected + ' مرفوضة';
                      toast(msg, rejected > 0);
                      if (pending || rejected && window.cbOfferRefresh) window.cbOfferRefresh('تمت المزامنة — التحديث جاهز');
                  });
              });
        }).catch(function () { }).then(function () { syncing = false; });
    }

    window.codebusOffline = { queue: queueTicket, sync: sync, count: refresh };
    refresh();
    // زامن عند العودة، وعند فتح الصفحة إن كان في الطابور شيء
    window.addEventListener('online', function () { setTimeout(sync, 800); });
    setTimeout(function () { if (navigator.onLine) sync(); }, 2500);
})();

/* ===== رسائل التحقق بالعربية (بند تقرير النواقص: رسالة عربية عند إرسال فارغ) =====
   المتصفح يعرض رسائله بالإنجليزية افتراضيًا. هنا نضع نصًا عربيًا واضحًا لكل حالة،
   بلا تغيير أي قاعدة تحقق ولا منع أي حفظ صحيح. */
(function () {
    function msgFor(el) {
        var v = el.validity || {};
        var label = '';
        try {
            var lab = el.id ? document.querySelector('label[for="' + el.id + '"]') : null;
            if (!lab && el.closest) { var f = el.closest('.field'); lab = f ? f.querySelector('label') : null; }
            if (lab) label = (lab.textContent || '').trim();
        } catch (e) { }
        var name = label ? '«' + label + '»' : 'هذا الحقل';
        if (v.valueMissing) return el.type === 'checkbox' ? 'يجب تعليم ' + name + '.' : name + ' مطلوب — لا تتركه فارغًا.';
        if (v.typeMismatch) {
            if (el.type === 'email') return 'أدخل بريدًا إلكترونيًا صحيحًا في ' + name + '.';
            if (el.type === 'url') return 'أدخل رابطًا صحيحًا في ' + name + '.';
            return 'صيغة ' + name + ' غير صحيحة.';
        }
        if (v.patternMismatch) return 'صيغة ' + name + ' غير مطابقة للمطلوب.';
        if (v.tooShort) return name + ' أقصر من المسموح (المطلوب ' + el.minLength + ' حرفًا على الأقل).';
        if (v.tooLong) return name + ' أطول من المسموح (الحد ' + el.maxLength + ' حرفًا).';
        if (v.rangeUnderflow) return name + ' أقل من الحد الأدنى (' + el.min + ').';
        if (v.rangeOverflow) return name + ' أكبر من الحد الأقصى (' + el.max + ').';
        if (v.stepMismatch) return 'قيمة ' + name + ' غير مسموحة بهذه الزيادة.';
        if (v.badInput) return 'أدخل رقمًا صحيحًا في ' + name + '.';
        return 'راجع ' + name + ' قبل الحفظ.';
    }
    function onInvalid(e) {
        var el = e.target;
        if (!el || !el.setCustomValidity) return;
        el.setCustomValidity(msgFor(el));
    }
    function clear(e) {
        var el = e.target;
        if (el && el.setCustomValidity) el.setCustomValidity('');
    }
    document.addEventListener('invalid', onInvalid, true);
    document.addEventListener('input', clear, true);
    document.addEventListener('change', clear, true);
    // أي نموذج فيه حقل غير صالح: يظهر النص العربي فورًا بجوار أول حقل ناقص.
    document.addEventListener('submit', function (e) {
        var f = e.target;
        if (!f || f.tagName !== 'FORM' || f.noValidate) return;
        var first = null;
        var fields = f.querySelectorAll('input,select,textarea');
        for (var i = 0; i < fields.length; i++) {
            var el = fields[i];
            if (el.disabled || el.type === 'hidden') continue;
            if (!el.willValidate) continue;
            if (!el.checkValidity()) { if (!first) first = el; }
        }
        if (first) { clear({ target: first }); first.setCustomValidity(msgFor(first)); }
    }, true);
})();
