using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>طلب المالك ٢٦ ديسمبر: نجمة بجوار كل شاشة تُعلّمها كمفضلة، وتُحفظ في حسابه لا في المتصفح.</summary>
public sealed record FavoriteItem(string Controller, string Action, string Label);

public sealed class FavoritesService
{
    private readonly CodeBusDbContext _db;
    public FavoritesService(CodeBusDbContext db) => _db = db;

    public async Task<List<FavoriteItem>> GetAsync(Actor actor, CancellationToken ct = default)
    {
        var json = await _db.Users.AsNoTracking().Where(u => u.Id == actor.UserId)
            .Select(u => u.FavoritesJson).FirstOrDefaultAsync(ct);
        return Parse(json);
    }

    public async Task<List<FavoriteItem>> ToggleAsync(Actor actor, string controller, string action, string label, CancellationToken ct = default)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == actor.UserId, ct);
        if (user is null) return new List<FavoriteItem>();
        var list = Parse(user.FavoritesJson);
        var i = list.FindIndex(x => string.Equals(x.Controller, controller, StringComparison.OrdinalIgnoreCase)
                                 && string.Equals(x.Action, action, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) list.RemoveAt(i);
        else list.Add(new FavoriteItem(controller ?? "", action ?? "",
            CleanLabel(string.IsNullOrWhiteSpace(label) ? controller ?? "" : label)));
        user.FavoritesJson = Serialize(list);
        await _db.SaveChangesAsync(ct);
        return list;
    }

    private static List<FavoriteItem> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new List<FavoriteItem>();
        try
        {
            var list = System.Text.Json.JsonSerializer.Deserialize<List<FavoriteItem>>(json!) ?? new List<FavoriteItem>();
            // اسم البند يُعرض نصًّا فقط: تُزال أي رموز تعبيرية بقيت من القائمة القديمة.
            return list.Select(x => x with { Label = CleanLabel(x.Label) }).ToList();
        }
        catch { return new List<FavoriteItem>(); }
    }

    private static string CleanLabel(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var sb = new System.Text.StringBuilder();
        foreach (var ch in s!)
        {
            if (char.IsSurrogate(ch)) continue;
            if (ch >= '\u2190' && ch <= '\u2BFF') continue;
            if (ch == '\uFE0F' || ch == '\u200D' || ch == '\u2764') continue;
            sb.Append(ch);
        }
        return sb.ToString().Trim();
    }

    private static string Serialize(List<FavoriteItem> list) => System.Text.Json.JsonSerializer.Serialize(list);
}
