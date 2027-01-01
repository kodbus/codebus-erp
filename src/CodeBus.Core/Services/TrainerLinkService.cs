using System.Text.Json;

namespace CodeBus.Core.Services;

/// <summary>رابط تدريب: التوكن ومَن أنشأه ومتى ينتهي وهل أُبطل.</summary>
public sealed record TrainerLink(string Token, string CreatedBy, DateTime CreatedAtUtc, DateTime ExpiresAtUtc, bool Revoked)
{
    public bool IsActive(DateTime nowUtc) => !Revoked && ExpiresAtUtc > nowUtc;
}

/// <summary>
/// جلسات التدريب المؤقتة (أمر المالك ١ يناير): رابط موقّع يفتح جلسة بلا اسم ولا كلمة سر.
/// تُحفظ في الإعدادات (AppSettings) بمفتاح trainer.link.&lt;token&gt; — بلا جدول جديد وبلا عمود جديد،
/// وتُرفض تلقائيًا بعد المدة أو عند الإبطال.
/// </summary>
public sealed class TrainerLinkService
{
    public const string KeyPrefix = "trainer.link.";

    private readonly SettingsService _settings;
    private readonly IAppClock _clock;

    public TrainerLinkService(SettingsService settings, IAppClock clock)
    {
        _settings = settings;
        _clock = clock;
    }

    private sealed class Row
    {
        public string By { get; set; } = "";
        public DateTime At { get; set; }
        public DateTime Exp { get; set; }
        public bool Revoked { get; set; }
    }

    public static string NewToken() => Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")[..8];

    public async Task<TrainerLink> CreateAsync(string createdBy, TimeSpan life, CancellationToken ct = default)
    {
        var token = NewToken();
        var now = _clock.UtcNow;
        var row = new Row { By = createdBy, At = now, Exp = now.Add(life), Revoked = false };
        await _settings.SetAsync(KeyPrefix + token, JsonSerializer.Serialize(row), ct);
        return new TrainerLink(token, createdBy, now, row.Exp, false);
    }

    public async Task<TrainerLink?> FindAsync(string? token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length < 16) return null;
        var raw = await _settings.GetAsync(KeyPrefix + token, "", ct);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            var row = JsonSerializer.Deserialize<Row>(raw);
            if (row is null) return null;
            return new TrainerLink(token!, row.By, row.At, row.Exp, row.Revoked);
        }
        catch { return null; }
    }

    public async Task<bool> IsValidAsync(string? token, CancellationToken ct = default)
    {
        var link = await FindAsync(token, ct);
        return link is not null && link.IsActive(_clock.UtcNow);
    }

    public async Task RevokeAsync(string? token, CancellationToken ct = default)
    {
        var link = await FindAsync(token, ct);
        if (link is null) return;
        var row = new Row { By = link.CreatedBy, At = link.CreatedAtUtc, Exp = link.ExpiresAtUtc, Revoked = true };
        await _settings.SetAsync(KeyPrefix + link.Token, JsonSerializer.Serialize(row), ct);
    }

    public async Task<IReadOnlyList<TrainerLink>> AllAsync(CancellationToken ct = default)
    {
        var all = await _settings.AllAsync(ct);
        var list = new List<TrainerLink>();
        foreach (var kv in all)
        {
            if (!kv.Key.StartsWith(KeyPrefix, StringComparison.Ordinal)) continue;
            var link = await FindAsync(kv.Key.Substring(KeyPrefix.Length), ct);
            if (link is not null) list.Add(link);
        }
        return list.OrderByDescending(x => x.CreatedAtUtc).ToList();
    }
}
