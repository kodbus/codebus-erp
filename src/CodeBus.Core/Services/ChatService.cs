using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الدردشة العامة وغرف المجموعات (طلب المالك ٢٨ ديسمبر). قواعد ثابتة:
/// غرفة «general» يراها الجميع · «said» و«cairo» بحسب مجموعة مكتب المستخدم · «managers» للمالك والمدير العام ·
/// المكتب الرئيسي (OF1) مراقب عام يرى العامة وغرفتي المجموعتين ولا يرى غرفة المديرين ·
/// نص فقط · لا حذف يمحو الأثر (الصف يبقى بعلامة «حُذفت») · الموظف يحذف رسالته، والمالك/المدير أي رسالة.
/// </summary>
public sealed class ChatService
{
    public const string General = "general";
    public const int MaxLength = 2000;

    public static readonly (string Key, string Name)[] AllRooms =
    {
        (General, "الدردشة العامة"),
        ("said", "الصعيد"),
        ("cairo", "القاهرة"),
        ("managers", "المديرون")
    };

    public static string RoomName(string key) => AllRooms.FirstOrDefault(r => r.Key == key).Name ?? "الدردشة العامة";

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public ChatService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public sealed record Room(string Key, string Name, int Unread);

    /// <summary>الغرف المسموحة لهذا المستخدم، العامة أولًا ثم غرفة مجموعته.</summary>
    public async Task<IReadOnlyList<Room>> RoomsForAsync(Actor actor, CancellationToken ct = default)
    {
        var office = actor.OfficeId is int oid
            ? await _db.Offices.AsNoTracking().Where(o => o.Id == oid).Select(o => new { o.Code, o.Group }).FirstOrDefaultAsync(ct)
            : null;
        var result = new List<Room>();
        foreach (var r in AllRooms)
            if (CanAccess(r.Key, actor.Role, office?.Group, office?.Code))
                result.Add(new Room(r.Key, r.Name, await UnreadAsync(actor, r.Key, ct)));
        return result;
    }

    /// <summary>قاعدة الرؤية: العامة للجميع، غرفة المجموعة لأهلها، المديرون للمالك والمدير، وOF1 مراقب عام.</summary>
    public static bool CanAccess(string room, Role role, string? officeGroup, string? officeCode)
    {
        var isMain = string.Equals((officeCode ?? "").Trim(), "OF1", StringComparison.OrdinalIgnoreCase);
        return (room ?? General).ToLowerInvariant() switch
        {
            General => true,
            "managers" => role is Role.Owner or Role.Manager,
            "said" => role is Role.Owner or Role.Manager || isMain || string.Equals(officeGroup, "said", StringComparison.OrdinalIgnoreCase),
            "cairo" => role is Role.Owner or Role.Manager || isMain || string.Equals(officeGroup, "cairo", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    private async Task<bool> AllowedAsync(Actor actor, string room, CancellationToken ct)
    {
        string? group = null, code = null;
        if (actor.OfficeId is int oid)
        {
            var o = await _db.Offices.AsNoTracking().Where(x => x.Id == oid).Select(x => new { x.Group, x.Code }).FirstOrDefaultAsync(ct);
            group = o?.Group; code = o?.Code;
        }
        return CanAccess(room, actor.Role, group, code);
    }

    public sealed record Row(int Id, string Author, string? Office, DateTime AtUtc, string Body, bool Deleted,
        bool Mine, bool CanDelete);

    public async Task<OperationResult<int>> SendAsync(Actor actor, string room, string? body, CancellationToken ct = default)
    {
        var key = Normalize(room);
        if (!await AllowedAsync(actor, key, ct)) return OperationResult<int>.Fail("لا تملك هذه الغرفة.", "forbidden");
        var text = (body ?? string.Empty).Trim();
        if (text.Length == 0) return OperationResult<int>.Fail("الرسالة فارغة.", "empty");
        if (text.Length > MaxLength) return OperationResult<int>.Fail($"الرسالة أطول من {MaxLength} حرف.", "too_long");
        var officeName = actor.OfficeId is int oid2
            ? await _db.Offices.AsNoTracking().Where(o => o.Id == oid2).Select(o => o.Name).FirstOrDefaultAsync(ct)
            : null;
        var msg = new ChatMessage
        {
            RoomKey = key,
            AuthorUserId = actor.UserId,
            AuthorName = await DisplayNameAsync(actor, officeName, ct),
            OfficeId = actor.OfficeId,
            OfficeName = officeName,
            Body = text,
            AtUtc = _clock.UtcNow
        };
        _db.ChatMessages.Add(msg);
        await _db.SaveChangesAsync(ct);
        await MarkReadAsync(actor, key, msg.Id, ct);
        return OperationResult<int>.Ok(msg.Id);
    }

    /// <summary>
    /// الاسم المعروض في الدردشة (أمر المالك ٢٩ ديسمبر): اسم الموظف المرتبط إن وُجد، وإلا «المالك» لحساب المالك،
    /// وإلا اسم المكتب. البريد الإلكتروني لا يظهر لأحد في الدردشة.
    /// </summary>
    private async Task<string> DisplayNameAsync(Actor actor, string? officeName, CancellationToken ct)
    {
        var emp = await _db.Employees.AsNoTracking()
            .Where(e => e.UserId == actor.UserId)
            .Select(e => e.FullName)
            .FirstOrDefaultAsync(ct);
        if (!string.IsNullOrWhiteSpace(emp)) return emp!.Trim();
        if (actor.Role == Role.Owner) return "محمود أحمد الكودي";
        if (!string.IsNullOrWhiteSpace(officeName)) return officeName!.Trim();
        if (!string.IsNullOrWhiteSpace(actor.UserName) && !actor.UserName.Contains('@')) return actor.UserName.Trim();
        return "مستخدم";
    }

    public async Task<IReadOnlyList<Row>> ListAsync(Actor actor, string room, int take = 300, string? search = null, CancellationToken ct = default)
    {
        var key = Normalize(room);
        if (!await AllowedAsync(actor, key, ct)) return Array.Empty<Row>();
        var q = _db.ChatMessages.AsNoTracking().Where(m => m.RoomKey == key);
        var s = (search ?? string.Empty).Trim();
        if (s.Length > 0) q = q.Where(m => m.Body.Contains(s));
        var rows = await q.OrderByDescending(m => m.Id).Take(Math.Clamp(take, 1, 500)).ToListAsync(ct);
        rows.Reverse();
        return rows.Select(m => ToRow(actor, m)).ToList();
    }

    public async Task<IReadOnlyList<Row>> SinceAsync(Actor actor, string room, int afterId, CancellationToken ct = default)
    {
        var key = Normalize(room);
        if (!await AllowedAsync(actor, key, ct)) return Array.Empty<Row>();
        var rows = await _db.ChatMessages.AsNoTracking()
            .Where(m => m.RoomKey == key && m.Id > afterId)
            .OrderBy(m => m.Id).Take(200).ToListAsync(ct);
        return rows.Select(m => ToRow(actor, m)).ToList();
    }

    private static Row ToRow(Actor actor, ChatMessage m)
    {
        var mine = m.AuthorUserId == actor.UserId;
        var canDelete = !m.IsDeleted && (mine || actor.Role is Role.Owner or Role.Manager);
        return new Row(m.Id, m.AuthorName, m.OfficeName, m.AtUtc, m.IsDeleted ? string.Empty : m.Body, m.IsDeleted, mine, canDelete);
    }

    public async Task<OperationResult> DeleteAsync(Actor actor, int id, CancellationToken ct = default)
    {
        var msg = await _db.ChatMessages.FirstOrDefaultAsync(m => m.Id == id, ct);
        if (msg is null) return OperationResult.Fail("الرسالة غير موجودة.", "not_found");
        if (!await AllowedAsync(actor, msg.RoomKey, ct)) return OperationResult.Fail("لا تملك هذه الغرفة.", "forbidden");
        if (msg.IsDeleted) return OperationResult.Ok();
        var mine = msg.AuthorUserId == actor.UserId;
        if (!mine && actor.Role is not (Role.Owner or Role.Manager))
            return OperationResult.Fail("تحذف رسالتك وحدها. حذف رسائل الآخرين للمدير العام والمالك.", "forbidden");
        msg.DeletedAtUtc = _clock.UtcNow;
        msg.DeletedByUserId = actor.UserId;
        msg.DeletedByName = actor.UserName;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "حذف رسالة في الدردشة", "ChatMessage", msg.Id.ToString(),
            $"غرفة {RoomName(msg.RoomKey)} — حُذفت رسالة «{Truncate(msg.Body, 60)}» لصاحبها {msg.AuthorName} — حذفها {actor.UserName}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    public async Task MarkReadAsync(Actor actor, string room, int? upToId = null, CancellationToken ct = default)
    {
        var key = Normalize(room);
        var last = upToId ?? await _db.ChatMessages.AsNoTracking()
            .Where(m => m.RoomKey == key).Select(m => (int?)m.Id).MaxAsync(ct) ?? 0;
        if (last <= 0) return;
        var state = await _db.ChatReadStates.FirstOrDefaultAsync(r => r.RoomKey == key && r.UserId == actor.UserId, ct);
        if (state is null)
            _db.ChatReadStates.Add(new ChatReadState { RoomKey = key, UserId = actor.UserId, LastReadMessageId = last, UpdatedAtUtc = _clock.UtcNow });
        else if (last > state.LastReadMessageId)
        {
            state.LastReadMessageId = last;
            state.UpdatedAtUtc = _clock.UtcNow;
        }
        await _db.SaveChangesAsync(ct);
    }

    public async Task<int> UnreadAsync(Actor actor, string room, CancellationToken ct = default)
    {
        var key = Normalize(room);
        var lastRead = await _db.ChatReadStates.AsNoTracking()
            .Where(r => r.RoomKey == key && r.UserId == actor.UserId)
            .Select(r => (int?)r.LastReadMessageId).FirstOrDefaultAsync(ct) ?? 0;
        return await _db.ChatMessages.AsNoTracking()
            .Where(m => m.RoomKey == key && m.Id > lastRead && m.AuthorUserId != actor.UserId && m.DeletedAtUtc == null)
            .CountAsync(ct);
    }

    public static string Normalize(string? room)
    {
        var k = (room ?? General).Trim().ToLowerInvariant();
        return AllRooms.Any(r => r.Key == k) ? k : General;
    }
}
