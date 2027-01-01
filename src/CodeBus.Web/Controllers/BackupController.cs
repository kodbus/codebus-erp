using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>النسخ الاحتياطي والاستعادة — للمالك فقط.</summary>
[Authorize]
public class BackupController : Controller
{
    private readonly BackupService _backup;
    private readonly DriveBackupService _drive;
    private readonly AutoBackupService _auto;

    public BackupController(BackupService backup, DriveBackupService drive, AutoBackupService auto)
    {
        _backup = backup;
        _drive = drive;
        _auto = auto;
    }

    private string RedirectUri => $"{Request.Scheme}://{Request.Host}/Backup/DriveCallback";

    [RequireCapability(Capability.ViewAdmin)]
    public async Task<IActionResult> Index(CancellationToken ct)
        => View(new Models.BackupViewModel
         {
             Files = _backup.All(),
             Directory = _backup.BackupDirectory,
             Drive = await _drive.StatusAsync(ct),
             RedirectUri = RedirectUri,
             Auto = await _auto.StateAsync(ct),
             NextAutoUtc = AutoBackupService.NextRunUtc(DateTime.UtcNow),
             AutoKept = _backup.All().Count(f => BackupService.IsAutomatic(f.Name))
         });

    /// <summary>تشغيل دورة النسخة التلقائية الآن (نفس ما يفعله المجدول) — للتجربة أو عند الحاجة.</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RunAutoNow(string? reason, CancellationToken ct)
    {
        var result = await _auto.RunAsync(string.IsNullOrWhiteSpace(reason) ? "تشغيل يدوي للنسخة التلقائية" : reason!.Trim(), ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? result.Value : result.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>حفظ معرّف تطبيق Google (السر لا يُعرض بعد حفظه).</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DriveSettings(string clientId, string? clientSecret, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            TempData["Error"] = "معرّف العميل (Client ID) مطلوب.";
            return RedirectToAction(nameof(Index));
        }
        await _drive.SetCredentialsAsync(clientId, clientSecret, ct);
        TempData["Success"] = "حُفظت بيانات تطبيق Google. اضغط «ربط Google Drive» للموافقة مرة واحدة.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>بدء ربط حساب Google (موافقة المالك مرة واحدة).</summary>
    [RequireCapability(Capability.ViewAdmin)]
    public async Task<IActionResult> DriveConnect(CancellationToken ct)
    {
        var status = await _drive.StatusAsync(ct);
        if (!status.Configured)
        {
            TempData["Error"] = "أضف معرّف العميل وسره أولًا.";
            return RedirectToAction(nameof(Index));
        }
        return Redirect(await _drive.BuildAuthUrlAsync(RedirectUri, ct));
    }

    /// <summary>عودة Google بعد الموافقة: يُبادل الرمز ويُحفظ رمز التجديد.</summary>
    [RequireCapability(Capability.ViewAdmin)]
    public async Task<IActionResult> DriveCallback(string? code, string? error, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(error) || string.IsNullOrWhiteSpace(code))
        {
            TempData["Error"] = "لم تكتمل الموافقة على Google Drive. أعد المحاولة واضغط «السماح».";
            return RedirectToAction(nameof(Index));
        }
        var result = await _drive.ExchangeCodeAsync(code!, RedirectUri, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"تم ربط Google Drive بالحساب {result.Value}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>أخذ نسخة على الخادم ثم رفعها إلى Drive في خطوة واحدة.</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DriveUploadNow(CancellationToken ct)
    {
        var created = await _backup.CreateAsync(User.ToActor(Machine.Describe(HttpContext)), "نسخة مرفوعة إلى Google Drive", ct);
        if (!created.Succeeded || created.Value is null)
        {
            TempData["Error"] = created.Error;
            return RedirectToAction(nameof(Index));
        }
        // نسخة Drive بلا كلمات مرور (قاعدة معتمدة): تُجهَّز نسخة منزوعة ثم تُرفع ثم تُحذف.
        var driveCopy = await _backup.CreateDriveCopyAsync(created.Value.Name, ct);
        if (!driveCopy.Succeeded || driveCopy.Value is null)
        {
            TempData["Error"] = "أُخذت النسخة على الخادم، لكن تعذّر تجهيز نسخة Drive المنزوعة.";
            return RedirectToAction(nameof(Index));
        }
        var up = await _drive.UploadAsync(driveCopy.Value.Name, ct);
        try { System.IO.File.Delete(System.IO.Path.Combine(_backup.BackupDirectory, driveCopy.Value.Name)); } catch { }
        TempData[up.Succeeded ? "Success" : "Error"] = up.Succeeded
            ? $"رُفعت نسخة Drive {up.Value.Name} ({up.Value.Bytes / 1024} كيلوبايت) بلا كلمات مرور. ونسخة الخادم {created.Value.Name} كاملة."
            : $"أُخذت النسخة على الخادم، لكن الرفع لم يتم: {up.Error}";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>بند ٦: ملفات النسخ في Drive + زر تحقق يقرأ الملف ويتأكد أنه بلا كلمات مرور.</summary>
    [RequireCapability(Capability.ViewAdmin)]
    public async Task<IActionResult> DriveFiles(CancellationToken ct)
    {
        var files = await _drive.ListAsync(ct);
        ViewData["DriveError"] = files.Succeeded ? null : files.Error;
        return View(files.Value ?? (IReadOnlyList<CodeBus.Core.Services.DriveBackupService.DriveFile>)Array.Empty<CodeBus.Core.Services.DriveBackupService.DriveFile>());
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DriveVerify(string fileId, string? name, CancellationToken ct)
    {
        var r = await _drive.VerifyRedactionAsync(fileId, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? $"{name}: {r.Value}" : $"{name}: {r.Error}";
        return RedirectToAction(nameof(DriveFiles));
    }

    /// <summary>حذف نسخة من Drive — القدرة جاهزة، ولا تُستدعى إلا بأمر المالك.</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DriveDelete(string fileId, string? name, CancellationToken ct)
    {
        if (User.ToRole() != CodeBus.Core.Domain.Role.Owner) return Forbid();
        var r = await _drive.DeleteAsync(fileId, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? $"حُذفت {name} من Drive." : $"لم تُحذف {name}: {r.Error}";
        return RedirectToAction(nameof(DriveFiles));
    }

    [RequireCapability(Capability.ViewAdmin)]
    /// <summary>
    /// فحص ملف نسخة موجود (قراءة فقط): هل يحمل أسرار درايف؟ وهل يُستعاد بلا عطل في Users؟
    /// لا يحذف شيئًا ولا يعدّل شيئًا — يقرأ الملف ويجيب.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Inspect(string name, CancellationToken ct)
    {
        var safe = System.IO.Path.GetFileName(name ?? "");
        if (string.IsNullOrWhiteSpace(safe)) return Json(new { ok = false, error = "اسم الملف مطلوب" });
        var path = System.IO.Path.Combine(_backup.BackupDirectory, safe);
        if (!System.IO.File.Exists(path)) return Json(new { ok = false, error = "الملف غير موجود" });
        var text = await System.IO.File.ReadAllTextAsync(path, ct);
        var (hasSecrets, nullable, detail) = CodeBus.Core.Services.BackupRedaction.Inspect(text);
        var usersInsert = System.Text.RegularExpressions.Regex.Matches(text, @"INSERT INTO \[Users\]").Count;
        return Json(new
        {
            ok = !hasSecrets && nullable,
            file = safe,
            size = new System.IO.FileInfo(path).Length,
            hasSecrets,
            passwordHashNullable = nullable,
            usersRows = usersInsert,
            detail
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(string? reason, CancellationToken ct)
    {
        var result = await _backup.CreateAsync(User.ToActor(Machine.Describe(HttpContext)), reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"أُخذت نسخة احتياطية: {result.Value!.Name} ({result.Value!.Bytes / 1024} كيلوبايت)."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }
    /// <summary>«إضافة السجلات الناقصة فقط»: تُضاف السجلات غير الموجودة ولا يُمسّ أي سجل قائم.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ManageUsers)]
    public async Task<IActionResult> MergeMissing(string name, CancellationToken ct)
    {
        var result = await _backup.MergeMissingAsync(User.ToActor(Machine.Describe(HttpContext)), name, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? result.Value : result.Error;
        return RedirectToAction(nameof(Index));
    }


    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Restore(string name, CancellationToken ct)
    {
        var result = await _backup.RestoreAsync(User.ToActor(Machine.Describe(HttpContext)), name, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"استُعيدت النسخة {name}. أُخذت نسخة أمان من الحالة السابقة قبل الاستعادة."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// حزمة التسليم (أمر المالك ٢:٣٩ ص): كود مصدري + نسخة قاعدة بيانات + أدلة، في ملف واحد.
    /// للمالك فقط، والملف محفوظ في App_Data/owner-bundle خارج أي مسار عام.
    /// </summary>
    [RequireCapability(Capability.ViewAdmin)]
    public IActionResult DeliveryPackage()
    {
        var dir = System.IO.Path.Combine(AppContext.BaseDirectory, "App_Data", "owner-bundle");
        if (!System.IO.Directory.Exists(dir)) return NotFound();
        var file = new System.IO.DirectoryInfo(dir).GetFiles("*.zip")
            .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
        if (file is null) return NotFound();
        return PhysicalFile(file.FullName, "application/zip", file.Name);
    }

    /// <summary>
    /// أمر المالك ١ يناير: رفع **حزمة تشغيل البرنامج** (مجلد النشر) إلى Drive بجانب نسخ القاعدة،
    /// حتى يوجد ما يُشغَّل عليه لو تعطّلت الاستضافة. للمالك فقط، ولا يمسّ قاعدة البيانات ولا الحيّة.
    /// يُستثنى App_Data (نسخ ومرفقات) ومجلد النسخ الاحتياطية من الحزمة.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ManageUsers)]
    public async Task<IActionResult> DriveUploadProgram(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role != Role.Owner)
        {
            TempData["Error"] = "رفع حزمة البرنامج للمالك وحده.";
            return RedirectToAction(nameof(Index));
        }
        var root = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var build = "unknown";
        try
        {
            var b = Path.Combine(root, "build.txt");
            if (System.IO.File.Exists(b)) build = (System.IO.File.ReadAllText(b) ?? "").Trim();
        }
        catch { }
        var stamp = Fmt.ToCairo(DateTime.UtcNow).ToString("yyyyMMdd-HHmm");
        var name = $"CodeBus-Publish-{build}-{stamp}.zip";
        var dir = _backup.BackupDirectory;
        System.IO.Directory.CreateDirectory(dir);
        var zipPath = Path.Combine(dir, name);
        var skip = new[] { "App_Data", "backups", "logs" };
        long bytes;
        try
        {
            await using (var fs = System.IO.File.Create(zipPath))
            using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
            {
                foreach (var file in System.IO.Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(root, file);
                    var first = rel.Split(Path.DirectorySeparatorChar)[0];
                    if (skip.Contains(first, StringComparer.OrdinalIgnoreCase)) continue;
                    if (rel.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                    var entry = zip.CreateEntry(rel.Replace(Path.DirectorySeparatorChar, '/'),
                        System.IO.Compression.CompressionLevel.Optimal);
                    await using var src = System.IO.File.OpenRead(file);
                    await using var dst = entry.Open();
                    await src.CopyToAsync(dst, ct);
                }
            }
            bytes = new System.IO.FileInfo(zipPath).Length;
        }
        catch (Exception ex)
        {
            try { System.IO.File.Delete(zipPath); } catch { }
            TempData["Error"] = "تعذّر تجهيز حزمة البرنامج: " + ex.Message;
            return RedirectToAction(nameof(Index));
        }

        var up = await _drive.UploadAsync(name, ct);
        TempData[up.Succeeded ? "Success" : "Error"] = up.Succeeded
            ? $"رُفعت حزمة البرنامج {name} ({bytes / 1024 / 1024} م.ب) إلى Drive. نسخة القاعدة اليومية كما هي."
            : $"جُهّزت الحزمة {name} ({bytes / 1024 / 1024} م.ب) على الخادم، لكن رفعها فشل: {up.Error}";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>تنزيل نسخة احتياطية إلى جهاز المالك.</summary>
    [RequireCapability(Capability.ManageUsers)]
    public IActionResult Download(string name)
    {
        var safe = System.IO.Path.GetFileName(name ?? string.Empty);
        var path = System.IO.Path.Combine(_backup.BackupDirectory, safe);
        if (!_backup.IsBackupFileName(safe) || !System.IO.File.Exists(path))
            return NotFound();
        return PhysicalFile(path, "application/octet-stream", safe);
    }
}
