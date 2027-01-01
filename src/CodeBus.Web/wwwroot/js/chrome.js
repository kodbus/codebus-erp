/* توحيد هيكل الشاشات (أمر المالك ٢٩ ديسمبر): قالب واحد لكل شاشة.
   يُطبَّق عند العرض في المتصفح بدل تعديل تسعين شاشة:
   ١) عنوان صفحة (h1) في موضع واحد وحجم واحد.
   ٢) سطر التاريخ تحت العنوان.
   ٣) شريط البحث أعلى البطاقات.
   لا يمسّ أي زر ولا محتوى ولا إيموجي في العناوين — التغيير في الإطار فقط. */
(function () {
    'use strict';
    if (window.self !== window.top) return;
    var content = document.querySelector('main.content');
    if (!content) return;

    var log = [];
    var AR_MONTH = ['يناير', 'فبراير', 'مارس', 'أبريل', 'مايو', 'يونيو', 'يوليو', 'أغسطس', 'سبتمبر', 'أكتوبر', 'نوفمبر', 'ديسمبر'];
    var DAYS = ['الأحد', 'الإثنين', 'الثلاثاء', 'الأربعاء', 'الخميس', 'الجمعة', 'السبت'];

    function todayLine() {
        // تاريخ اليوم من الخادم (توقيت القاهرة) — لا يُقرأ من نص الصفحة حتى لا يُلتقط تاريخ رحلة.
        var t = document.body.getAttribute('data-today');
        if (t) return t;
        var d = new Date();
        return d.getDate() + '/' + (d.getMonth() + 1) + '/' + d.getFullYear();
    }

    function cleanTitle(t) {
        return (t || '').replace(/\s*[—|-]\s*كود باص.*$/, '').replace(/\s+/g, ' ').trim();
    }

    // ١) العنوان: أول h1/h2 في المحتوى يُنقل إلى رأس موحّد، وإن لم يوجد يُصنع من عنوان الصفحة.
    var head = content.querySelector(':scope > .pagehead');
    if (!head) {
        head = document.createElement('div');
        head.className = 'pagehead';
        content.insertBefore(head, content.firstChild);
    }
    var existing = content.querySelector(':scope > h1, :scope > h2');
    var titleEl;
    if (existing) {
        titleEl = document.createElement('h1');
        titleEl.className = 'pagehead-title';
        titleEl.textContent = existing.textContent.trim();
        existing.parentNode.removeChild(existing);
        log.push('moved-title');
    } else {
        var fromHead = head.querySelector('.pagehead-title');
        if (fromHead) { titleEl = fromHead; }
        else {
            titleEl = document.createElement('h1');
            titleEl.className = 'pagehead-title';
            titleEl.textContent = cleanTitle(document.title) || 'الشاشة';
            log.push('made-title');
        }
    }
    if (titleEl.parentNode !== head) head.appendChild(titleEl);

    // حذف عنوان مكرر: أي h1/h2 آخر نصُّه هو نفسه أو جزء من العنوان الموحّد (لا يُحذف محتوى، عنوان فقط).
    var norm = function (t) { return (t || '').replace(/\s+/g, ' ').trim(); };
    var titleTxt = norm(titleEl.textContent);
    var core = norm(titleTxt.split('·')[0]);          // «كراسي وتذاكر الصعيد · كود باص» ← «كراسي وتذاكر الصعيد»
    content.querySelectorAll('h1, h2').forEach(function (el) {
        if (el === titleEl || head.contains(el)) return;
        var t = norm(el.textContent);
        if (t.length < 4) return;
        if (t === titleTxt || t === core) {
            el.parentNode.removeChild(el);
            log.push('removed-duplicate-title');
        }
    });

    // ٢) سطر التاريخ تحت العنوان
    if (!head.querySelector('.pagehead-date')) {
        var dateEl = document.createElement('div');
        dateEl.className = 'pagehead-date';
        dateEl.textContent = todayLine();
        head.appendChild(dateEl);
        log.push('added-date');
    }

    // ٣) شريط البحث أعلى البطاقات: إن كان حقل بحث داخل بطاقة ليست الأولى، تُنقل تلك البطاقة إلى الأعلى.
    var search = content.querySelector('input[type=search], input[name=q], input[placeholder*="بحث"], input[placeholder*="ابحث"]');
    if (search) {
        var cards = content.querySelectorAll(':scope > .card, :scope > .kt4, :scope > .kpis');
        var holder = search.closest('.card');
        if (holder && cards.length > 1 && holder !== cards[0] && content.contains(holder)) {
            content.insertBefore(holder, cards[0]);
            log.push('moved-search');
        }
    }

    window.CBChrome = { log: log, title: titleEl.textContent };
})();
