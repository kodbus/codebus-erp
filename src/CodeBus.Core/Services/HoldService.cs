using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الحجز المؤقت (hold): يحجز الكرسي لمدة دقائق لمن يشتري الآن، فلا يُباع لغيره، ثم يُحرَّر تلقائيًا بانتهاء المدة.
/// الجدول يُنشأ عند الإقلاع إن لم يكن موجودًا.
/// </summary>
public sealed class HoldService
{
    public const int DefaultMinutes = 15;

    private readonly Data.CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public HoldService(Data.CodeBusDbContext db, AuditService audit, IAppClock clock)
    {
        _db = db; _audit = audit; _clock = clock;
    }

    public sealed record Hold(int Id, int TripId, int SeatNumber, string PassengerName, string? PassengerPhone, DateTime ExpiresAtUtc, DateTime CreatedAtUtc);

    public async Task EnsureTableAsync(CancellationToken ct = default)
        => await _db.Database.ExecuteSqlRawAsync(
            "CREATE TABLE IF NOT EXISTS TicketHolds (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, TripId INTEGER NOT NULL, SeatNumber INTEGER NOT NULL, PassengerName TEXT NOT NULL, PassengerPhone TEXT NULL, CreatedAtUtc TEXT NOT NULL, ExpiresAtUtc TEXT NOT NULL, CreatedByUserId INTEGER NOT NULL, Released INTEGER NOT NULL DEFAULT 0);", ct);

    private static DateTime Parse(string s) => DateTime.TryParse(s, out var d) ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : DateTime.UtcNow;

    public async Task<IReadOnlyList<Hold>> ActiveAsync(int tripId, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var list = new List<Hold>();
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Id, TripId, SeatNumber, PassengerName, PassengerPhone, CreatedAtUtc, ExpiresAtUtc FROM TicketHolds WHERE TripId = @t AND Released = 0 ORDER BY SeatNumber";
        var p = cmd.CreateParameter(); p.ParameterName = "@t"; p.Value = tripId; cmd.Parameters.Add(p);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var now = _clock.UtcNow;
        while (await r.ReadAsync(ct))
        {
            var expires = Parse(r.GetString(6));
            if (expires <= now) continue;   // منتهي
            list.Add(new Hold(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), expires, Parse(r.GetString(5))));
        }
        return list;
    }


    /// <summary>الحجز المعلّق برقمه — لصفحة التأكيد التي تعرض المهلة للراكب (أمر المالك ٢٥ ديسمبر).</summary>
    public async Task<Hold?> FindAsync(int holdId, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Id, TripId, SeatNumber, PassengerName, PassengerPhone, CreatedAtUtc, ExpiresAtUtc, Released FROM TicketHolds WHERE Id = @id";
        var p = cmd.CreateParameter(); p.ParameterName = "@id"; p.Value = holdId; cmd.Parameters.Add(p);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        var released = !r.IsDBNull(7) && r.GetInt32(7) == 1;
        var expires = Parse(r.GetString(6));
        if (released || expires <= _clock.UtcNow) return null;
        return new Hold(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), expires, Parse(r.GetString(5)));
    }

    /// <summary>أحدث حجز معلّق على مقعد معيّن — لربط نتيجة الإنشاء بصفحة التأكيد.</summary>
    public async Task<Hold?> LatestForSeatAsync(int tripId, int seatNumber, CancellationToken ct = default)
        => (await ActiveAsync(tripId, ct)).Where(h => h.SeatNumber == seatNumber).OrderByDescending(h => h.Id).FirstOrDefault();

    /// <summary>
    /// من أخذ المقعد ومتى — لرسالة الرفض الواضحة عند تأكيد تثبيت هاتفي حُجز من جهاز آخر
    /// (قرار المالك ٢٥ ديسمبر: الرفض يقول من حجزه ومتى، ولا يبيع).
    /// </summary>
    public async Task<string?> OccupantInfoAsync(int tripId, int seatNumber, CancellationToken ct = default)
    {
        var ticket = await _db.Tickets.AsNoTracking()
            .Where(t => t.TripId == tripId && t.SeatNumber == seatNumber && t.Status == TicketStatus.Issued)
            .OrderByDescending(t => t.Id)
            .Select(t => new { t.PassengerName, t.IssuedAtUtc, t.TicketNumber })
            .FirstOrDefaultAsync(ct);
        if (ticket is not null)
            return $"{ticket.PassengerName} — تذكرة {ticket.TicketNumber} — {Fmt.DateTime12(ticket.IssuedAtUtc)}";

        var hold = (await ActiveAsync(tripId, ct)).FirstOrDefault(h => h.SeatNumber == seatNumber);
        if (hold is not null)
            return $"{(string.IsNullOrWhiteSpace(hold.PassengerName) ? "بدون اسم" : hold.PassengerName)} — تثبيت هاتفي — {Fmt.DateTime12(hold.CreatedAtUtc)}";
        return null;
    }

    public async Task<bool> HasActiveAsync(int tripId, int seatNumber, CancellationToken ct = default)
        => (await ActiveAsync(tripId, ct)).Any(h => h.SeatNumber == seatNumber);

    /// <summary>أرقام الكراسي المثبَّتة هاتفيًا وتثبيتها سارٍ الآن — تُستثنى من «المتاح».</summary>
    public async Task<IReadOnlyList<int>> ActiveSeatsAsync(int tripId, CancellationToken ct = default)
        => (await ActiveAsync(tripId, ct)).Select(h => h.SeatNumber).Distinct().ToList();

    public async Task<OperationResult> CreateAsync(int tripId, int seatNumber, string? name, string? phone, int minutes, Actor actor, CancellationToken ct = default, DateTime? expiresAtUtc = null)
    {
        await EnsureTableAsync(ct);
        if (minutes <= 0) minutes = DefaultMinutes;
        if (minutes < 5 || minutes > 1440) return OperationResult.Fail("مدة الحجز المؤقت بين 5 و1440 دقيقة.", "bad_minutes");
        if (seatNumber <= 0) return OperationResult.Fail("اختر رقم الكرسي.", "bad_seat");

        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult.Fail("الرحلة غير موجودة.", "not_found");
        if (trip.Status != TripStatus.Scheduled) return OperationResult.Fail("لا يمكن الحجز المؤقت على رحلة غير مجدولة.", "bad_status");
        if (seatNumber > trip.SeatCapacity) return OperationResult.Fail("رقم الكرسي أكبر من سعة الحافلة.", "bad_seat");
        if (await _db.Tickets.AnyAsync(t => t.TripId == tripId && t.SeatNumber == seatNumber && t.Status == TicketStatus.Issued, ct))
            return OperationResult.Fail("الكرسي محجوز بتذكرة سارية بالفعل.", "seat_taken");
        if (await HasActiveAsync(tripId, seatNumber, ct))
            return OperationResult.Fail("الكرسي عليه حجز مؤقت سارٍ بالفعل.", "held");

        var now = _clock.UtcNow;
        // طلب واحد لعدة مقاعد: انتهاء واحد مشترك لكل المقاعد (طلب المالك 23 ديسمبر).
        var expires = expiresAtUtc ?? now.AddMinutes(minutes);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "INSERT INTO TicketHolds (TripId, SeatNumber, PassengerName, PassengerPhone, CreatedAtUtc, ExpiresAtUtc, CreatedByUserId, Released) VALUES (@t,@s,@n,@p,@c,@e,@u,0)";
            foreach (var (k, v) in new (string, object?)[] { ("@t", tripId), ("@s", seatNumber), ("@n", (name ?? "").Trim()), ("@p", string.IsNullOrWhiteSpace(phone) ? null : phone!.Trim()), ("@c", now.ToString("yyyy-MM-ddTHH:mm:ss")), ("@e", expires.ToString("yyyy-MM-ddTHH:mm:ss")), ("@u", actor.UserId) })
            {
                var pr = cmd.CreateParameter(); pr.ParameterName = k; pr.Value = v ?? DBNull.Value; cmd.Parameters.Add(pr);
            }
            await cmd.ExecuteNonQueryAsync(ct);
        }

        _audit.Log(actor, "حجز مؤقت", "Trip", tripId.ToString(), $"الكرسي {seatNumber} حجز مؤقت {minutes} دقيقة");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> ReleaseAsync(int holdId, Actor actor, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE TicketHolds SET Released = 1 WHERE Id = @id AND Released = 0";
        var p = cmd.CreateParameter(); p.ParameterName = "@id"; p.Value = holdId; cmd.Parameters.Add(p);
        var n = await cmd.ExecuteNonQueryAsync(ct);
        if (n == 0) return OperationResult.Fail("الحجز المؤقت غير موجود أو محرَّر مسبقًا.", "not_found");
        _audit.Log(actor, "تحرير حجز مؤقت", "Hold", holdId.ToString(), "تحرير الكرسي");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }
}
