using CodeBus.Core.Domain;
using CodeBus.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// «البيانات المرجعية والعدّادات» (قرار المالك ٢٥ ديسمبر): مكانها الطبيعي داخل الإعدادات.
/// — تحديث البيانات المرجعية: يضمن الدليل القياسي وقوائم الدفع والتصنيفات القائمة بلا حذف شيء.
/// — تصفير عدّاد «الجديد» في سجل التدقيق: يُحفظ خط أساس لكل مستخدم، فما قبله لا يُعدّ جديدًا.
/// </summary>
public sealed class ReferenceDataService
{
    public const string AuditSeenKeyPrefix = "audit.seen.";

    private readonly CodeBusDbContext _db;
    private readonly SettingsService _settings;
    private readonly IAppClock _clock;

    public ReferenceDataService(CodeBusDbContext db, SettingsService settings, IAppClock clock)
    {
        _db = db; _settings = settings; _clock = clock;
    }

    public sealed record RefreshResult(int Accounts, int Added, int PaymentMethods, int Categories);

    /// <summary>
    /// يضمن البيانات المرجعية القياسية: يضيف **الحساب الناقص فقط** بكوده، ولا يحذف ولا يعدّل أي حساب قائم.
    /// (الدليل الجاهز لا يُضاف جملةً إن كان الدليل غير فارغ، فنضيف الناقص واحدًا واحدًا.)
    /// </summary>
    public async Task<RefreshResult> RefreshAsync(Actor actor, CancellationToken ct = default)
    {
        var existing = await _db.Accounts.AsNoTracking().Select(a => a.Code).ToListAsync(ct);
        var have = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = 0;
        var now = _clock.UtcNow;
        foreach (var row in AccountService.Seed)
        {
            if (have.Contains(row.Code)) continue;
            _db.Accounts.Add(new Account { Code = row.Code, Name = row.Name, Type = row.Type, Nature = row.Nature, IsActive = true, CreatedAtUtc = now });
            have.Add(row.Code);
            added++;
        }
        if (added > 0) await _db.SaveChangesAsync(ct);
        var accounts = await _db.Accounts.CountAsync(ct);
        var methods = await _db.PaymentMethods.CountAsync(ct);
        var categories = await _db.CustomerCategories.CountAsync(ct);
        return new RefreshResult(accounts, added, methods, categories);
    }

    /// <summary>خط أساس عدّاد «الجديد» لهذا المستخدم: كل ما قبله يُعدّ مقروءًا.</summary>
    public async Task ResetAuditCounterAsync(int userId, CancellationToken ct = default)
        => await _settings.SetAsync(AuditSeenKeyPrefix + userId, _clock.UtcNow.ToString("o"), ct);

    public async Task<DateTime> AuditBaselineAsync(int userId, CancellationToken ct = default)
    {
        var raw = await _settings.GetAsync(AuditSeenKeyPrefix + userId, "", ct);
        return DateTime.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out var d)
            ? (d.Kind == DateTimeKind.Utc ? d : DateTime.SpecifyKind(d, DateTimeKind.Utc))
            : DateTime.MinValue;
    }
}
