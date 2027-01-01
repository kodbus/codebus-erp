/* أيقونة الحافلة على الخريطة (أمر المالك ٣٠ ديسمبر): حافلة من أعلى بلون تركوازي،
   تشير إلى أعلى افتراضيًّا وتدور مع اتجاه السير. تُستخدم في كل خريطة داخل البرنامج. */
(function () {
  'use strict';
  // لون ثابت لكل حافلة مشتق من معرّف الجهاز — لا يتغيّر بعد إعادة التحميل.
  var PALETTE = ['#17A2B8', '#E8590C', '#2F9E44', '#7048E8', '#C2255C', '#1C7ED6',
                 '#F08C00', '#0CA678', '#B5179E', '#5C940D', '#3B5BDB', '#D6336C'];
  function cbBusColor(key) {
    var k = String(key == null ? '' : key), h = 0;
    for (var i = 0; i < k.length; i++) { h = (h * 31 + k.charCodeAt(i)) % 100000; }
    return PALETTE[h % PALETTE.length];
  }
  function shade(hex, f) {
    var n = parseInt(hex.slice(1), 16);
    var r = Math.round(((n >> 16) & 255) * f), g = Math.round(((n >> 8) & 255) * f), b = Math.round((n & 255) * f);
    return '#' + ((1 << 24) + (r << 16) + (g << 8) + b).toString(16).slice(1);
  }
  function cbBusSvg(heading, size, color) {
    var s = size || 52;
    var body = color || '#17A2B8';
    var dark = shade(body, 0.62);
    var rot = (typeof heading === 'number' && !isNaN(heading)) ? ' transform="rotate(' + heading + ' 24 24)"' : '';
    return '<svg viewBox="0 0 48 48" width="' + s + '" height="' + s + '" aria-hidden="true" '
      + 'style="display:block;filter:drop-shadow(0 2px 3px rgba(15,42,74,.45))">'
      + '<g' + rot + '>'
      // الهيكل
      + '<rect x="13" y="3.5" width="22" height="41" rx="7" fill="' + body + '" stroke="' + dark + '" stroke-width="1.6"/>'
      // الزجاج الأمامي
      + '<path d="M15.5 8.5h17a1.6 1.6 0 0 1 1.6 1.6v4.2a1.6 1.6 0 0 1-1.6 1.6h-17a1.6 1.6 0 0 1-1.6-1.6V10.1a1.6 1.6 0 0 1 1.6-1.6z" fill="#E8FBFF" opacity="0.95"/>'
      // سطح الحافلة
      + '<rect x="16.5" y="18" width="15" height="14" rx="2.5" fill="' + dark + '" opacity="0.22"/>'
      + '<line x1="24" y1="18.5" x2="24" y2="31.5" stroke="#E8FBFF" stroke-width="1" opacity="0.45"/>'
      // الزجاج الخلفي
      + '<rect x="16.5" y="34.5" width="15" height="5" rx="1.8" fill="#E8FBFF" opacity="0.8"/>'
      // العجلات
      + '<rect x="11.2" y="10.5" width="3.4" height="7.5" rx="1.7" fill="#1F2937"/>'
      + '<rect x="33.4" y="10.5" width="3.4" height="7.5" rx="1.7" fill="#1F2937"/>'
      + '<rect x="11.2" y="30" width="3.4" height="7.5" rx="1.7" fill="#1F2937"/>'
      + '<rect x="33.4" y="30" width="3.4" height="7.5" rx="1.7" fill="#1F2937"/>'
      // المصابيح الأمامية
      + '<circle cx="18" cy="5.6" r="1.5" fill="#FDE68A"/><circle cx="30" cy="5.6" r="1.5" fill="#FDE68A"/>'
      + '</g></svg>';
  }
  // علامة اسم الحافلة بجانب الأيقونة (أمر المالك ٣٠ ديسمبر).
  function cbBusLabel(name, color) {
    var t = String(name == null ? '' : name).replace(/[<>&]/g, '');
    if (!t) return '';
    return '<div class="cbbus-label" style="margin-top:2px;display:inline-block;white-space:nowrap;'
      + 'background:rgba(255,255,255,.94);border:1px solid ' + (color || '#17A2B8') + ';border-radius:8px;'
      + 'padding:1px 6px;font:700 11px/1.5 system-ui,Segoe UI,Tahoma,sans-serif;color:#0f2a4a;'
      + 'box-shadow:0 1px 3px rgba(15,42,74,.25)">' + t + '</div>';
  }
  window.cbBusSvg = cbBusSvg;
  window.cbBusColor = cbBusColor;
  window.cbBusLabel = cbBusLabel;
})();
