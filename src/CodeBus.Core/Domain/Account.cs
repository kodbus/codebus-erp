namespace CodeBus.Core.Domain;

/// <summary>حساب في دليل الحسابات: كود واسم ونوع وطبيعة (مدين/دائن).</summary>
public class Account
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>asset / liab / equity / rev / exp — كما في القديمة (ACCT_TN).</summary>
    public string Type { get; set; } = "asset";

    /// <summary>dr = مدين، cr = دائن.</summary>
    public string Nature { get; set; } = "dr";

    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}
