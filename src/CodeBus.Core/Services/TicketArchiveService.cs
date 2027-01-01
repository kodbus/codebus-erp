using System.Text.Json;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// أرشفة التذاكر القديمة: **نقل لا حذف**. تُنسخ التذكرة كاملة (كل حقولها) إلى جدول أرشيف مستقل
/// ثم تُزال من جدول التذاكر الحيّ، وتبقى قابلة للعرض والاسترجاع في أي وقت بنفس بياناتها.
/// كل عملية تُسجَّل في سجل التدقيق بعددها، ولا يُحذف أي سطر من الأرشيف إلا باسترجاعه إلى الحيّ.
/// </summary>
public sealed class TicketArchiveService
{
    /// <summary>سبب آخر فشل أرشفة — للسجل والتشخيص فقط، ولا يُعرض للمستخدم.</summary>
    public string? LastArchiveError { get; private set; }

    /// <summary>يسجّل السبب الحقيقي ويعيد رسالة عربية فقط للواجهة (لا نص قاعدة خام).</summary>
    private string RecordError(string arabic, Exception ex)
    {
        LastArchiveError = ex.GetBaseException().Message;
        return arabic;
    }

    private readonly Data.CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public TicketArchiveService(Data.CodeBusDbContext db, AuditService audit, IAppClock clock)
    {
        _db = db;
        _audit = audit;
        _clock = clock;
    }

    public sealed record ArchivedRow(int Id, int TripId, string TicketNumber, string PassengerName, string TripLine,
        DateTime? DepartureUtc, decimal Amount, DateTime ArchivedAtUtc, string ArchivedBy);

    public sealed record ArchiveResult(int Moved, int Remaining, int TotalBefore);

    public async Task EnsureTableAsync(CancellationToken ct = default)
        => await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS TicketArchive (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  TicketId INTEGER NOT NULL,
  TripId INTEGER NOT NULL,
  TicketNumber TEXT NOT NULL DEFAULT '',
  PassengerName TEXT NOT NULL DEFAULT '',
  TripLine TEXT NOT NULL DEFAULT '',
  DepartureAtUtc TEXT NULL,
  Amount TEXT NOT NULL DEFAULT '0',
  ArchivedAtUtc TEXT NOT NULL,
  ArchivedBy TEXT NOT NULL DEFAULT '',
  PayloadJson TEXT NOT NULL DEFAULT '');", ct);

    /// <summary>عدد التذاكر التي ستُنقل لو أُرشفت اليوم: تذاكر رحلات تحرّكت قبل سنة أو أكثر.</summary>
    public async Task<int> ArchivableCountAsync(int daysOld = 365, CancellationToken ct = default)
    {
        var cutoff = _clock.UtcNow.AddDays(-daysOld);
        return await _db.Tickets.AsNoTracking()
            .Where(t => _db.Trips.Any(tr => tr.Id == t.TripId && tr.DepartureAtUtc < cutoff))
            .CountAsync(ct);
    }

    public async Task<IReadOnlyList<ArchivedRow>> ListAsync(int take = 300, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = Data.SqlDialect.Apply("SELECT Id, TripId, TicketNumber, PassengerName, TripLine, DepartureAtUtc, Amount, ArchivedAtUtc, ArchivedBy FROM TicketArchive ORDER BY Id DESC LIMIT @n", _db.Database.IsSqlServer());
        var pn = cmd.CreateParameter(); pn.ParameterName = "@n"; pn.Value = take; cmd.Parameters.Add(pn);
        var list = new List<ArchivedRow>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            DateTime? dep = null;
            if (!r.IsDBNull(5) && DateTime.TryParse(r.GetString(5), out var d)) dep = d;
            DateTime.TryParse(r.IsDBNull(7) ? "" : r.GetString(7), out var at);
            decimal.TryParse(r.IsDBNull(6) ? "0" : r.GetString(6), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var amt);
            list.Add(new ArchivedRow(r.GetInt32(0), r.GetInt32(1), r.GetString(2), r.GetString(3), r.GetString(4), dep, amt, at, r.GetString(8)));
        }
        return list;
    }

    /// <summary>
    /// نقل التذاكر الأقدم من سنة إلى الأرشيف في معاملة واحدة: نسخ كامل (JSON) ثم إزالة من الحيّ.
    /// لا يُحذف أي سطر من الأرشيف، والاسترجاع يعيده كما كان.
    /// </summary>
    public async Task<OperationResult<ArchiveResult>> ArchiveAsync(Actor actor, int daysOld = 365, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<ArchiveResult>.Fail("أرشفة التذاكر من صلاحية المالك فقط.", "forbidden");

        await EnsureTableAsync(ct);
        var cutoff = _clock.UtcNow.AddDays(-daysOld);
        var totalBefore = await _db.Tickets.CountAsync(ct);
        var oldTripIds = await _db.Trips.AsNoTracking().Where(t => t.DepartureAtUtc < cutoff).Select(t => t.Id).ToListAsync(ct);
        if (oldTripIds.Count == 0)
            return OperationResult<ArchiveResult>.Ok(new ArchiveResult(0, totalBefore, totalBefore));

        var tickets = await _db.Tickets.Where(t => oldTripIds.Contains(t.TripId)).ToListAsync(ct);
        if (tickets.Count == 0)
            return OperationResult<ArchiveResult>.Ok(new ArchiveResult(0, totalBefore, totalBefore));

        var trips = await _db.Trips.AsNoTracking().Where(t => oldTripIds.Contains(t.Id))
            .Select(t => new { t.Id, t.LineName, t.DepartureAtUtc }).ToListAsync(ct);

        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        var moved = 0;
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            foreach (var t in tickets)
            {
                var trip = trips.FirstOrDefault(x => x.Id == t.TripId);
                var payload = JsonSerializer.Serialize(t);
                await using (var ins = conn.CreateCommand())
                {
                    ins.Transaction = tx;
                    ins.CommandText = @"INSERT INTO TicketArchive (TicketId, TripId, TicketNumber, PassengerName, TripLine, DepartureAtUtc, Amount, ArchivedAtUtc, ArchivedBy, PayloadJson)
VALUES (@tid, @trip, @num, @name, @line, @dep, @amt, @at, @by, @json)";
                    void Add(string k, object v) { var p = ins.CreateParameter(); p.ParameterName = k; p.Value = v; ins.Parameters.Add(p); }
                    Add("@tid", t.Id);
                    Add("@trip", t.TripId);
                    Add("@num", t.TicketNumber ?? "");
                    Add("@name", t.PassengerName ?? "");
                    Add("@line", trip?.LineName ?? "");
                    Add("@dep", trip is null ? (object)DBNull.Value : trip.DepartureAtUtc.ToString("O"));
                    Add("@amt", t.Price.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    Add("@at", _clock.UtcNow.ToString("O"));
                    Add("@by", actor.UserName ?? "");
                    Add("@json", payload);
                    await ins.ExecuteNonQueryAsync(ct);
                }
                await using (var del = conn.CreateCommand())
                {
                    del.Transaction = tx;
                    del.CommandText = "DELETE FROM Tickets WHERE Id = @id";
                    var pid = del.CreateParameter(); pid.ParameterName = "@id"; pid.Value = t.Id; del.Parameters.Add(pid);
                    await del.ExecuteNonQueryAsync(ct);
                }
                moved++;
            }
            await tx.CommitAsync(ct);
        }
        catch (Exception ex)
        {
            try { await tx.RollbackAsync(ct); } catch { }
            return OperationResult<ArchiveResult>.Fail(RecordError("تعذّرت الأرشفة، ولم يتغيّر شيء. البيانات كما هي.", ex), "archive_failed");
        }

        // الحذف تم بـ SQL مباشر: تُفصل الكيانات المتتبَّعة حتى لا تتعارض عند الاسترجاع في نفس السياق.
        foreach (var entry in _db.ChangeTracker.Entries<Ticket>().ToList())
            entry.State = EntityState.Detached;

        var remaining = await _db.Tickets.CountAsync(ct);
        _audit.Log(actor, "أرشفة تذاكر", "Ticket", $"{moved}",
            $"نُقلت {moved} تذكرة أقدم من {daysOld} يومًا إلى جدول الأرشيف (نقل لا حذف). قبل: {totalBefore} · الحيّ الآن: {remaining} · المؤرشف: {moved}.");
        await _db.SaveChangesAsync(ct);
        return OperationResult<ArchiveResult>.Ok(new ArchiveResult(moved, remaining, totalBefore));
    }

    /// <summary>إرجاع تذكرة مؤرشفة إلى الحيّ بنفس بياناتها، وحذف سطرها من الأرشيف بعد النجاح.</summary>
    public async Task<OperationResult<string>> RestoreAsync(Actor actor, int archiveId, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<string>.Fail("استرجاع التذكرة من صلاحية المالك فقط.", "forbidden");
        await EnsureTableAsync(ct);

        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        string? payload = null; string number = "";
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT PayloadJson, TicketNumber FROM TicketArchive WHERE Id = @id";
            var p = cmd.CreateParameter(); p.ParameterName = "@id"; p.Value = archiveId; cmd.Parameters.Add(p);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct)) { payload = r.IsDBNull(0) ? null : r.GetString(0); number = r.IsDBNull(1) ? "" : r.GetString(1); }
        }
        if (string.IsNullOrWhiteSpace(payload)) return OperationResult<string>.Fail("التذكرة المؤرشفة غير موجودة.", "not_found");

        Ticket? ticket;
        try { ticket = JsonSerializer.Deserialize<Ticket>(payload!); }
        catch (Exception ex) { return OperationResult<string>.Fail(RecordError("بيانات التذكرة المؤرشفة غير صالحة، فلا يمكن إرجاعها.", ex), "bad_payload"); }
        if (ticket is null) return OperationResult<string>.Fail("بيانات التذكرة المؤرشفة غير صالحة.", "bad_payload");

        // نفس الرحلة موجودة؟ إن لم تكن، لا يمكن إرجاع التذكرة بلا رحلة.
        var tripExists = await _db.Trips.AsNoTracking().AnyAsync(t => t.Id == ticket.TripId, ct);
        if (!tripExists) return OperationResult<string>.Fail("رحلة التذكرة لم تعد موجودة، فلا يمكن إرجاعها.", "trip_missing");

        var duplicate = await _db.Tickets.AsNoTracking().AnyAsync(t => t.Id == ticket.Id || t.TicketNumber == ticket.TicketNumber, ct);
        if (duplicate) return OperationResult<string>.Fail("توجد تذكرة حيّة بنفس الرقم بالفعل.", "duplicate");

        // كيان قديم متتبَّع بنفس المعرّف يُفصل قبل الإضافة.
        var ghost = _db.ChangeTracker.Entries<Ticket>().FirstOrDefault(e => e.Entity.Id == ticket.Id);
        if (ghost is not null) ghost.State = EntityState.Detached;

        ticket.Trip = null;
        _db.Tickets.Add(ticket);
        await _db.SaveChangesAsync(ct);

        await using (var del = conn.CreateCommand())
        {
            del.CommandText = "DELETE FROM TicketArchive WHERE Id = @id";
            var p = del.CreateParameter(); p.ParameterName = "@id"; p.Value = archiveId; del.Parameters.Add(p);
            await del.ExecuteNonQueryAsync(ct);
        }
        _audit.Log(actor, "استرجاع تذكرة مؤرشفة", "Ticket", number, $"أُعيدت التذكرة {number} من الأرشيف إلى الحيّ بنفس بياناتها.");
        await _db.SaveChangesAsync(ct);
        return OperationResult<string>.Ok($"أُعيدت التذكرة {number} إلى الحيّ.");
    }
}
