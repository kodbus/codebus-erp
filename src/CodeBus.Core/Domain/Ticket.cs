namespace CodeBus.Core.Domain;

/// <summary>تذكرة على كرسي محدد في رحلة.</summary>
public class Ticket
{
    public int Id { get; set; }
    public string TicketNumber { get; set; } = string.Empty;
    public int TripId { get; set; }
    public Trip? Trip { get; set; }
    public int SeatNumber { get; set; }
    public string PassengerName { get; set; } = string.Empty;
    public string? PassengerPhone { get; set; }
    public decimal Price { get; set; }

    /// <summary>ما دُفع فعليًا من سعر التذكرة. المتبقي = السعر − المدفوع.</summary>
    public decimal PaidAmount { get; set; }

    /// <summary>المتبقي على الراكب (غير محفوظ، يُحسب) — السعر − الخصم + مبلغ الشنط − المدفوع.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public decimal DueAmount => decimal.Round(Price - Discount + BagAmount - PaidAmount, 2);
    public TicketStatus Status { get; set; } = TicketStatus.Issued;
    public DateTime IssuedAtUtc { get; set; }
    public int IssuedByUserId { get; set; }
    public DateTime? CancelledAtUtc { get; set; }
    public int? CancelledByUserId { get; set; }
    public string? CancelReason { get; set; }
    public int OfficeId { get; set; }

    /// <summary>المبلغ المحصّل للشنط (طلب المالك 23 ديسمبر) — يُضاف إلى إجمالي التذكرة.</summary>
    public decimal BagAmount { get; set; }

    /// <summary>آخر ٤ أرقام من رقم المحوِّل (تحصيل محفظة إلكترونية).</summary>
    public string? WalletLast4 { get; set; }

    /// <summary>الراكب بنت — مقعدها يظهر بمبي في خريطة المقاعد وكشف المقاعد.</summary>
    public bool IsFemale { get; set; }

    /// <summary>تذكرة مجانية (طلب المالك): سعرها صفر ولا تُنشئ حركة خزينة ولا قيدًا ماليًا ولا تدخل الإيراد.</summary>
    public bool IsFree { get; set; }

    /// <summary>مجموعة الحجز: تذاكر تُباع معًا في عملية واحدة تشترك في المجموعة.</summary>
    public string? Group { get; set; }


    /// <summary>موعد الرحلة السابق وقت آخر تغيير لميعادها — null يعني لم يتغيّر الميعاد بعد.</summary>
    public DateTime? PreviousDepartureAtUtc { get; set; }

    /// <summary>وقت آخر تغيير لميعاد الرحلة، ومَن غيّره.</summary>
    public DateTime? ScheduleChangedAtUtc { get; set; }
    public string? ScheduleChangedBy { get; set; }

    /// <summary>محطة الصعود المختارة لهذه التذكرة.</summary>
    public int? BoardStationId { get; set; }

    /// <summary>محطة النزول المختارة لهذه التذكرة.</summary>
    public int? AlightStationId { get; set; }

    /// <summary>عدد الشنط المسجّلة على التذكرة.</summary>
    public int BagCount { get; set; }

    /// <summary>طريقة الدفع: cash أو wallet أو insta أو sub (اشتراك) — القديمة: s_pm.</summary>
    public string? PayMethod { get; set; }

    /// <summary>الخصم على التذكرة بالجنيه (القديمة: s_disc).</summary>
    public decimal Discount { get; set; }

    /// <summary>موافقة المدير على الخصم التي أُصدرت هذه التذكرة بموجبها (فارغة = خصم داخل السقف).</summary>
    public int? DiscountApprovalId { get; set; }
    public string? DiscountApprovedBy { get; set; }

    /// <summary>
    /// سبب الخصم (أمر المالك ٢٨ ديسمبر): إلزامي عند أي خصم، من قائمة جاهزة (زبون دائم · عرض · تعويض تأخير · خطأ سابق · أخرى)
    /// والنص الحر عند «أخرى» فقط. يُسجَّل على التذكرة وفي سجل الحركة باسم الموظف.
    /// </summary>
    public string? DiscountReason { get; set; }

    /// <summary>البند ٦٦: كود الكوبون المستخدم على هذه التذكرة (فارغ = بلا كوبون) وقيمته بالجنيه.</summary>
    public string? CouponCode { get; set; }
    public decimal CouponDiscount { get; set; }

    /// <summary>وقت التحرك من المحطة لهذه التذكرة بصيغة HH:mm — القديمة: btime. فارغ يعني وقت الرحلة.</summary>
    public string? BoardingTime { get; set; }

    /// <summary>البند ٦٣: وقت تأكيد صعود الراكب بالمسح من الموبايل (فارغ = لم يصعد).</summary>
    public DateTime? BoardedAtUtc { get; set; }

    /// <summary>
    /// وقت آخر طباعة ناجحة (قرار المالك ٣١ ديسمبر): التذكرة تُحفظ أولًا ثم تُطبع، ثم تُوسم هنا.
    /// فارغ = لم تُطبع بعد، وتظهر بشارة «لم تُطبع» وزر «أعد الطباعة».
    /// </summary>
    public DateTime? PrintedAtUtc { get; set; }

    /// <summary>عدد مرات الطباعة (يُزاد مع كل طباعة، لإعادة الطباعة وللتدقيق).</summary>
    public int PrintCount { get; set; }

    /// <summary>مَن أكّد الصعود، وملاحظة الإلغاء إن رُجع الصعود (قيد عكسي، لا حذف).</summary>
    public string? BoardedBy { get; set; }
    public DateTime? BoardUndoneAtUtc { get; set; }
    public string? BoardUndoneReason { get; set; }

    /// <summary>الوكيل الذي تُنسب إليه التذكرة (عمولة ثابتة لكل تذكرة) — يُضبط من شاشة الوكلاء.</summary>
    public int? AgentId { get; set; }

    /// <summary>ملاحظة على التذكرة (القديمة: s_nt).</summary>
    public string? Note { get; set; }

    /// <summary>الجزء المدفوع نقدًا. المدفوع كله = PaidCash + PaidWallet + PaidInsta + PaidSub.</summary>
    public decimal PaidCash { get; set; }

    /// <summary>الجزء المدفوع محفظة إلكترونية.</summary>
    public decimal PaidWallet { get; set; }

    /// <summary>الجزء المدفوع إنستاباي.</summary>
    public decimal PaidInsta { get; set; }

    /// <summary>الجزء المدفوع من اشتراك (صفر حتى تُفعَّل أسعار الاشتراك).</summary>
    public decimal PaidSub { get; set; }
}
