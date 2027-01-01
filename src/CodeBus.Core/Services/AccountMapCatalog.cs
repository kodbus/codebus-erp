using CodeBus.Core.Domain;

namespace CodeBus.Core.Services;

/// <summary>
/// خريطة الحسابات (البند ٦): نوع كل حركة ← طرفا القيد. مصدرها كود الترحيل نفسه،
/// فما يُعرض على الشاشة هو ما يُرحَّل فعلًا — واختبار مقفول يقارن الاثنين.
/// </summary>
public static class AccountMapCatalog
{
    public sealed record Line(string Kind, string Debit, string Credit, string Note, TreasuryTransaction Sample);

    private static TreasuryTransaction Tx(string category, LedgerDirection dir, string method = "cash")
        => new()
        {
            Category = category, Direction = dir, Method = method, Amount = 100m,
            Description = category, OccurredAtUtc = new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc)
        };

    /// <summary>كل صفوف الخريطة المعتمدة، بأمثلة حقيقية تُمرَّر على كود الترحيل في الاختبار.</summary>
    public static IReadOnlyList<Line> All { get; } = new List<Line>
    {
        new("بيع تذكرة (نقدي)", "خزينة المكتب", "4010 إيراد تذاكر", "المال يدخل خزنة المكتب، والإيراد على 4010.",
            Tx("بيع تذكرة", LedgerDirection.In)),
        new("بيع تذكرة (محفظة)", "1030 محفظة إلكترونية", "4010 إيراد تذاكر", "المحفظة لها حسابها المستقل.",
            Tx("بيع تذكرة", LedgerDirection.In, "wallet")),
        new("شحن", "خزينة المكتب", "4020 إيراد شحن", "الشحن له حساب إيراد مستقل عن التذاكر.",
            Tx("شحن", LedgerDirection.In)),
        new("تحصيل / سداد متبقٍ", "خزينة المكتب", "1100 ذمم مدينة", "يقفل ذمة العميل ولا يُسجَّل إيرادًا جديدًا.",
            Tx("تحصيل", LedgerDirection.In)),
        new("تعديل تذكرة (زيادة)", "خزينة المكتب", "1100 ذمم مدينة", "الزيادة تسوية ذمة.",
            Tx("تعديل تذكرة", LedgerDirection.In)),
        new("تعديل تذكرة (تخفيض)", "1100 ذمم مدينة", "خزينة المكتب", "النقدية تخرج والذمة تعود.",
            Tx("تعديل تذكرة", LedgerDirection.Out)),
        new("رصيد افتتاحي لخزنة", "خزينة المكتب", "3010 رأس المال", "ليس إيرادًا.",
            Tx("رصيد افتتاحي", LedgerDirection.In)),
        new("مصروف وقود", "5010 وقود", "خزينة المكتب", "", Tx("وقود", LedgerDirection.Out)),
        new("مصروف صيانة", "5020 صيانة مركبات", "خزينة المكتب", "", Tx("صيانة", LedgerDirection.Out)),
        new("مصروف إيجار", "5040 إيجار", "خزينة المكتب", "", Tx("إيجار", LedgerDirection.Out)),
        new("مصروف أجور", "5050 مصروفات مرتبات", "خزينة المكتب", "", Tx("أجور", LedgerDirection.Out)),
        new("مصروف إداري", "5060 مصروفات إدارية", "خزينة المكتب", "", Tx("إداري", LedgerDirection.Out)),
        new("مردودات وأي مصروف غير مصنّف", "5070 مردودات", "خزينة المكتب", "الافتراضي لما لا يدخل تحت تصنيف معروف.",
            Tx("مصروف آخر", LedgerDirection.Out))
    };

    /// <summary>حسابات المستندات غير الخزينة: تُرحَّل من خدماتها مباشرة.</summary>
    public static IReadOnlyList<(string Kind, string Debit, string Credit, string Note)> Documents { get; } = new List<(string, string, string, string)>
    {
        ("تذكرة تُباع بمتبقٍ (ذمة الراكب)", "1100 ذمم مدينة", "4010 إيراد تذاكر", "سطران إضافيان داخل قيد حركة البيع نفسها بمقدار المتبقي، والمتبقي يُسجَّل مرة واحدة فقط."),
        ("قطعة غيار مصروفة على تذكرة صيانة", "5030 قطع غيار", "1130 مخزون قطع الغيار", "عند الصرف فقط؛ والإرجاع يقيد عكسيًا."),
        ("فاتورة/مصروف صيانة", "5020 صيانة مركبات", "خزينة المكتب أو المورد", "يُحمَّل على تذكرة الصيانة."),
        ("تأمينات مستحقة من الرواتب", "5050 مصروفات مرتبات", "2020 تأمينات اجتماعية مستحقة", "")
    };
}
