namespace CodeBus.Core.Domain;

/// <summary>
/// حالة ربط بتروآب: آخر جلب ناجح، آخر خطأ، وهل توقفت المهمة (تحقق/تحذير/401) وبأي سبب.
/// صف واحد فقط (Id = 1) يُحدَّث ولا يُكرَّر.
/// </summary>
public class PetroAppState
{
    public int Id { get; set; }
    public DateTime? LastSuccessUtc { get; set; }
    public int LastRead { get; set; }
    public int LastNew { get; set; }
    public int LastDuplicate { get; set; }
    public DateTime? LastErrorUtc { get; set; }
    public string? LastError { get; set; }
    /// <summary>توقفت المهمة (401/تحقق/تحذير) — لا تعود تلقائيًا حتى يضغط المالك «جلب الآن».</summary>
    public bool Halted { get; set; }
    public string? HaltedReason { get; set; }
    public DateTime? HaltedAtUtc { get; set; }
    /// <summary>هل جلسة البوابة محفوظة وصالحة آخر مرة.</summary>
    public bool SessionOk { get; set; }
}
