using CodeBus.Core.Domain;
using QRCoder;
using CodeBus.Core.Services;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace CodeBus.Web.Pdf;

/// <summary>
/// توليد PDF داخل .NET بمكتبة QuestPDF المجانية (رخصة المجتمع: مجانية للشركات تحت مليون دولار إيرادًا سنويًا).
/// الخط العربي مضمّن داخل المشروع (Noto Sans Arabic - رخصة OFL) فلا يعتمد على خطوط السيرفر،
/// وQuestPDF يشكّل العربية فتخرج الحروف موصولة وصحيحة.
/// </summary>
public static class CodeBusPdf
{
    private static bool _initialized;
    private static readonly object Gate = new();

    public const string Font = "Noto Sans Arabic";

    private const string Navy = "#0b1f3a";
    private const string Muted = "#6b7a90";
    private const string Line = "#e2e8f0";

    public static void Initialize(string contentRoot)
    {
        _contentRoot = contentRoot;
        lock (Gate)
        {
            if (_initialized) return;
            QuestPDF.Settings.License = LicenseType.Community;

            var dir = Path.Combine(contentRoot, "Assets", "fonts");
            foreach (var file in new[] { "NotoSansArabic-Regular.ttf", "NotoSansArabic-Bold.ttf" })
            {
                var path = Path.Combine(dir, file);
                if (!File.Exists(path)) continue;
                using var stream = File.OpenRead(path);
                FontManager.RegisterFont(stream);
            }

            _initialized = true;
        }
    }

    /// <summary>
    /// صورة QR بصيغة PNG تحمل نصًا واحدًا. تُستخدم للتذكرة بكود التذكرة نفسه،
    /// ومكتبة QRCoder مجانية (رخصة MIT).
    /// </summary>
    public static byte[] QrPng(string payload)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.Q);
        return new PngByteQRCode(data).GetGraphic(10);
    }

    /// <summary>
    /// البند ٨١ — باركود خطي Code 39 لرقم البوليصة، يُقرأ بماسح الكاشير العادي بجانب رمز QR.
    /// يُرسَم SVG بخطوط سوداء بعرض وحدة واحدة (الخط العريض ٣ وحدات) بلا أي مكتبة خارجية.
    /// Code 39 يقبل A-Z و0-9 و«-» و«.»، ورقم البوليصة من هذه الحروف فقط.
    /// </summary>
    private static readonly Dictionary<char, string> Code39Table = new()
    {
        ['0']="nnnwwnwnn",['1']="wnnwnnnnw",['2']="nnwwnnnnw",['3']="wnwwnnnnn",['4']="nnnwwnnnw",
        ['5']="wnnwwnnnn",['6']="nnwwwnnnn",['7']="nnnwnnwnw",['8']="wnnwnnwnn",['9']="nnwwnnwnn",
        ['A']="wnnnnwnnw",['B']="nnwnnwnnw",['C']="wnwnnwnnn",['D']="nnnnwwnnw",['E']="wnnnwwnnn",
        ['F']="nnwnwwnnn",['G']="nnnnnwwnw",['H']="wnnnnwwnn",['I']="nnwnnwwnn",['J']="nnnnwwwnn",
        ['K']="wnnnnnnww",['L']="nnwnnnnww",['M']="wnwnnnnwn",['N']="nnnnwnnww",['O']="wnnnwnnwn",
        ['P']="nnwnwnnwn",['Q']="nnnnnnwww",['R']="wnnnnnwwn",['S']="nnwnnnwwn",['T']="nnnnwnwwn",
        ['U']="wwnnnnnnw",['V']="nwwnnnnnw",['W']="wwwnnnnnn",['X']="nwnnwnnnw",['Y']="wwnnwnnnn",
        ['Z']="nwwnwnnnn",['-']="nwnnnnwnw",['.']="wwnnnnwnn",[' ']="nwwnnnwnn",['$']="nwnwnwnnn",
        ['/']="nwnwnnnwn",['+']="nwnnnwnwn",['%']="nnnwnwnwn",['*']="nwnnwnwnn"
    };

    /// <summary>رسم Code 39 كـ SVG — عرض الوحدة ١ والارتفاع ٤٠، يُقاس في الـ PDF بالنسب.</summary>
    public static string Code39Svg(string payload, int barHeight = 30)
    {
        var text = "*" + (payload ?? string.Empty).ToUpperInvariant() + "*";
        var bars = new List<bool>();
        foreach (var ch in text)
        {
            if (!Code39Table.TryGetValue(ch, out var pat)) continue;
            for (var i = 0; i < 9; i++)
            {
                var width = pat[i] == 'w' ? 3 : 1;
                var isBar = i % 2 == 0;
                for (var k = 0; k < width; k++) bars.Add(isBar);
            }
            bars.Add(false);   // فاصل بين الحروف
        }
        var total = Math.Max(bars.Count, 1);
        var sb = new System.Text.StringBuilder();
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"").Append(total)
          .Append("\" height=\"").Append(barHeight).Append("\" viewBox=\"0 0 ").Append(total).Append(" ").Append(barHeight).Append("\" preserveAspectRatio=\"none\">");
        sb.Append("<rect x=\"0\" y=\"0\" width=\"").Append(total).Append("\" height=\"").Append(barHeight).Append("\" fill=\"#FFFFFF\"/>");
        for (var i = 0; i < bars.Count; i++)
            if (bars[i]) sb.Append("<rect x=\"").Append(i).Append("\" y=\"0\" width=\"1\" height=\"").Append(barHeight).Append("\" fill=\"#000000\"/>");
        sb.Append("</svg>");
        return sb.ToString();
    }

    /// <summary>تذكرة ٨٠ مم لطابعة حرارية.</summary>
    /// <summary>
    /// ملصق شحنة (طلب المالك ٢٧ ديسمبر): ٥٠×٧٠ مم يُلصق على الشحنة، أو ورقة A4 لعدة ملصقات.
    /// فيه: الشركة وهاتفها، رقم البوليصة، QR يُقرأ بالكاميرا ويفتح شاشة البوليصة،
    /// المرسل والمرسل إليه وتليفونهما، الوجهة، عدد القطع، السعر، التاريخ.
    /// </summary>
    public static byte[] ShipmentLabel(CodeBus.Core.Domain.Shipment s, string? fromStation, string? toStation,
        string company, string? phone, string? url, bool a4 = false)
    {
        var qr = url is null ? null : QrPng(url);
        var when = Fmt.ToCairo(s.AtUtc).ToString("yyyy-MM-dd HH:mm");
        return Document.Create(document =>
        {
            document.Page(page =>
            {
                page.Size(a4 ? PageSizes.A4 : new PageSize(50, 70, Unit.Millimetre));
                page.Margin(a4 ? 8 : 2, Unit.Millimetre);
                page.DefaultTextStyle(x => x.FontSize(a4 ? 11 : 8.5f).FontFamily(Font));
                page.Content().Column(col =>
                {
                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Text(company).FontSize(a4 ? 14 : 11).Bold();
                            c.Item().Text("هاتف: " + (phone ?? "—")).FontSize(a4 ? 10 : 8.5f);
                        });
                        if (qr is not null)
                            row.ConstantItem(a4 ? 34 : 20).Image(qr).FitArea();
                    });
                    col.Item().PaddingTop(3).Text("بوليصة شحن").FontSize(a4 ? 12 : 9).Bold();
                    col.Item().Text(s.Code).FontSize(a4 ? 16 : 11.5f).Bold();
                    col.Item().PaddingTop(2).LineHorizontal(0.7f);
                    col.Item().PaddingTop(3).Text("من: " + (s.SenderName ?? "—") + " · " + (s.SenderPhone ?? "")).FontSize(a4 ? 10 : 8.5f);
                    col.Item().Text("إلى: " + (s.ReceiverName ?? "—") + " · " + (s.ReceiverPhone ?? "")).FontSize(a4 ? 10 : 8.5f);
                    col.Item().Text("الوجهة: " + (fromStation ?? "—") + " ← " + (toStation ?? "—")).FontSize(a4 ? 10 : 8.5f);
                    col.Item().PaddingTop(2).Text("القطع: " + Fmt.Int(s.Pieces) + " · السعر: " + Fmt.Money(s.Amount)).FontSize(a4 ? 10 : 8.5f);
                    col.Item().Text("التاريخ: " + when).FontSize(a4 ? 9 : 7.5f);
                });
            });
        }).GeneratePdf();
    }

    // ===== تصاميم ملصق الشحنة ٥٠×٧٠ مم (طلب المالك ٢٧ ديسمبر: «حسّن شكل البوليصة، جمّلها») =====
    // ثلاثة تصاميم مختلفة فعلًا: «frame» إطار وخانات · «band» شريط علوي ملوّن · «ticket» خطوط فاصلة كتذكرة.
    // وكل تصميم يُطبع بالألوان أو بالأسود فقط (حراري) عبر mono = true.

    /// <summary>مسار شعار الشركة المحمّل من wwwroot — يُستخدم صورةً لا كتابة.</summary>
    private static byte[]? LogoBytes()
    {
        try
        {
            var p = Path.Combine(_contentRoot ?? AppContext.BaseDirectory, "wwwroot", "img", "logo.png");
            if (!File.Exists(p)) p = Path.Combine(_contentRoot ?? AppContext.BaseDirectory, "wwwroot", "img", "kodbus-logo.png");
            return File.Exists(p) ? File.ReadAllBytes(p) : null;
        }
        catch { return null; }
    }

    private static string _contentRoot = AppContext.BaseDirectory;

    public static byte[] ShipmentLabelStyled(CodeBus.Core.Domain.Shipment s, string? fromStation, string? toStation,
        string company, string? phone, string? url, string style = "frame", bool mono = false, bool a4 = false)
    {
        var qr = url is null ? null : QrPng(url);
        var logo = LogoBytes();
        var when = Fmt.ToCairo(s.AtUtc).ToString("yyyy-MM-dd HH:mm");
        var accent = mono ? "#000000" : "#E8920A";
        var ink = "#111111";
        var soft = mono ? "#000000" : "#555555";
        const string disclaimer = "الشركة غير مسؤولة عن المحتوى، والتعويض ١٠٠ ج.م";

        byte[] Build()
        {
            return Document.Create(document =>
            {
                document.Page(page =>
                {
                    page.Size(a4 ? PageSizes.A4 : new PageSize(50, 70, Unit.Millimetre));
                    page.Margin(a4 ? 8 : 2, Unit.Millimetre);
                    page.DefaultTextStyle(x => x.FontSize(a4 ? 10 : 7).FontFamily(Font).FontColor(ink));
                    page.Content().Element(root =>
                    {
                        // هامش القص: إطار خارجي رقيق في كل التصاميم.
                        root.Border(0.4f).BorderColor(mono ? "#000000" : "#CBD5E1").Padding(1.5f, Unit.Millimetre).Column(col =>
                        {
                            void Header(bool inverted)
                            {
                                col.Item().Row(row =>
                                {
                                    row.RelativeItem().Column(c =>
                                    {
                                        c.Item().Text(company).FontSize(a4 ? 13 : 8.5f).Bold().FontColor(inverted ? "#FFFFFF" : ink);
                                        c.Item().Text(phone ?? "—").FontSize(a4 ? 9 : 6.4f).FontColor(inverted ? "#FFFFFF" : soft);
                                    });
                                    if (logo is not null)
                                        row.ConstantItem(a4 ? 26 : 14).Image(logo).FitArea();
                                });
                            }

                            void Field(string label, string value, bool boxed)
                            {
                                if (boxed)
                                {
                                    col.Item().BorderBottom(0.4f).BorderColor(mono ? "#000000" : "#E2E8F0").PaddingVertical(1).Row(r =>
                                    {
                                        r.RelativeItem().Text(value).FontSize(a4 ? 11 : 7.2f).Bold();
                                        r.ConstantItem(a4 ? 42 : 22).Text(label).FontSize(a4 ? 8 : 5f).FontColor(soft);
                                    });
                                }
                                else
                                {
                                    col.Item().Row(r =>
                                    {
                                        r.RelativeItem().Text(value).FontSize(a4 ? 10 : 7.2f).Bold();
                                        r.ConstantItem(a4 ? 42 : 22).Text(label).FontSize(a4 ? 8 : 5f).FontColor(soft);
                                    });
                                }
                            }

                            void Footer()
                            {
                                col.Item().PaddingTop(1).LineHorizontal(0.4f);
                                col.Item().PaddingTop(1).Text(disclaimer).FontSize(a4 ? 7.5f : 4.4f).FontColor(soft);
                            }

                            if (style == "band")
                            {
                                // (ب) شريط علوي ملوّن
                                col.Item().Background(accent).Padding(1.2f, Unit.Millimetre).Row(row =>
                                {
                                    row.RelativeItem().Column(c =>
                                    {
                                        c.Item().Text(company).FontSize(a4 ? 13 : 8.5f).Bold().FontColor("#FFFFFF");
                                        c.Item().Text(phone ?? "—").FontSize(a4 ? 9 : 6.4f).FontColor("#FFFFFF");
                                    });
                                    if (logo is not null) row.ConstantItem(a4 ? 26 : 14).Image(logo).FitArea();
                                });
                                col.Item().PaddingTop(1).Row(r =>
                                {
                                    r.RelativeItem().Column(c =>
                                    {
                                        // البند ٨١ (اختيار المالك): الباركود يحلّ محل سطر «بوليصة شحن» الصغير.
                                        c.Item().Width(a4 ? 62 : 30, Unit.Millimetre).Svg(Code39Svg(s.Code, a4 ? 30 : 17));
                                        c.Item().Text(s.Code).FontSize(a4 ? 20 : 12).Bold();
                                    });
                                    if (qr is not null) r.ConstantItem(a4 ? 40 : 12).Image(qr).FitArea();
                                });
                                Field("المرسل", s.SenderName + " · " + s.SenderPhone, false);
                                Field("المستلم", s.ReceiverName + " · " + s.ReceiverPhone, false);
                                Field("الوجهة", (fromStation ?? "—") + " ← " + (toStation ?? "—"), false);
                                Field("القطع · السعر", Fmt.Int(s.Pieces) + " · " + Fmt.Money(s.Amount), false);
                                Field("التاريخ", when, false);
                                Footer();
                            }
                            else if (style == "ticket")
                            {
                                // (ج) تذكرة سفر: خطوط فاصلة متقطعة
                                Header(false);
                                col.Item().PaddingVertical(2).LineHorizontal(0.5f);
                                col.Item().Row(r =>
                                {
                                    r.RelativeItem().Column(c =>
                                    {
                                        // البند ٨١: الباركود مكان عنوان «رقم البوليصة» الصغير.
                                        c.Item().Width(a4 ? 62 : 30, Unit.Millimetre).Svg(Code39Svg(s.Code, a4 ? 30 : 17));
                                        c.Item().Text(s.Code).FontSize(a4 ? 19 : 11.5f).Bold();
                                    });
                                    if (qr is not null) r.ConstantItem(a4 ? 40 : 12).Image(qr).FitArea();
                                });
                                col.Item().PaddingVertical(2).LineHorizontal(0.5f);
                                Field("المرسل", s.SenderName + " · " + s.SenderPhone, false);
                                Field("المستلم", s.ReceiverName + " · " + s.ReceiverPhone, false);
                                Field("الوجهة", (fromStation ?? "—") + " ← " + (toStation ?? "—"), false);
                                Field("القطع · السعر", Fmt.Int(s.Pieces) + " · " + Fmt.Money(s.Amount), false);
                                Field("التاريخ", when, false);
                                col.Item().PaddingTop(2).LineHorizontal(0.5f);
                                col.Item().PaddingTop(1).Text(disclaimer).FontSize(a4 ? 7.5f : 4.4f).FontColor(soft);
                            }
                            else
                            {
                                // (أ) إطار وخانات
                                Header(false);
                                col.Item().PaddingTop(1).Border(0.5f).BorderColor(accent).Padding(1.2f).Row(r =>
                                {
                                    r.RelativeItem().Column(c =>
                                    {
                                        // البند ٨١ (اختيار المالك): الباركود يحلّ محل سطر «بوليصة شحن» الصغير،
                                        // بنفس ارتفاع السطر — فلا يتغيّر أي مقاس ولا سطر آخر في الملصق.
                                        c.Item().Width(a4 ? 62 : 30, Unit.Millimetre).Svg(Code39Svg(s.Code, a4 ? 30 : 17));
                                        c.Item().Text(s.Code).FontSize(a4 ? 19 : 11.5f).Bold();
                                    });
                                    if (qr is not null) r.ConstantItem(a4 ? 40 : 12).Image(qr).FitArea();
                                });
                                col.Item().PaddingTop(2);
                                Field("المرسل", s.SenderName + " · " + s.SenderPhone, true);
                                Field("المستلم", s.ReceiverName + " · " + s.ReceiverPhone, true);
                                Field("الوجهة", (fromStation ?? "—") + " ← " + (toStation ?? "—"), true);
                                Field("القطع · السعر", Fmt.Int(s.Pieces) + " · " + Fmt.Money(s.Amount), true);
                                Field("التاريخ", when, true);
                                Footer();
                            }
                        });
                    });
                });
            }).GeneratePdf();
        }

        return Build();
    }

    /// <summary>ورقة A4 بعدة ملصقات (شبكة ٣×٤) — لكل بوليصة ملصقها.</summary>
    public static byte[] ShipmentLabelsSheet(IReadOnlyList<(CodeBus.Core.Domain.Shipment S, string? From, string? To)> rows,
        string company, string? phone, Func<CodeBus.Core.Domain.Shipment, string> urlOf)
    {
        return Document.Create(document =>
        {
            document.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(6, Unit.Millimetre);
                page.DefaultTextStyle(x => x.FontSize(7).FontFamily(Font));
                page.Content().Column(col =>
                {
                    foreach (var chunk in rows.Chunk(3))
                    {
                        col.Item().Row(row =>
                        {
                            foreach (var (s, from, to) in chunk)
                            {
                                row.RelativeItem().Padding(2).Border(0.5f).Padding(3).Column(c =>
                                {
                                    c.Item().Text(company).FontSize(8).Bold();
                                    c.Item().Text(s.Code).FontSize(9).Bold();
                                    var qr = QrPng(urlOf(s));
                                    c.Item().Height(18).Image(qr).FitArea();
                                    c.Item().Text((s.ReceiverName ?? "—")).FontSize(7);
                                    c.Item().Text((s.ReceiverPhone ?? "")).FontSize(6);
                                    c.Item().Text((from ?? "—") + " ← " + (to ?? "—")).FontSize(6.5f);
                                    c.Item().Text("قطع " + Fmt.Int(s.Pieces) + " · " + Fmt.Money(s.Amount)).FontSize(6.5f);
                                });
                            }
                        });
                    }
                });
            });
        }).GeneratePdf();
    }

    /// <summary>
    /// بوليصة شحن 80 مم — للمشاركة على واتساب كملف PDF وحده (بلا نص في المحادثة).
    /// </summary>
    public static byte[] ShipmentSlip(CodeBus.Core.Domain.Shipment s, string? fromStation, string? toStation,
        string company = "كود باص", string? phone = null, string? url = null)
    {
        var qr = QrPng(url ?? s.Code);
        return Document.Create(document =>
        {
            document.Page(page =>
            {
                // صفحة واحدة ٨٠×١٤٠ مم (طلب المالك ٢٧ ديسمبر: كانت تخرج صفحتين والثانية شبه فارغة).
                page.Size(new PageSize(80, 140, Unit.Millimetre));
                page.Margin(3, Unit.Millimetre);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(x => x.FontFamily(Font).FontSize(7.6f).FontColor(Navy));
                page.Content().Column(col =>
                {
                    col.Spacing(1.5f);
                    col.Item().AlignCenter().Text(company).FontSize(13).Bold();
                    col.Item().AlignCenter().Text("بوليصة شحن").FontSize(8).FontColor(Muted);
                    if (!string.IsNullOrWhiteSpace(phone)) col.Item().AlignCenter().Text(phone).FontSize(7.5f).Bold();
                    col.Item().PaddingTop(2).LineHorizontal(0.7f);
                    // رقم البوليصة + الباركود في صدر الورقة: يُقرأ من أول نظرة.
                    col.Item().Row(r =>
                    {
                        r.RelativeItem().Column(c =>
                        {
                            c.Item().Text("رقم البوليصة").FontSize(6.5f).FontColor(Muted);
                            c.Item().Text(s.Code).FontSize(11).Bold();
                        });
                        r.ConstantItem(20, Unit.Millimetre).Image(qr).FitArea();
                    });
                    col.Item().LineHorizontal(0.7f);
                    Row(col, "التاريخ", Fmt.DateTime12(s.AtUtc));
                    Row(col, "من موقف", fromStation ?? "—");
                    Row(col, "إلى موقف", toStation ?? "—");
                    Row(col, "عدد الطرود", s.Pieces.ToString());
                    Row(col, "المرسل", s.SenderName);
                    Row(col, "هاتف المرسل", s.SenderPhone);
                    Row(col, "المستلم", s.ReceiverName);
                    Row(col, "هاتف المستلم", s.ReceiverPhone);
                    col.Item().LineHorizontal(0.7f);
                    Row(col, "الأجرة", Fmt.Money(s.Amount));
                    Row(col, "الحالة", s.IsPaid ? "مدفوعة" : "غير مدفوعة");
                    if (!string.IsNullOrWhiteSpace(s.Note)) Row(col, "ملاحظة", s.Note!);
                    col.Item().PaddingTop(2).AlignCenter().Text("الشركة غير مسؤولة عن المحتوى، والتعويض ١٠٠ ج.م").FontSize(6).FontColor(Muted);
                    col.Item().AlignCenter().Text("رقم التحقق: " + VerificationService.Code("shipment", s.Code)).FontSize(7).Bold();
                    col.Item().AlignCenter().Text("احتفظ بالبوليصة حتى الاستلام").FontSize(6).FontColor(Muted);
                });
            });
        }).GeneratePdf();
    }

    /// <summary>
    /// إيصال تسليم طرد ٨٠ مم (قرار المالك ٢٧ ديسمبر): يُطبع ويُوقَّع عند التسليم،
    /// فيثبت من استلم فعلًا ومتى وبيد أي موظف — ورقم البوليصة وباركودها على الإيصال.
    /// </summary>
    public static byte[] ShipmentDeliveryReceipt(CodeBus.Core.Domain.Shipment s, string? fromStation, string? toStation,
        string company = "كود باص", string? phone = null)
    {
        return Document.Create(document =>
        {
            document.Page(page =>
            {
                page.Size(new PageSize(80, 180, Unit.Millimetre));
                page.Margin(3, Unit.Millimetre);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(x => x.FontFamily(Font).FontSize(8f).FontColor(Navy));
                page.Content().Column(col =>
                {
                    col.Spacing(1.5f);
                    col.Item().AlignCenter().Text(company).FontSize(13).Bold();
                    col.Item().AlignCenter().Text("إيصال تسليم طرد").FontSize(9).Bold().FontColor(Muted);
                    if (!string.IsNullOrWhiteSpace(phone)) col.Item().AlignCenter().Text(phone).FontSize(7.5f).Bold();
                    col.Item().PaddingVertical(2).LineHorizontal(0.7f);
                    Row(col, "رقم البوليصة", s.Code);
                    Row(col, "تاريخ التسليم", s.DeliveredAtUtc is null ? "—" : Fmt.DateTime12(s.DeliveredAtUtc.Value));
                    Row(col, "سُلِّم بيد", s.DeliveredBy ?? "—");
                    Row(col, "من موقف", fromStation ?? "—");
                    Row(col, "إلى موقف", toStation ?? "—");
                    Row(col, "المرسل", s.SenderName);
                    Row(col, "المستلم", string.IsNullOrWhiteSpace(s.ReceivedByName) ? s.ReceiverName : s.ReceivedByName!);
                    Row(col, "هاتف المستلم", string.IsNullOrWhiteSpace(s.ReceivedByPhone) ? s.ReceiverPhone : s.ReceivedByPhone!);
                    Row(col, "عدد الطرود", s.Pieces.ToString());
                    Row(col, "الأجرة", Fmt.Money(s.Amount));
                    Row(col, "الحالة", s.IsPaid ? "مدفوعة" : "غير مدفوعة");
                    col.Item().PaddingVertical(2).LineHorizontal(0.7f);
                    col.Item().Text("استلمت الطرد بحالة سليمة، بعدد الطرود المذكور.").FontSize(7).FontColor(Muted);
                    col.Item().PaddingTop(10).Text("توقيع المستلم: ..................................").FontSize(7.5f);
                    col.Item().PaddingTop(10).Text("توقيع الموظف: ..................................").FontSize(7.5f);
                    col.Item().PaddingTop(4).AlignCenter().Width(22, Unit.Millimetre).Image(QrPng(s.Code));
                    col.Item().AlignCenter().Text(s.Code).FontSize(7.5f).Bold();
                    col.Item().AlignCenter().Text("رقم التحقق: " + VerificationService.Code("shipment", s.Code)).FontSize(7.5f).Bold();
                });
            });
        }).GeneratePdf();
    }

    /// <summary>
    /// إيصال شحن محفظة 80 مم — للمشاركة على واتساب كملف PDF وحده (بلا نص في المحادثة).
    /// </summary>
    public static byte[] WalletReceipt(int id, string passenger, string phoneNumber, string method,
        string? reference, string status, decimal amount, bool credit, decimal balanceAfter,
        DateTime atUtc, string company = "كود باص", string? companyPhone = null)
    {
        return Document.Create(document =>
        {
            document.Page(page =>
            {
                page.Size(new PageSize(80, 150, Unit.Millimetre));
                page.Margin(3, Unit.Millimetre);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(x => x.FontFamily(Font).FontSize(8.5f).FontColor(Navy));
                page.Content().Column(col =>
                {
                    col.Spacing(3);
                    col.Item().AlignCenter().Text(company).FontSize(15).Bold();
                    col.Item().AlignCenter().Text("إيصال شحن محفظة").FontSize(9).FontColor(Muted);
                    if (!string.IsNullOrWhiteSpace(companyPhone)) col.Item().AlignCenter().Text(companyPhone).FontSize(8).Bold();
                    col.Item().PaddingVertical(3).LineHorizontal(0.7f);
                    Row(col, "رقم الإيصال", id.ToString());
                    Row(col, "الراكب", passenger);
                    Row(col, "الجوال", phoneNumber);
                    Row(col, "الطريقة", method);
                    if (!string.IsNullOrWhiteSpace(reference)) Row(col, "رقم العملية", reference!);
                    Row(col, "الحالة", status);
                    Row(col, "الوقت", Fmt.DateTime12(atUtc));
                    col.Item().PaddingVertical(3).LineHorizontal(0.7f);
                    Row(col, credit ? "المبلغ المشحون" : "المبلغ المخصوم", (credit ? "+" : "-") + Fmt.Money(amount));
                    Row(col, "الرصيد بعد الحركة", Fmt.Money(balanceAfter));
                    col.Item().PaddingTop(6).AlignCenter().Image(QrPng(string.IsNullOrWhiteSpace(companyPhone) ? "KODBUS" : companyPhone!)).FitWidth();
                    col.Item().PaddingTop(3).AlignCenter().Text("كود باص — احتفظ بالإيصال").FontSize(7).FontColor(Muted);
                });
            });
        }).GeneratePdf();
    }

    public static byte[] Ticket(Ticket ticket, Trip trip, string company = "كود باص", string? phone = null,
        string? boardStationName = null, string? boardMapUrl = null, string? size = null)
    {
        // طلب main ٢٦ ديسمبر: زر «تنزيل PDF» يحترم المقاس المختار (A4 أو حراري ٨٠ مم).
        var a4 = string.Equals(size, "a4", StringComparison.OrdinalIgnoreCase);
        // تذكرة رول ٨٠ مم بطول مضغوط (طلب المالك ٢٦ ديسمبر): ~١١ سم بلا حذف أي بيان.
        // الاختبار PdfTicketHeightTests يفشل إن تجاوز الارتفاع ١٢ سم.
        return Document.Create(document =>
        {
            document.Page(page =>
            {
                page.Size(a4 ? PageSizes.A4 : new PageSize(80, 110, Unit.Millimetre));
                page.Margin(a4 ? 12 : 2.5f, Unit.Millimetre);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(x => x.FontFamily(Font).FontSize(7.5f).FontColor(Navy));

                page.Content().Column(col =>
                {
                    col.Spacing(1.5f);

                    col.Item().AlignCenter().Text(company).FontSize(11).Bold();
                    var sub = (trip.Office?.Name ?? "شركة النقل الجماعي") + (string.IsNullOrWhiteSpace(phone) ? "" : " · " + phone);
                    col.Item().AlignCenter().Text(sub).FontSize(6).FontColor(Muted);
                    col.Item().PaddingVertical(1.5f).LineHorizontal(0.5f);

                    // رقم التذكرة في سطر مستقل بعرض الورقة كاملًا — لا يُكسر أبدًا.
                    col.Item().AlignCenter().Text(t => { t.Span("رقم التذكرة  ").FontSize(6).FontColor(Muted); t.Span(ticket.TicketNumber).FontSize(7).Bold(); });
                    Pair(col, "خط السير", trip.LineName, "الانطلاق", Fmt.DateTime12(trip.DepartureAtUtc));
                    Pair(col, "الحافلة", trip.BusNumber, "الكرسي", ticket.SeatNumber.ToString());
                    Pair(col, "الراكب", ticket.PassengerName, "الهاتف",
                        string.IsNullOrWhiteSpace(ticket.PassengerPhone) ? "—" : ticket.PassengerPhone!);
                    Pair(col, "السائق", trip.Driver?.FullName ?? "—", "الخصم", ticket.Discount > 0 ? Fmt.Money(ticket.Discount) : "—");

                    col.Item().PaddingVertical(1.5f).LineHorizontal(0.5f);
                    // السعر مع طريقة الدفع والمتبقي في سطر واحد بعرض الورقة
                    var due = ticket.Price - ticket.Discount - ticket.PaidAmount;
                    var priceLine = Fmt.Money(ticket.Price - ticket.Discount) + " · " + Fmt.PaySplit(ticket.PaidCash, ticket.PaidWallet, ticket.PaidInsta, ticket.PaidSub)
                        + (due > 0 ? " · متبقٍ " + Fmt.Money(due) : " · مدفوعة");
                    col.Item().AlignCenter().Text(t => { t.Span("الإجمالي  ").FontSize(6).FontColor(Muted); t.Span(priceLine).FontSize(7).Bold(); });

                    var stLabel = string.IsNullOrWhiteSpace(boardStationName) || boardStationName == "\u2014" ? null : boardStationName;
                    if (!string.IsNullOrWhiteSpace(boardMapUrl))
                    {
                        col.Item().Row(r =>
                        {
                            r.RelativeItem().AlignRight().AlignMiddle().Text("موقع الصعود: " + (stLabel ?? "—")).FontSize(6.5f).Bold();
                            r.ConstantItem(13, Unit.Millimetre).Image(QrPng(boardMapUrl!));
                        });
                    }
                    else
                    {
                        col.Item().Text(stLabel is null ? "موقع الصعود غير مسجَّل" : "موقع الصعود: " + stLabel + " — غير مسجَّل")
                            .FontSize(6).FontColor(Muted);
                    }

                    // QR التذكرة + رقمها في سطر واحد مع تاريخ الإصدار
                    col.Item().Row(r =>
                    {
                        r.ConstantItem(19, Unit.Millimetre).Image(QrPng(ticket.TicketNumber));
                        r.RelativeItem().PaddingRight(2).Column(c2 =>
                        {
                            c2.Item().Text(ticket.TicketNumber).FontSize(7.5f).Bold();
                            c2.Item().Text("أُصدرت " + Fmt.DateTime12(ticket.IssuedAtUtc)).FontSize(5.8f).FontColor(Muted);
                            c2.Item().Text(ticket.Status == TicketStatus.Issued ? "سارية - أظهرها عند الصعود" : "ملغاة").FontSize(5.8f).FontColor(Muted);
                            c2.Item().Text("رقم التحقق: " + VerificationService.Code("ticket", ticket.TicketNumber)).FontSize(6.2f).Bold();
                            c2.Item().Text("شكرًا لسفركم مع كود باص").FontSize(5.8f).FontColor(Muted);
                        });
                    });
                });
            });
        }).GeneratePdf();
    }

    /// <summary>سطر مزدوج: بيانان وقيمتاهما في سطر واحد، بلا التصاق نص عربي بقيمته.</summary>
    private static void Pair(ColumnDescriptor col, string label1, string value1, string label2, string value2)
    {
        col.Item().Row(r =>
        {
            r.RelativeItem().AlignRight().Text(t => { t.Span(label1 + " ").FontSize(6.5f).FontColor(Muted); t.Span(value1).FontSize(7.5f).Bold(); });
            r.ConstantItem(2, Unit.Millimetre);
            r.RelativeItem().AlignRight().Text(t => { t.Span(label2 + " ").FontSize(6.5f).FontColor(Muted); t.Span(value2).FontSize(7.5f).Bold(); });
        });
    }

    /// <summary>فاتورة ضريبية A5: ترويسة الشركة ورقمها الضريبي، بيانات العميل، السطور، والإجماليات.</summary>
    public static byte[] Invoice(SalesInvoice inv, string company = "كود باص", string? phone = null, string? taxNo = null,
        bool showTaxNumber = true, bool showPhone = true, bool showNote = true)
    {
        return Document.Create(document =>
        {
            document.Page(page =>
            {
                page.Size(new PageSize(148, 210, Unit.Millimetre));
                page.Margin(8, Unit.Millimetre);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(x => x.FontFamily(Font).FontSize(9f).FontColor(Navy));

                page.Content().Column(col =>
                {
                    col.Spacing(4);
                    col.Item().Row(r =>
                    {
                        r.RelativeItem().Column(c =>
                        {
                            c.Item().Text(company).FontSize(15).Bold();
                            if (showPhone && !string.IsNullOrWhiteSpace(phone)) c.Item().Text(phone!).FontSize(8).FontColor(Muted);
                            if (showTaxNumber && !string.IsNullOrWhiteSpace(taxNo)) c.Item().Text("الرقم الضريبي: " + taxNo).FontSize(8).FontColor(Muted);
                        });
                        r.ConstantItem(60, Unit.Millimetre).AlignLeft().Column(c =>
                        {
                            c.Item().AlignLeft().Text("فاتورة بيع ضريبية").FontSize(12).Bold();
                            c.Item().AlignLeft().Text(inv.Number).FontSize(9);
                            c.Item().AlignLeft().Text(Fmt.DateTime12(inv.IssuedAtUtc)).FontSize(8).FontColor(Muted);
                        });
                    });

                    col.Item().PaddingVertical(3).LineHorizontal(0.8f);
                    Row(col, "العميل", inv.CustomerName);
                    if (!string.IsNullOrWhiteSpace(inv.CustomerTaxNumber)) Row(col, "الرقم الضريبي للعميل", inv.CustomerTaxNumber!);
                    if (!string.IsNullOrWhiteSpace(inv.CustomerPhone)) Row(col, "الهاتف", inv.CustomerPhone!);

                    col.Item().PaddingTop(4).Table(table =>
                    {
                        table.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(4); c.RelativeColumn(1.2f); c.RelativeColumn(2); c.RelativeColumn(1.5f); c.RelativeColumn(2);
                        });
                        table.Header(h =>
                        {
                            h.Cell().Background("#f4f7fb").Padding(3).Text("الوصف").Bold();
                            h.Cell().Background("#f4f7fb").Padding(3).Text("الكمية").Bold();
                            h.Cell().Background("#f4f7fb").Padding(3).Text("سعر الوحدة").Bold();
                            h.Cell().Background("#f4f7fb").Padding(3).Text("خصم").Bold();
                            h.Cell().Background("#f4f7fb").Padding(3).Text("الإجمالي").Bold();
                        });
                        foreach (var l in inv.Lines)
                        {
                            table.Cell().Padding(3).Text(l.Description);
                            table.Cell().Padding(3).Text(l.Quantity.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
                            table.Cell().Padding(3).Text(Fmt.Money(l.UnitPrice));
                            table.Cell().Padding(3).Text(Fmt.Money(l.Discount));
                            table.Cell().Padding(3).Text(Fmt.Money(l.LineTotal));
                        }
                    });

                    col.Item().PaddingTop(6).AlignLeft().Column(t =>
                    {
                        t.Item().Text("الإجمالي قبل الضريبة: " + Fmt.Money(inv.SubTotal)).FontSize(9);
                        t.Item().Text($"ضريبة القيمة المضافة ({inv.TaxPercent}٪): " + Fmt.Money(inv.TaxTotal)).FontSize(9);
                        t.Item().Text("الإجمالي المستحق: " + Fmt.Money(inv.GrandTotal)).FontSize(12).Bold();
                    });

                    if (showNote && !string.IsNullOrWhiteSpace(inv.Note))
                        col.Item().PaddingTop(4).Text(inv.Note!).FontSize(8).FontColor(Muted);
                    col.Item().PaddingTop(4).Text("رقم التحقق: " + VerificationService.Code("invoice", inv.Number)).FontSize(9).Bold();
                    col.Item().PaddingTop(6).Text("هذه الفاتورة صادرة إلكترونيًا من نظام " + company + ".")
                        .FontSize(7).FontColor(Muted);
                });
            });
        }).GeneratePdf();
    }

    /// <summary>عرض سعر كملف PDF — يُرسل واتساب كملف وحده بلا أي نص (قاعدة المالك).</summary>
    public static byte[] Quote(CodeBus.Core.Domain.Quote quote, string company = "كود باص", string? phone = null)
    {
        return Document.Create(document =>
        {
            document.Page(page =>
            {
                page.Size(new PageSize(148, 210, Unit.Millimetre));
                page.Margin(8, Unit.Millimetre);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(x => x.FontFamily(Font).FontSize(9f).FontColor(Navy));

                page.Content().Column(col =>
                {
                    col.Spacing(4);
                    col.Item().Row(r =>
                    {
                        r.RelativeItem().Column(c =>
                        {
                            c.Item().Text(company).FontSize(15).Bold();
                            if (!string.IsNullOrWhiteSpace(phone)) c.Item().Text(phone!).FontSize(8).FontColor(Muted);
                        });
                        r.ConstantItem(60, Unit.Millimetre).AlignLeft().Column(c =>
                        {
                            c.Item().AlignLeft().Text("عرض سعر").FontSize(12).Bold();
                            c.Item().AlignLeft().Text(quote.Number).FontSize(9);
                            c.Item().AlignLeft().Text(Fmt.DateTime12(quote.IssuedAtUtc)).FontSize(8).FontColor(Muted);
                        });
                    });

                    col.Item().PaddingVertical(3).LineHorizontal(0.8f);
                    Row(col, "العميل", quote.CustomerName);
                    if (!string.IsNullOrWhiteSpace(quote.CustomerPhone)) Row(col, "الهاتف", quote.CustomerPhone!);
                    Row(col, "صالح حتى", Fmt.Date(quote.ValidUntil));
                    Row(col, "الحالة", CodeBus.Core.Domain.Quote.StatusName(quote.Status));

                    col.Item().PaddingTop(4).Table(table =>
                    {
                        table.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(4); c.RelativeColumn(1.2f); c.RelativeColumn(2); c.RelativeColumn(1.5f); c.RelativeColumn(2);
                        });
                        table.Header(h =>
                        {
                            h.Cell().Background("#f4f7fb").Padding(3).Text("الوصف").Bold();
                            h.Cell().Background("#f4f7fb").Padding(3).Text("الكمية").Bold();
                            h.Cell().Background("#f4f7fb").Padding(3).Text("سعر الوحدة").Bold();
                            h.Cell().Background("#f4f7fb").Padding(3).Text("خصم").Bold();
                            h.Cell().Background("#f4f7fb").Padding(3).Text("الإجمالي").Bold();
                        });
                        foreach (var l in quote.Lines)
                        {
                            table.Cell().Padding(3).Text(l.Description);
                            table.Cell().Padding(3).Text(l.Quantity.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
                            table.Cell().Padding(3).Text(Fmt.Money(l.UnitPrice));
                            table.Cell().Padding(3).Text(Fmt.Money(l.Discount));
                            table.Cell().Padding(3).Text(Fmt.Money(l.LineTotal));
                        }
                    });

                    col.Item().PaddingTop(6).AlignLeft().Column(t =>
                    {
                        t.Item().Text("الإجمالي قبل الضريبة: " + Fmt.Money(quote.SubTotal)).FontSize(9);
                        t.Item().Text($"ضريبة القيمة المضافة ({quote.TaxPercent}٪): " + Fmt.Money(quote.TaxTotal)).FontSize(9);
                        t.Item().Text("الإجمالي: " + Fmt.Money(quote.GrandTotal)).FontSize(12).Bold();
                    });

                    if (!string.IsNullOrWhiteSpace(quote.Note))
                        col.Item().PaddingTop(4).Text(quote.Note!).FontSize(8).FontColor(Muted);
                    col.Item().PaddingTop(4).Text("رقم التحقق: " + VerificationService.Code("quote", quote.Number)).FontSize(9).Bold();
                    col.Item().PaddingTop(6).Text("عرض سعر غير ملزم — يُحوَّل إلى فاتورة ضريبية عند الموافقة. صادر إلكترونيًا من نظام " + company + ".")
                        .FontSize(7).FontColor(Muted);
                });
            });
        }).GeneratePdf();
    }

    /// <summary>إشعار دائن/مدين كملف PDF — يُرسل واتساب كملف وحده بلا أي نص (قاعدة المالك).</summary>
    public static byte[] CreditNote(CodeBus.Core.Domain.CreditNote note, string company = "كود باص",
        string? phone = null, string? taxNo = null, string? invoiceNumber = null)
    {
        return Document.Create(document =>
        {
            document.Page(page =>
            {
                page.Size(new PageSize(148, 210, Unit.Millimetre));
                page.Margin(8, Unit.Millimetre);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(x => x.FontFamily(Font).FontSize(9f).FontColor(Navy));

                page.Content().Column(col =>
                {
                    col.Spacing(4);
                    col.Item().Row(r =>
                    {
                        r.RelativeItem().Column(c =>
                        {
                            c.Item().Text(company).FontSize(15).Bold();
                            if (!string.IsNullOrWhiteSpace(phone)) c.Item().Text(phone!).FontSize(8).FontColor(Muted);
                            if (!string.IsNullOrWhiteSpace(taxNo)) c.Item().Text("الرقم الضريبي: " + taxNo).FontSize(8).FontColor(Muted);
                        });
                        r.ConstantItem(60, Unit.Millimetre).AlignLeft().Column(c =>
                        {
                            c.Item().AlignLeft().Text(CodeBus.Core.Domain.CreditNote.KindName(note.Kind)).FontSize(12).Bold();
                            c.Item().AlignLeft().Text(note.Number).FontSize(9);
                            c.Item().AlignLeft().Text(Fmt.DateTime12(note.IssuedAtUtc)).FontSize(8).FontColor(Muted);
                        });
                    });

                    col.Item().PaddingVertical(3).LineHorizontal(0.8f);
                    Row(col, "العميل", note.CustomerName);
                    Row(col, "الفاتورة المرتبطة", string.IsNullOrWhiteSpace(invoiceNumber) ? "— (مستند مستقل)" : invoiceNumber!);
                    Row(col, "المبلغ", Fmt.Money(note.Amount));
                    Row(col, "السبب", note.Reason);
                    Row(col, "الحالة", CodeBus.Core.Domain.CreditNote.StatusName(note.Status)
                        + (note.Status == "cancelled" && !string.IsNullOrWhiteSpace(note.CancelReason) ? " — " + note.CancelReason : ""));

                    if (note.Status == "cancelled")
                        col.Item().PaddingTop(6).Text("ملغى — لا يُعمل به").FontSize(13).Bold().FontColor(Colors.Red.Medium);
                    col.Item().PaddingTop(4).Text("رقم التحقق: " + VerificationService.Code("note", note.Number)).FontSize(9).Bold();
                    col.Item().PaddingTop(6).Text("صادر إلكترونيًا من نظام " + company + " — لا يُحذف أي مستند: الإلغاء يُسجَّل بالسبب ويُعكس قيده.")
                        .FontSize(7).FontColor(Muted);
                });
            });
        }).GeneratePdf();
    }

    /// <summary>تقرير A4: عنوان، ملخّص، جدول، تذييل.</summary>
    public static byte[] Report(string title, string subtitle, IReadOnlyList<(string Label, string Value)> summary,
        IReadOnlyList<string> headers, IReadOnlyList<string[]> rows, string? footer = null)
    {
        return Document.Create(document =>
        {
            document.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(12, Unit.Millimetre);
                page.DefaultTextStyle(x => x.FontFamily(Font).FontSize(9).FontColor(Navy));

                page.Header().Column(head =>
                {
                    head.Item().Row(r =>
                    {
                        r.RelativeItem().Column(c =>
                        {
                            c.Item().Text("كود باص").FontSize(16).Bold();
                            c.Item().Text("إدارة شركة النقل الجماعي").FontSize(8).FontColor(Muted);
                        });
                        r.ConstantItem(170).AlignLeft().Column(c =>
                        {
                            c.Item().Text(title).FontSize(12).Bold();
                            c.Item().Text(subtitle).FontSize(8).FontColor(Muted);
                        });
                    });
                    head.Item().PaddingTop(4).LineHorizontal(1.5f).LineColor(Navy);
                });

                page.Content().PaddingTop(8).Column(col =>
                {
                    if (summary.Count > 0)
                    {
                        col.Item().PaddingBottom(6).Row(r =>
                        {
                            foreach (var item in summary)
                            {
                                r.RelativeItem().Border(1).BorderColor(Line).Padding(5).Column(c =>
                                {
                                    c.Item().Text(item.Label).FontSize(7.5f).FontColor(Muted);
                                    c.Item().Text(item.Value).FontSize(11).Bold();
                                });
                            }
                        });
                    }

                    if (rows.Count == 0)
                    {
                        col.Item().PaddingTop(12).AlignCenter().Text("لا توجد بيانات في هذه الفترة.").FontColor(Muted);
                    }
                    else
                    {
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(columns =>
                            {
                                foreach (var _ in headers) columns.RelativeColumn();
                            });

                            table.Header(header =>
                            {
                                foreach (var h in headers)
                                {
                                    header.Cell().Background("#f4f6fa").BorderBottom(1).BorderColor(Line)
                                        .Padding(4).Text(h).FontSize(8).Bold();
                                }
                            });

                            foreach (var row in rows)
                            {
                                foreach (var cell in row)
                                {
                                    table.Cell().BorderBottom(0.5f).BorderColor(Line).Padding(4).Text(cell).FontSize(8.5f);
                                }
                            }
                        });
                    }

                    col.Item().PaddingTop(10).LineHorizontal(0.7f);
                    col.Item().PaddingTop(4).Text(footer ?? ("طُبع في " + Fmt.DateTime12(DateTime.UtcNow))).FontSize(7.5f).FontColor(Muted);
                });

                page.Footer().AlignCenter().Text(text =>
                {
                    text.DefaultTextStyle(x => x.FontSize(7.5f).FontColor(Muted));
                    text.Span("صفحة ");
                    text.CurrentPageNumber();
                    text.Span(" من ");
                    text.TotalPages();
                });
            });
        }).GeneratePdf();
    }

    /// <summary>
    /// صف «بيان / قيمة»: البيان ملتصق بطرف السطر الأيمن والقيمة بطرف السطر الأيسر،
    /// وللبيان عمود ثابت العرض وبينهما حشوة، فلا يمكن أن تلتصق القيمة بالبيان مهما طال النص.
    /// كل قوالب PDF تمر من هنا، واختبار PdfLayoutTests يمنع أي قالب يتجاوز هذا الصف.
    /// </summary>
    private static void Row(ColumnDescriptor col, string label, string value)
    {
        col.Item().PaddingVertical(0.6f).Row(r =>
        {
            r.RelativeItem().AlignLeft().Text(value).FontSize(9).Bold();
            r.ConstantItem(24, Unit.Millimetre).PaddingLeft(3, Unit.Millimetre).AlignRight().Text(label).FontSize(8).FontColor(Muted);
        });
    }
}
