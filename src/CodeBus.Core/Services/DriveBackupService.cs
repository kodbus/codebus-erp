using CodeBus.Core.Domain;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace CodeBus.Core.Services;

/// <summary>
/// النسخ الاحتياطي إلى Google Drive: مصادقة OAuth مرة واحدة بحساب المالك، ثم رفع ملف القاعدة
/// إلى مجلد «كود باص ERP — نسخ احتياطية». المعرّف والسر يُحفظان في جدول الإعدادات، ولا يُطبعان في أي سجل.
/// </summary>
public sealed class DriveBackupService
{
    public const string ClientIdKey = "drive.clientId";
    public const string ClientSecretKey = "drive.clientSecret";
    public const string RefreshTokenKey = "drive.refreshToken";
    public const string FolderIdKey = "drive.folderId";
    public const string AccountKey = "drive.account";
    public const string LastUploadKey = "drive.lastUpload";
    public const string FolderName = "كود باص ERP — نسخ احتياطية";

    private const string Scope = "https://www.googleapis.com/auth/drive.file";
    private static readonly HttpClient Http = new();

    private const string EncPrefix = "enc:";

    private readonly SettingsService _settings;
    private readonly BackupService _backup;
    private readonly ISecretProtector _protector;
    private readonly Microsoft.Extensions.Configuration.IConfiguration? _config;

    public DriveBackupService(SettingsService settings, BackupService backup,
        ISecretProtector? protector = null, Microsoft.Extensions.Configuration.IConfiguration? config = null)
    {
        _settings = settings;
        _backup = backup;
        _protector = protector ?? new PassthroughSecretProtector();
        _config = config;
    }

    /// <summary>مفتاح العميل: من الإعدادات أولًا، ثم من appsettings (توافقًا مع الوضع القديم).</summary>
    private async Task<string> ClientIdAsync(CancellationToken ct)
    {
        var v = await _settings.GetAsync(ClientIdKey, "", ct);
        if (!string.IsNullOrWhiteSpace(v)) return v;
        return _config?["Drive:ClientId"] ?? "";
    }

    /// <summary>السر: من الإعدادات (مشفّرًا) أولًا، ثم من appsettings.</summary>
    private async Task<string> ClientSecretAsync(CancellationToken ct)
    {
        var v = await _settings.GetAsync(ClientSecretKey, "", ct);
        if (!string.IsNullOrWhiteSpace(v))
            return v.StartsWith(EncPrefix, StringComparison.Ordinal) ? _protector.Unprotect(v.Substring(EncPrefix.Length)) : v;
        return _config?["Drive:ClientSecret"] ?? "";
    }

    public sealed record DriveStatus(bool Configured, bool Connected, string? Account, string? FolderId, string? LastUpload);

    public async Task<DriveStatus> StatusAsync(CancellationToken ct = default)
    {
        var all = await _settings.AllAsync(ct);
        var configured = !string.IsNullOrWhiteSpace(await ClientIdAsync(ct))
                      && !string.IsNullOrWhiteSpace(await ClientSecretAsync(ct));
        var connected = all.TryGetValue(RefreshTokenKey, out var rt) && !string.IsNullOrWhiteSpace(rt);
        all.TryGetValue(AccountKey, out var acc);
        all.TryGetValue(FolderIdKey, out var folder);
        all.TryGetValue(LastUploadKey, out var last);
        return new DriveStatus(configured, connected, acc, folder, last);
    }

    public async Task SetCredentialsAsync(string clientId, string? clientSecret, CancellationToken ct = default)
    {
        await _settings.SetAsync(ClientIdKey, (clientId ?? "").Trim(), ct);
        // أمر المالك ٣:٢٤ ص: السر يُخزَّن مشفّرًا في قاعدة البيانات، ولا يُطبع ولا يُكتب في ملف.
        if (!string.IsNullOrWhiteSpace(clientSecret))
            await _settings.SetAsync(ClientSecretKey, EncPrefix + _protector.Protect(clientSecret.Trim()), ct);
    }

    public async Task<string> BuildAuthUrlAsync(string redirectUri, CancellationToken ct = default)
    {
        var clientId = await ClientIdAsync(ct);
        var q = new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["scope"] = Scope,
            ["access_type"] = "offline",
            ["prompt"] = "consent",
            ["include_granted_scopes"] = "true"
        };
        var qs = string.Join("&", q.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
        return "https://accounts.google.com/o/oauth2/v2/auth?" + qs;
    }

    public async Task<OperationResult<string>> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct = default)
    {
        var clientId = await ClientIdAsync(ct);
        var secret = await ClientSecretAsync(ct);
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(secret))
            return OperationResult<string>.Fail("لم تُضبط بيانات تطبيق Google بعد.", "not_configured");

        using var body = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["code"] = code,
            ["client_id"] = clientId,
            ["client_secret"] = secret,
            ["redirect_uri"] = redirectUri,
            ["grant_type"] = "authorization_code"
        });
        using var resp = await Http.PostAsync("https://oauth2.googleapis.com/token", body, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            return OperationResult<string>.Fail("رفضت Google تبادل الرمز. تأكد أن رابط العودة مضاف في تطبيق OAuth.", "google_error");
        using var doc = JsonDocument.Parse(text);
        var refresh = doc.RootElement.TryGetProperty("refresh_token", out var r) ? r.GetString() : null;
        if (string.IsNullOrWhiteSpace(refresh))
            return OperationResult<string>.Fail("لم تُرجع Google رمز تجديد دائم. أعد الربط ووافق على الصلاحية من جديد.", "no_refresh");
        await _settings.SetAsync(RefreshTokenKey, refresh!, ct);
        var account = await GetAccountEmailAsync(refresh!, ct);
        if (!string.IsNullOrWhiteSpace(account)) await _settings.SetAsync(AccountKey, account!, ct);
        return OperationResult<string>.Ok(account ?? "تم الربط");
    }

    private async Task<string?> GetAccessTokenAsync(CancellationToken ct)
    {
        var clientId = await ClientIdAsync(ct);
        var secret = await ClientSecretAsync(ct);
        var refresh = await _settings.GetAsync(RefreshTokenKey, "", ct);
        if (string.IsNullOrWhiteSpace(refresh)) return null;
        using var body = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["client_secret"] = secret,
            ["refresh_token"] = refresh,
            ["grant_type"] = "refresh_token"
        });
        using var resp = await Http.PostAsync("https://oauth2.googleapis.com/token", body, ct);
        if (!resp.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        return doc.RootElement.TryGetProperty("access_token", out var t) ? t.GetString() : null;
    }

    private async Task<string?> GetAccountEmailAsync(string refreshToken, CancellationToken ct)
    {
        var token = await GetAccessTokenAsync(ct);
        if (token is null) return null;
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://www.googleapis.com/drive/v3/about?fields=user");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await Http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        return doc.RootElement.TryGetProperty("user", out var u) && u.TryGetProperty("emailAddress", out var e) ? e.GetString() : null;
    }

    private async Task<string?> EnsureFolderAsync(string token, CancellationToken ct)
    {
        var stored = await _settings.GetAsync(FolderIdKey, "", ct);
        if (!string.IsNullOrWhiteSpace(stored)) return stored;
        var q = Uri.EscapeDataString($"name='{FolderName}' and mimeType='application/vnd.google-apps.folder' and trashed=false");
        using var search = new HttpRequestMessage(HttpMethod.Get, $"https://www.googleapis.com/drive/v3/files?q={q}&fields=files(id,name)&pageSize=5");
        search.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using (var sr = await Http.SendAsync(search, ct))
        {
            if (sr.IsSuccessStatusCode)
            {
                using var sdoc = JsonDocument.Parse(await sr.Content.ReadAsStringAsync(ct));
                if (sdoc.RootElement.TryGetProperty("files", out var files) && files.GetArrayLength() > 0)
                {
                    var id = files[0].GetProperty("id").GetString();
                    if (!string.IsNullOrWhiteSpace(id)) { await _settings.SetAsync(FolderIdKey, id!, ct); return id; }
                }
            }
        }
        var meta = JsonSerializer.Serialize(new { name = FolderName, mimeType = "application/vnd.google-apps.folder" });
        using var create = new HttpRequestMessage(HttpMethod.Post, "https://www.googleapis.com/drive/v3/files?fields=id");
        create.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        create.Content = new StringContent(meta, Encoding.UTF8, "application/json");
        using var cr = await Http.SendAsync(create, ct);
        if (!cr.IsSuccessStatusCode) return null;
        using var cdoc = JsonDocument.Parse(await cr.Content.ReadAsStringAsync(ct));
        var newId = cdoc.RootElement.TryGetProperty("id", out var nid) ? nid.GetString() : null;
        if (!string.IsNullOrWhiteSpace(newId)) await _settings.SetAsync(FolderIdKey, newId!, ct);
        return newId;
    }

    /// <summary>رفع ملف نسخة احتياطية إلى Drive. يُرجع معرّف الملف وحجمه.</summary>
    public async Task<OperationResult<(string FileId, string Name, long Bytes)>> UploadAsync(string fileName, CancellationToken ct = default)
    {
        var token = await GetAccessTokenAsync(ct);
        if (token is null) return OperationResult<(string, string, long)>.Fail("لم يُربط حساب Google بعد، أو انتهت صلاحية الربط. أعد الربط.", "not_connected");
        var folderId = await EnsureFolderAsync(token, ct);
        if (folderId is null) return OperationResult<(string, string, long)>.Fail("تعذّر إنشاء مجلد النسخ في Drive.", "no_folder");

        var path = Path.Combine(_backup.BackupDirectory, fileName);
        if (!File.Exists(path)) return OperationResult<(string, string, long)>.Fail("ملف النسخة غير موجود على الخادم.", "missing_file");
        var bytes = await File.ReadAllBytesAsync(path, ct);

        var boundary = "codebus" + Guid.NewGuid().ToString("N");
        var meta = JsonSerializer.Serialize(new { name = fileName, parents = new[] { folderId } });
        using var content = new MultipartContent("related", boundary);
        var metaPart = new StringContent(meta, Encoding.UTF8, "application/json");
        content.Add(metaPart);
        var filePart = new ByteArrayContent(bytes);
        filePart.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(filePart);

        using var req = new HttpRequestMessage(HttpMethod.Post, "https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart&fields=id,name,size");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Content = content;
        using var resp = await Http.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            return OperationResult<(string, string, long)>.Fail("رفض Drive رفع الملف. تحقق من تفعيل Drive API ومن الصلاحية.", "drive_error");
        using var doc = JsonDocument.Parse(text);
        var id = doc.RootElement.TryGetProperty("id", out var i) ? i.GetString() ?? "" : "";
        await _settings.SetAsync(LastUploadKey, $"{fileName}|{DateTime.UtcNow:O}|{bytes.Length}", ct);
        return OperationResult<(string, string, long)>.Ok((id, fileName, bytes.Length));
    }

    public sealed record DriveFile(string Id, string Name, long Bytes, DateTime? CreatedUtc);

    /// <summary>عدد النسخ التي تُبقى في Drive عند التقليم التلقائي (أمر main ١ يناير).</summary>
    public const int KeepOnDrive = 30;

    /// <summary>
    /// اختيار ملفات التقليم: يُبقي الأحدث ويحذف الأقدم، ولا يمسّ غير ملفات .sql داخل مجلد النسخ.
    /// دالة نقية تُختبَر وحدها بلا شبكة.
    /// </summary>
    public static IReadOnlyList<DriveFile> SelectForDeletion(IReadOnlyList<DriveFile> files, int keep)
    {
        if (keep < 1) keep = 1;
        var ordered = files
            .Where(f => !string.IsNullOrWhiteSpace(f.Id) && f.Name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.CreatedUtc ?? DateTime.MinValue)
            .ThenByDescending(f => f.Id, StringComparer.Ordinal)
            .ToList();
        if (ordered.Count <= keep) return Array.Empty<DriveFile>();
        return ordered.Skip(keep).ToList();
    }

    public sealed record DrivePruneResult(int Kept, int Deleted, IReadOnlyList<string> Names, string? Error);

    /// <summary>
    /// تقليم مجلد النسخ في Drive: يُبقي آخر <paramref name="keep"/> نسخة ويحذف ما قبلها.
    /// الحذف في Drive يذهب إلى سلة المهملات (يمكن استرجاعه ٣٠ يومًا)، ونسخ الخادم لا تُمسّ.
    /// </summary>
    public async Task<OperationResult<DrivePruneResult>> PruneAsync(int keep = KeepOnDrive, CancellationToken ct = default)
    {
        var token = await GetAccessTokenAsync(ct);
        if (token is null) return OperationResult<DrivePruneResult>.Fail("لم يُربط حساب Google بعد.", "not_connected");
        var folderId = await EnsureFolderAsync(token, ct);
        if (folderId is null) return OperationResult<DrivePruneResult>.Fail("تعذّر الوصول إلى مجلد النسخ.", "no_folder");

        var all = new List<DriveFile>();
        string? pageToken = null;
        for (var page = 0; page < 20; page++)
        {
            var url = $"https://www.googleapis.com/drive/v3/files?q='{folderId}'+in+parents+and+trashed=false&fields=nextPageToken,files(id,name,size,createdTime)&pageSize=100&orderBy=createdTime desc";
            if (!string.IsNullOrWhiteSpace(pageToken)) url += "&pageToken=" + Uri.EscapeDataString(pageToken);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var resp = await Http.SendAsync(req, ct);
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode) return OperationResult<DrivePruneResult>.Fail("رفض Drive قراءة المجلد.", "drive_error");
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("files", out var files))
            {
                foreach (var f in files.EnumerateArray())
                {
                    var id = f.TryGetProperty("id", out var i) ? i.GetString() ?? "" : "";
                    var name = f.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var size = f.TryGetProperty("size", out var sz) && long.TryParse(sz.GetString(), out var b) ? b : 0;
                    DateTime? created = f.TryGetProperty("createdTime", out var c) && DateTime.TryParse(c.GetString(), out var d) ? d : null;
                    all.Add(new DriveFile(id, name, size, created));
                }
            }
            pageToken = doc.RootElement.TryGetProperty("nextPageToken", out var nt) ? nt.GetString() : null;
            if (string.IsNullOrWhiteSpace(pageToken)) break;
        }

        var doomed = SelectForDeletion(all, keep);
        var deletedNames = new List<string>();
        string? firstError = null;
        foreach (var f in doomed)
        {
            var del = await DeleteAsync(f.Id, ct);
            if (del.Succeeded) deletedNames.Add(f.Name);
            else firstError ??= del.Error;
        }
        return OperationResult<DrivePruneResult>.Ok(
            new DrivePruneResult(all.Count - deletedNames.Count, deletedNames.Count, deletedNames, firstError));
    }

    /// <summary>ملفات مجلد النسخ في Drive (بند ٦: التحقق من النسخة المرفوعة).</summary>
    public async Task<OperationResult<IReadOnlyList<DriveFile>>> ListAsync(CancellationToken ct = default)
    {
        var token = await GetAccessTokenAsync(ct);
        if (token is null) return OperationResult<IReadOnlyList<DriveFile>>.Fail("لم يُربط حساب Google بعد.", "not_connected");
        var folderId = await EnsureFolderAsync(token, ct);
        if (folderId is null) return OperationResult<IReadOnlyList<DriveFile>>.Fail("تعذّر الوصول إلى مجلد النسخ.", "no_folder");

        var url = $"https://www.googleapis.com/drive/v3/files?q='" + folderId + "'+in+parents+and+trashed=false&fields=files(id,name,size,createdTime)&pageSize=50&orderBy=createdTime desc";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await Http.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) return OperationResult<IReadOnlyList<DriveFile>>.Fail("رفض Drive قراءة المجلد.", "drive_error");
        using var doc = JsonDocument.Parse(text);
        var list = new List<DriveFile>();
        if (doc.RootElement.TryGetProperty("files", out var files))
        {
            foreach (var f in files.EnumerateArray())
            {
                var id = f.TryGetProperty("id", out var i) ? i.GetString() ?? "" : "";
                var name = f.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var size = f.TryGetProperty("size", out var sz) && long.TryParse(sz.GetString(), out var b) ? b : 0;
                DateTime? created = f.TryGetProperty("createdTime", out var c) && DateTime.TryParse(c.GetString(), out var d) ? d : null;
                list.Add(new DriveFile(id, name, size, created));
            }
        }
        return OperationResult<IReadOnlyList<DriveFile>>.Ok(list);
    }

    /// <summary>ينزّل ملف نسخة من Drive للتحقق من محتواه.</summary>
    public async Task<OperationResult<byte[]>> DownloadAsync(string fileId, CancellationToken ct = default)
    {
        var token = await GetAccessTokenAsync(ct);
        if (token is null) return OperationResult<byte[]>.Fail("لم يُربط حساب Google بعد.", "not_connected");
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://www.googleapis.com/drive/v3/files/{fileId}?alt=media");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await Http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) return OperationResult<byte[]>.Fail("تعذّر تنزيل الملف من Drive.", "drive_error");
        return OperationResult<byte[]>.Ok(await resp.Content.ReadAsByteArrayAsync(ct));
    }

    /// <summary>حذف نسخة من Drive — جاهز، ولا يُستدعى بلا أمر المالك.</summary>
    public async Task<OperationResult> DeleteAsync(string fileId, CancellationToken ct = default)
    {
        var token = await GetAccessTokenAsync(ct);
        if (token is null) return OperationResult.Fail("لم يُربط حساب Google بعد.", "not_connected");
        using var req = new HttpRequestMessage(HttpMethod.Delete, $"https://www.googleapis.com/drive/v3/files/{fileId}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await Http.SendAsync(req, ct);
        return resp.IsSuccessStatusCode ? OperationResult.Ok() : OperationResult.Fail("رفض Drive حذف الملف.", "drive_error");
    }

    /// <summary>
    /// بند ٦: تحقق قاطع أن نسخة Drive لا تحمل كلمات مرور — يُنزّل الملف ويقرأ سطور جدول Users.
    /// </summary>
    public async Task<OperationResult<string>> VerifyRedactionAsync(string fileId, CancellationToken ct = default)
    {
        var dl = await DownloadAsync(fileId, ct);
        if (!dl.Succeeded || dl.Value is null) return OperationResult<string>.Fail(dl.Error ?? "تعذّر التنزيل.", "drive_error");
        var text = Encoding.UTF8.GetString(dl.Value);

        var userLines = text.Split('\n').Where(l => l.Contains("INSERT INTO [Users]", StringComparison.OrdinalIgnoreCase)).ToList();
        if (userLines.Count == 0)
            return OperationResult<string>.Fail("الملف لا يحتوي سطور مستخدمين، فلا يمكن الحكم.", "no_users");
        var withHash = userLines.Count(l => l.Contains("PasswordHash", StringComparison.OrdinalIgnoreCase));
        var hasHeaderNote = text.Contains("بلا كلمات مرور", StringComparison.Ordinal);

        // أمر main ٢٧ ديسمبر: الفحص يجب أن يجيب عن الأسئلة الثلاثة لا عن الهاشات وحدها.
        var (hasSecrets, hashNullable, detail) = BackupRedaction.Inspect(text);

        if (hasSecrets)
            return OperationResult<string>.Fail("خطر: الملف يحمل أسرار وصول إلى Drive (drive.clientSecret أو drive.refreshToken) — لا تُشارَك هذه النسخة.", "secrets_present");
        if (withHash > 0)
            return OperationResult<string>.Fail($"تحذير: {withHash} سطر مستخدمين في هذه النسخة يحتوي PasswordHash — النسخة غير منزوعة.", "hash_present");
        if (!hashNullable)
            return OperationResult<string>.Fail("النسخة بلا هاشات لكن عمود PasswordHash فيها NOT NULL — أول صف مستخدم سيفشل عند الاستعادة. " + detail, "not_restorable");

        return OperationResult<string>.Ok(
            $"النسخة سليمة وقابلة للاستعادة: {userLines.Count} سطر مستخدمين بلا PasswordHash، ولا أسرار درايف، "
            + $"وعمود PasswordHash يُنشأ NULL ({detail})."
            + (hasHeaderNote ? " وفيها سطر يوضح أنها نسخة Drive." : ""));
    }
}
