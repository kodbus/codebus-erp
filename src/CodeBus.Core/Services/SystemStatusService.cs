using CodeBus.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// حال النظام (طلب المالك ٢٧ ديسمبر): آخر نسخة احتياطية ووقتها، آخر فحص ذاتي ونتيجته،
/// عدد أخطاء اليوم، وحالة الاتصال بقاعدة البيانات. قراءة فقط — لا تكتب شيئًا.
/// </summary>
public sealed class SystemStatusService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly SettingsService _settings;

    public SystemStatusService(CodeBusDbContext db, IAppClock clock, SettingsService settings)
    {
        _db = db; _clock = clock; _settings = settings;
    }

    public sealed record Status(
        string? BackupName, DateTime? BackupAtUtc, bool BackupFromDrive,
        DateTime? SelfCheckAtUtc, string? SelfCheckResult, int SelfCheckFailures,
        int ErrorsToday, bool DatabaseOk, DateTime CheckedAtUtc);

    public async Task<Status> GetAsync(CancellationToken ct = default)
    {
        // ١) آخر نسخة احتياطية: أحدث ملف على القرص المحلي لمجلد النسخ.
        string? backupName = null; DateTime? backupAt = null; var fromDrive = false;
        try
        {
            var dir = System.IO.Path.Combine(AppContext.BaseDirectory, "App_Data", "Backups");
            if (System.IO.Directory.Exists(dir))
            {
                var newest = new System.IO.DirectoryInfo(dir).GetFiles("*.sql")
                    .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
                if (newest is not null) { backupName = newest.Name; backupAt = newest.LastWriteTimeUtc; }
            }
        }
        catch { /* بلا مجلد نسخ — يظهر «غير معروف» */ }

        // ٢) آخر فحص ذاتي: يكتبه زر الفحص الذاتي (بند منفصل) في الإعدادات.
        DateTime? checkAt = null; string? checkResult = null; var failures = 0;
        try
        {
            var raw = await _settings.GetAsync("selfcheck.last", "", ct);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var parts = raw.Split('|');
                if (parts.Length >= 3 && DateTime.TryParse(parts[0], null, System.Globalization.DateTimeStyles.RoundtripKind, out var at)) checkAt = at;
                if (parts.Length >= 2) checkResult = parts[1];
                if (parts.Length >= 3 && int.TryParse(parts[2], out var f)) failures = f;
            }
        }
        catch { /* لا إعداد بعد */ }

        // ٣) أخطاء اليوم (بتوقيت القاهرة).
        var todayCairo = Fmt.ToCairo(_clock.UtcNow).Date;
        var from = Fmt.FromCairo(todayCairo);
        var to = Fmt.FromCairo(todayCairo.AddDays(1));
        var errors = 0;
        var dbOk = true;
        try { errors = await _db.ErrorLogs.AsNoTracking().CountAsync(e => e.AtUtc >= from && e.AtUtc < to, ct); }
        catch { dbOk = false; }

        return new Status(backupName, backupAt, fromDrive, checkAt, checkResult, failures, errors, dbOk, _clock.UtcNow);
    }

    /// <summary>يسجّل سطر خطأ واحد — يُنادى من الوسيط، ولا يفشل أبدًا على الطلب نفسه.</summary>
    public async Task RecordAsync(string? userName, string path, string method, int status, string? message, CancellationToken ct = default)
    {
        try
        {
            _db.ErrorLogs.Add(new CodeBus.Core.Domain.ErrorLog
            {
                AtUtc = _clock.UtcNow, UserName = userName, Path = path, Method = method,
                StatusCode = status, Message = message is null ? null : message.Length > 900 ? message[..900] : message
            });
            await _db.SaveChangesAsync(ct);
        }
        catch { /* التسجيل لا يُسقط الطلب */ }
    }
}
