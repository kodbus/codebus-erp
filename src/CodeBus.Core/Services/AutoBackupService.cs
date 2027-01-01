using CodeBus.Core.Domain;

namespace CodeBus.Core.Services;

/// <summary>
/// النسخة الاحتياطية التلقائية اليومية: تُؤخذ داخل التطبيق نفسه (خدمة خلفية) الساعة ٢:٠٠ ص بتوقيت القاهرة،
/// ثم تُرفع إلى Google Drive إن كان مربوطًا، ثم يُطبَّق الاحتفاظ (آخر ١٤ نسخة تلقائية فقط).
/// النسخ اليدوية — التي يأخذها المالك أو تُؤخذ قبل الاستعادة — لا تُحذف أبدًا.
/// كل تشغيل يُسجَّل في سجل التدقيق، وأي فشل يُحفظ ليظهر تنبيهًا على الشاشة (لا فشل بصمت).
/// </summary>
public sealed class AutoBackupService
{
    /// <summary>عدد النسخ التلقائية المحفوظة؛ ما زاد عليها يُحذف من الأقدم.</summary>
    public const int KeepAutomatic = 14;
    /// <summary>النسخ اليدوية: يبقى آخر ١٠ على الأقل، ولا تُحذف نسخة عمرها أقل من ٧ أيام.</summary>
    public const int KeepManual = 10;
    public const int KeepManualDays = 7;

    /// <summary>ساعة التشغيل بتوقيت القاهرة.</summary>
    public const int RunHourCairo = 2;

    public const string LastUtcKey = "backup.auto.lastUtc";
    public const string LastNameKey = "backup.auto.lastName";
    public const string LastBytesKey = "backup.auto.lastBytes";
    public const string LastDriveKey = "backup.auto.lastDrive";
    public const string LastErrorKey = "backup.auto.lastError";
    public const string LastErrorAtKey = "backup.auto.lastErrorAt";
    /// <summary>سطر تقليم Drive: وقت | العدد | الأسماء (أمر main ١ يناير).</summary>
    public const string PrunedKey = "backup.drive.pruned";

    private readonly BackupService _backup;
    private readonly DriveBackupService _drive;
    private readonly SettingsService _settings;
    private readonly Data.CodeBusDbContext? _db;
    private readonly UserNotificationService? _notifications;

    public AutoBackupService(BackupService backup, DriveBackupService drive, SettingsService settings,
        Data.CodeBusDbContext? db = null, UserNotificationService? notifications = null)
    {
        _backup = backup;
        _drive = drive;
        _settings = settings;
        _db = db;
        _notifications = notifications;
    }

    /// <summary>تنبيه المالك في مركز الإشعارات عند فشل النسخة أو رفعها (أمر المالك ٢٦ ديسمبر).</summary>
    private async Task AlertAsync(string text, CancellationToken ct)
    {
        if (_db is null || _notifications is null) return;
        try
        {
            var owners = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions
                .ToListAsync(_db.Users.Where(u => u.Role == Role.Owner && u.IsActive).Select(u => u.Id), ct);
            foreach (var id in owners)
                await _notifications.AddAsync(id, "backup", "فشل النسخة الاحتياطية", text, "Backup", null, ct);
        }
        catch { /* التنبيه لا يُسقط دورة النسخ */ }
    }

    /// <summary>حالة النسخة التلقائية كما تُعرض على الشاشة.</summary>
    public sealed record AutoState(
        DateTime? LastUtc,
        string? LastName,
        long LastBytes,
        string? LastDrive,
        string? LastError,
        DateTime? LastErrorUtc)
    {
        public bool Enabled => true;
        public string LastText => LastUtc is null ? "لم تُؤخذ بعد" : Fmt.DateTime12(LastUtc.Value);
    }

    public async Task<AutoState> StateAsync(CancellationToken ct = default)
    {
        var lastRaw = await _settings.GetAsync(LastUtcKey, string.Empty, ct);
        DateTime? last = DateTime.TryParse(lastRaw, null, System.Globalization.DateTimeStyles.RoundtripKind, out var parsed) ? parsed.ToUniversalTime() : null;
        var bytesRaw = await _settings.GetAsync(LastBytesKey, "0", ct);
        long.TryParse(bytesRaw, out var bytes);
        var errAtRaw = await _settings.GetAsync(LastErrorAtKey, string.Empty, ct);
        DateTime? errAt = DateTime.TryParse(errAtRaw, null, System.Globalization.DateTimeStyles.RoundtripKind, out var ep) ? ep.ToUniversalTime() : null;
        return new AutoState(
            last,
            await _settings.GetAsync(LastNameKey, string.Empty, ct) is var n && n.Length > 0 ? n : null,
            bytes,
            await _settings.GetAsync(LastDriveKey, string.Empty, ct) is var d && d.Length > 0 ? d : null,
            await _settings.GetAsync(LastErrorKey, string.Empty, ct) is var e && e.Length > 0 ? e : null,
            errAt);
    }

    /// <summary>موعد التشغيل القادم: ٢:٠٠ ص القاهرة، اليوم إن لم يأتِ بعد وإلا غدًا.</summary>
    public static DateTime NextRunUtc(DateTime utcNow)
    {
        var local = Fmt.ToCairo(utcNow);
        var today = local.Date.AddHours(RunHourCairo);
        var target = local < today ? today : today.AddDays(1);
        return Fmt.FromCairo(target);
    }

    /// <summary>
    /// هل يجب التشغيل الآن؟ نعم إذا مرّت ٢:٠٠ ص القاهرة ولم تُؤخذ نسخة تلقائية اليوم.
    /// هذا يعالج نوم الموقع: لو كان الموقع نائمًا وقت ٢:٠٠ ص تُؤخذ النسخة عند أول تشغيل بعده.
    /// </summary>
    public static bool ShouldRun(DateTime utcNow, DateTime? lastUtc)
    {
        var local = Fmt.ToCairo(utcNow);
        if (local.TimeOfDay < TimeSpan.FromHours(RunHourCairo)) return false;
        if (lastUtc is null) return true;
        return Fmt.ToCairo(lastUtc.Value).Date < local.Date;
    }

    /// <summary>
    /// تشغيل دورة نسخة تلقائية: نسخة → رفع إلى Drive (إن كان مربوطًا) → احتفاظ.
    /// reason تُستخدم للتجربة اليدوية («تجربة») فلا تختلط بسجل النسخ اليومي.
    /// </summary>
    public async Task<OperationResult<string>> RunAsync(string? reason = null, CancellationToken ct = default)
    {
        var created = await _backup.CreateAutomaticAsync(reason, ct);
        if (!created.Succeeded || created.Value is null)
        {
            await _settings.SetAsync(LastErrorKey, "فشل أخذ النسخة: " + (created.Error ?? "سبب غير معروف"), ct);
            await _settings.SetAsync(LastErrorAtKey, DateTime.UtcNow.ToString("O"), ct);
            await AlertAsync("فشل أخذ النسخة التلقائية: " + (created.Error ?? "سبب غير معروف"), ct);
            return OperationResult<string>.Fail(created.Error ?? "فشل أخذ النسخة", "create_failed");
        }

        var file = created.Value;
        await _settings.SetAsync(LastUtcKey, DateTime.UtcNow.ToString("O"), ct);
        await _settings.SetAsync(LastNameKey, file.Name, ct);
        await _settings.SetAsync(LastBytesKey, file.Bytes.ToString(), ct);

        string driveText;
        var status = await _drive.StatusAsync(ct);
        if (!status.Connected)
        {
            driveText = "لم تُرفع إلى Drive: الحساب غير مربوط";
        }
        else
        {
            // نسخة Drive تُجهَّز بلا كلمات مرور، ونسخة الخادم تبقى كاملة للاستعادة.
            var driveCopy = await _backup.CreateDriveCopyAsync(file.Name, ct);
            if (!driveCopy.Succeeded || driveCopy.Value is null)
            {
                driveText = "لم تُرفع إلى Drive: تعذّر تجهيز النسخة المنزوعة";
            }
            else
            {
                var up = await _drive.UploadAsync(driveCopy.Value.Name, ct);
                driveText = up.Succeeded
                    ? $"رُفعت إلى Drive ({up.Value.Bytes / 1024} ك.ب · بلا كلمات مرور)"
                    : "فشل الرفع إلى Drive: " + up.Error;
                try { System.IO.File.Delete(System.IO.Path.Combine(_backup.BackupDirectory, driveCopy.Value.Name)); } catch { }
            }
        }
        await _settings.SetAsync(LastDriveKey, driveText, ct);

        // تقليم مجلد Drive (أمر main ١ يناير): آخر ٣٠ نسخة تبقى، والأقدم يُحذف ويُسجَّل.
        // نسخة الخادم لا تُمسّ، والحذف في Drive يذهب إلى سلة المهملات.
        if (driveText.StartsWith("رُفعت", StringComparison.Ordinal))
        {
            try
            {
                var prune = await _drive.PruneAsync(DriveBackupService.KeepOnDrive, ct);
                if (prune.Succeeded && prune.Value is { Deleted: > 0 } drivePruned)
                {
                    driveText += $" · حُذفت {drivePruned.Deleted} نسخة قديمة من Drive (الاحتفاظ بآخر {DriveBackupService.KeepOnDrive})"
                                 + (drivePruned.Error is null ? "" : $" · تعذّر حذف بعضها: {drivePruned.Error}");
                    await _settings.SetAsync(PrunedKey,
                        $"{DateTime.UtcNow:O}|{drivePruned.Deleted}|{string.Join(", ", drivePruned.Names.Take(30))}", ct);
                    if (_db is not null)
                    {
                        _db.AuditLogs.Add(new AuditLog
                        {
                            OccurredAtUtc = DateTime.UtcNow,
                            UserName = "النظام — النسخة التلقائية",
                            RoleName = "النظام",
                            Action = "تقليم نسخ Drive",
                            EntityType = "Backup",
                            EntityId = file.Name,
                            Details = $"حُذفت {drivePruned.Deleted} نسخة قديمة من Drive مع الاحتفاظ بآخر {DriveBackupService.KeepOnDrive}: {string.Join(", ", drivePruned.Names)}",
                            Machine = "auto"
                        });
                        await _db.SaveChangesAsync(ct);
                    }
                    await _settings.SetAsync(LastDriveKey, driveText, ct);
                }
            }
            catch { /* التقليم لا يُسقط دورة النسخ */ }
        }

        if (driveText.StartsWith("فشل", StringComparison.Ordinal))
        {
            await _settings.SetAsync(LastErrorKey, driveText, ct);
            await _settings.SetAsync(LastErrorAtKey, DateTime.UtcNow.ToString("O"), ct);
            await AlertAsync(driveText, ct);
        }
        else
        {
            await _settings.SetAsync(LastErrorKey, string.Empty, ct);
            await _settings.SetAsync(LastErrorAtKey, string.Empty, ct);
        }

        var pruned = await _backup.PruneAutomaticAsync(KeepAutomatic, ct);
        // تقليم النسخ اليدوية أيضًا (قرار المالك ٢٦ ديسمبر): آخر ١٠ أو آخر ٧ أيام أيهما أكثر.
        var prunedManual = await _backup.PruneManualAsync(KeepManual, KeepManualDays, ct);
        var note = pruned.Count == 0 ? string.Empty : $" · حُذفت {pruned.Count} نسخة تلقائية قديمة (الاحتفاظ بآخر {KeepAutomatic})";
        var summary = $"نسخة تلقائية: {file.Name} ({file.Bytes / 1024} ك.ب) · {driveText}{note}";
        return OperationResult<string>.Ok(summary);
    }
}
