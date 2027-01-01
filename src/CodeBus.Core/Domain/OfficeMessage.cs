namespace CodeBus.Core.Domain;

/// <summary>
/// محادثة المكاتب الداخلية (أمر المالك ٢٦ ديسمبر — الفكرة الأولى من ست): رسائل داخل البرنامج بين مكاتب الشركة،
/// تُربط اختياريًا برحلة أو بحافلة، وتُوجَّه لمكتب بعينه أو لمجموعة (الصعيد/القاهرة/الكل).
/// **لا حذف**: الإلغاء بحالة. والمالك يرى كل الرسائل، والمكتب يرى ما يخصه فقط.
/// </summary>
public class OfficeMessage
{
    public int Id { get; set; }
    public int FromOfficeId { get; set; }
    public string? FromOfficeName { get; set; }
    public int FromUserId { get; set; }
    public string FromUserName { get; set; } = string.Empty;

    /// <summary>مكتب بعينه. NULL مع وجود مجموعة = رسالة جماعية.</summary>
    public int? ToOfficeId { get; set; }
    public string? ToOfficeName { get; set; }

    /// <summary>said / cairo / all — NULL يعني رسالة لمكتب واحد.</summary>
    public string? ToGroup { get; set; }

    public int? TripId { get; set; }
    public int? BusId { get; set; }

    /// <summary>message = رسالة بين مكتبين · announcement = إعلان من الإدارة لكل المكاتب أو لمكتب.</summary>
    public string Kind { get; set; } = "message";

    public string Body { get; set; } = string.Empty;
    public DateTime SentAtUtc { get; set; }

    /// <summary>sent أو canceled — لا حذف.</summary>
    public string Status { get; set; } = "sent";
    public DateTime? CanceledAtUtc { get; set; }
    public string? CanceledByName { get; set; }
    public string? CancelReason { get; set; }

    public string StatusCode => string.IsNullOrWhiteSpace(Status) ? "sent" : Status!;

    public static string GroupName(string? g) => (g ?? "").ToLowerInvariant() switch
    {
        "said" => "مجموعة الصعيد",
        "cairo" => "مجموعة القاهرة",
        "all" => "كل المكاتب",
        _ => "—"
    };
}

/// <summary>«تم الاطلاع»: لكل مكتب سطر قراءة بتاريخه، والإدارة ترى من قرأ ومن لم يقرأ.</summary>
public class OfficeMessageRead
{
    public int Id { get; set; }
    public int MessageId { get; set; }
    public int OfficeId { get; set; }
    public int UserId { get; set; }
    public string? UserName { get; set; }
    public DateTime ReadAtUtc { get; set; }
}
