using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// وردية المكتب: تُفتح بفكة (نقد بداية)، وتُقفل بمبلغ مُسلَّم.
/// الفرق النقدي يُحسب تلقائيًا ولا يُقبل إقفال بفرق بلا سبب مكتوب.
/// </summary>
public sealed class ShiftService
{
    private readonly Data.CodeBusDbContext _db;
    private readonly TreasuryService _treasury;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public ShiftService(Data.CodeBusDbContext db, TreasuryService treasury, AuditService audit, IAppClock clock)
    {
        _db = db; _treasury = treasury; _audit = audit; _clock = clock;
    }

    public sealed record Shift(int Id, int OfficeId, string OfficeName, string UserName, DateTime OpenedAtUtc,
        decimal OpeningFloat, DateTime? ClosedAtUtc, decimal? DeclaredCash, decimal? ExpectedCash, decimal? Difference, string? Reason, bool IsOpen,
        string? ClosedBy = null, string? ReceivedBy = null, string? Notes = null,
        DateTime? VoidedAtUtc = null, string? VoidReason = null, string? VoidBy = null)
    {
        public bool IsVoid => VoidedAtUtc is not null;
    }

    public async Task EnsureTableAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(
            "CREATE TABLE IF NOT EXISTS Shifts (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, OfficeId INTEGER NOT NULL, UserId INTEGER NOT NULL, OpenedAtUtc TEXT NOT NULL, OpeningFloat TEXT NOT NULL, ClosedAtUtc TEXT NULL, DeclaredCash TEXT NULL, ExpectedCash TEXT NULL, Difference TEXT NULL, Reason TEXT NULL, IsOpen INTEGER NOT NULL DEFAULT 1, ClosedBy TEXT NULL, ReceivedBy TEXT NULL, Notes TEXT NULL, VoidedAtUtc TEXT NULL, VoidReason TEXT NULL, VoidBy TEXT NULL);", ct);
        // أمر المالك ٢٥ ديسمبر (251968789): تسليم الوردية — مبلغ مسلَّم يُعرض على الوردية التالية ويُستلم بزر واحد.
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ShiftHandovers (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  Number TEXT NOT NULL DEFAULT '',
  OfficeId INTEGER NOT NULL,
  FromShiftId INTEGER NOT NULL,
  FromUserName TEXT NULL,
  Amount TEXT NOT NULL DEFAULT '0',
  OfferedAtUtc TEXT NOT NULL,
  ToShiftId INTEGER NULL,
  ReceivedByUserId INTEGER NULL,
  ReceivedByUserName TEXT NULL,
  ReceivedAtUtc TEXT NULL,
  ReceivedSignatureName TEXT NULL,
  ReceivedSignatureAtUtc TEXT NULL,
  ReceivedDevice TEXT NULL,
  Status TEXT NOT NULL DEFAULT 'offered',
  Note TEXT NULL);", ct);

        // ترقية آمنة لقاعدة قائمة: من أقفل، ومن استلم النقدية، والملاحظات، وسجل الإلغاء (لا حذف لسجل وردية).
        foreach (var col in new[]
                 {
                     "ALTER TABLE Shifts ADD COLUMN ClosedBy TEXT NULL;",
                     "ALTER TABLE Shifts ADD COLUMN ReceivedBy TEXT NULL;",
                     "ALTER TABLE Shifts ADD COLUMN Notes TEXT NULL;",
                     "ALTER TABLE Shifts ADD COLUMN VoidedAtUtc TEXT NULL;",
                     "ALTER TABLE Shifts ADD COLUMN VoidReason TEXT NULL;",
                     "ALTER TABLE Shifts ADD COLUMN VoidBy TEXT NULL;",
                     // أمر المالك ٢٥ ديسمبر: صورة إيصال الإيداع مع تسليم الوردية.
                     "ALTER TABLE Shifts ADD COLUMN DepositPhoto TEXT NULL;",
                     "ALTER TABLE Shifts ADD COLUMN DepositNote TEXT NULL;",
                     // بند ١١: توقيع المستلم المكتوب (اسم + وقت + جهاز) على تسليم الوردية.
                     "ALTER TABLE ShiftHandovers ADD COLUMN ReceivedSignatureName TEXT NULL;",
                     "ALTER TABLE ShiftHandovers ADD COLUMN ReceivedSignatureAtUtc TEXT NULL;",
                     "ALTER TABLE ShiftHandovers ADD COLUMN ReceivedDevice TEXT NULL;"
                 })
        {
            try { await _db.Database.ExecuteSqlRawAsync(col, ct); } catch { }
        }
    }

    /// <summary>اسم صاحب الحركة كما يظهر في السجل: الاسم الكامل من المستخدمين، وإلا اسم الدخول.</summary>
    private async Task<string> ActorNameAsync(Actor actor, CancellationToken ct)
    {
        var full = await _db.Users.AsNoTracking().Where(u => u.Id == actor.UserId)
            .Select(u => u.FullName).FirstOrDefaultAsync(ct);
        return string.IsNullOrWhiteSpace(full) ? actor.UserName : full!;
    }

    private static DateTime Parse(string s) => DateTime.TryParse(s, out var d) ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : DateTime.UtcNow;

    public async Task<Shift?> CurrentAsync(int officeId, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = Data.SqlDialect.Apply(@"SELECT s.Id, s.OfficeId, o.Name, u.FullName, s.OpenedAtUtc, s.OpeningFloat, s.ClosedAtUtc, s.DeclaredCash, s.ExpectedCash, s.Difference, s.Reason, s.IsOpen, s.ClosedBy, s.ReceivedBy, s.Notes, s.VoidedAtUtc, s.VoidReason, s.VoidBy
                            FROM Shifts s JOIN Offices o ON o.Id = s.OfficeId JOIN Users u ON u.Id = s.UserId
                            WHERE s.OfficeId = @o AND s.IsOpen = 1 ORDER BY s.Id DESC LIMIT 1", _db.Database.IsSqlServer());
        var p = cmd.CreateParameter(); p.ParameterName = "@o"; p.Value = officeId; cmd.Parameters.Add(p);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new Shift(r.GetInt32(0), r.GetInt32(1), r.GetString(2), r.GetString(3), Parse(r.GetString(4)),
            decimal.TryParse(r.GetString(5), out var f) ? f : 0m,
            r.IsDBNull(6) ? null : Parse(r.GetString(6)),
            r.IsDBNull(7) ? null : (decimal.TryParse(r.GetString(7), out var dc) ? dc : null),
            r.IsDBNull(8) ? null : (decimal.TryParse(r.GetString(8), out var ec) ? ec : null),
            r.IsDBNull(9) ? null : (decimal.TryParse(r.GetString(9), out var df) ? df : null),
            r.IsDBNull(10) ? null : r.GetString(10), r.GetInt32(11) == 1,
            r.IsDBNull(12) ? null : r.GetString(12), r.IsDBNull(13) ? null : r.GetString(13), r.IsDBNull(14) ? null : r.GetString(14),
            r.IsDBNull(15) ? null : Parse(r.GetString(15)), r.IsDBNull(16) ? null : r.GetString(16), r.IsDBNull(17) ? null : r.GetString(17));
    }

    /// <summary>وردية واحدة بالمعرّف (لكشف الطباعة).</summary>
    public async Task<Shift?> FindAsync(int id, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = Data.SqlDialect.Apply(@"SELECT s.Id, s.OfficeId, o.Name, u.FullName, s.OpenedAtUtc, s.OpeningFloat, s.ClosedAtUtc, s.DeclaredCash, s.ExpectedCash, s.Difference, s.Reason, s.IsOpen, s.ClosedBy, s.ReceivedBy, s.Notes, s.VoidedAtUtc, s.VoidReason, s.VoidBy
                            FROM Shifts s JOIN Offices o ON o.Id = s.OfficeId JOIN Users u ON u.Id = s.UserId
                            WHERE s.Id = @id LIMIT 1", _db.Database.IsSqlServer());
        var p = cmd.CreateParameter(); p.ParameterName = "@id"; p.Value = id; cmd.Parameters.Add(p);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new Shift(r.GetInt32(0), r.GetInt32(1), r.GetString(2), r.GetString(3), Parse(r.GetString(4)),
            decimal.TryParse(r.GetString(5), out var f) ? f : 0m,
            r.IsDBNull(6) ? null : Parse(r.GetString(6)),
            r.IsDBNull(7) ? null : (decimal.TryParse(r.GetString(7), out var dc) ? dc : null),
            r.IsDBNull(8) ? null : (decimal.TryParse(r.GetString(8), out var ec) ? ec : null),
            r.IsDBNull(9) ? null : (decimal.TryParse(r.GetString(9), out var df) ? df : null),
            r.IsDBNull(10) ? null : r.GetString(10), r.GetInt32(11) == 1,
            r.IsDBNull(12) ? null : r.GetString(12), r.IsDBNull(13) ? null : r.GetString(13), r.IsDBNull(14) ? null : r.GetString(14),
            r.IsDBNull(15) ? null : Parse(r.GetString(15)), r.IsDBNull(16) ? null : r.GetString(16), r.IsDBNull(17) ? null : r.GetString(17));
    }

    /// <summary>سجل الورديات المقفلة للمكتب — القديمة: SH.list.</summary>
    public async Task<IReadOnlyList<Shift>> HistoryAsync(int officeId, int limit = 30, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = Data.SqlDialect.Apply(@"SELECT s.Id, s.OfficeId, o.Name, u.FullName, s.OpenedAtUtc, s.OpeningFloat, s.ClosedAtUtc, s.DeclaredCash, s.ExpectedCash, s.Difference, s.Reason, s.IsOpen, s.ClosedBy, s.ReceivedBy, s.Notes, s.VoidedAtUtc, s.VoidReason, s.VoidBy
                            FROM Shifts s JOIN Offices o ON o.Id = s.OfficeId JOIN Users u ON u.Id = s.UserId
                            WHERE s.OfficeId = @o AND s.IsOpen = 0 ORDER BY s.Id DESC LIMIT " + Math.Clamp(limit, 1, 200), _db.Database.IsSqlServer());
        var p = cmd.CreateParameter(); p.ParameterName = "@o"; p.Value = officeId; cmd.Parameters.Add(p);
        var list = new List<Shift>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new Shift(r.GetInt32(0), r.GetInt32(1), r.GetString(2), r.GetString(3), Parse(r.GetString(4)),
                decimal.TryParse(r.GetString(5), out var f) ? f : 0m,
                r.IsDBNull(6) ? null : Parse(r.GetString(6)),
                r.IsDBNull(7) ? null : (decimal.TryParse(r.GetString(7), out var dc) ? dc : null),
                r.IsDBNull(8) ? null : (decimal.TryParse(r.GetString(8), out var ec) ? ec : null),
                r.IsDBNull(9) ? null : (decimal.TryParse(r.GetString(9), out var df) ? df : null),
                r.IsDBNull(10) ? null : r.GetString(10), r.GetInt32(11) == 1,
                r.IsDBNull(12) ? null : r.GetString(12), r.IsDBNull(13) ? null : r.GetString(13), r.IsDBNull(14) ? null : r.GetString(14),
                r.IsDBNull(15) ? null : Parse(r.GetString(15)), r.IsDBNull(16) ? null : r.GetString(16), r.IsDBNull(17) ? null : r.GetString(17)));
        }
        return list;
    }

    /// <summary>حركة نقدية داخل الوردية: الداخل والخارج ومنها المصروفات وصافي الوردية.</summary>
    public async Task<(int ExpenseCount, decimal Expenses, decimal In, decimal Out, decimal Net,
        decimal ReceivedFromOffices, decimal ReceivedFromEmployees)> ShiftMoneyAsync(
        int officeId, DateTime sinceUtc, decimal openingFloat, CancellationToken ct = default)
    {
        var moves = await _db.TreasuryTransactions.AsNoTracking()
            .Where(t => t.OfficeId == officeId && t.OccurredAtUtc >= sinceUtc).ToListAsync(ct);
        var inSum = moves.Where(m => m.Direction == LedgerDirection.In).Sum(m => m.Amount);
        var outSum = moves.Where(m => m.Direction == LedgerDirection.Out).Sum(m => m.Amount);
        var exp = moves.Where(m => m.Direction == LedgerDirection.Out && (m.Category ?? "").StartsWith("مصروف")).ToList();
        var expenses = exp.Sum(e => e.Amount);
        // مال مستلم يدخل نقدية الوردية (قرار المالك ٢٥ ديسمبر): يُفصَّل سطرًا مستقلًا داخل «المتوقع»
        // حتى تُقفل الوردية على نقدها — وهو محسوب أصلًا في «الداخل»، فالتفصيل للعرض لا للحساب.
        var fromOffices = moves.Where(m => m.Direction == LedgerDirection.In
            && (m.Category ?? "") == "تحويل بين الخزائن").Sum(m => m.Amount);
        var fromEmployees = moves.Where(m => m.Direction == LedgerDirection.In
            && (m.Category ?? "") == EmployeeTreasuryService.EmployeeTransferCategory).Sum(m => m.Amount);
        var net = decimal.Round(openingFloat + inSum - outSum, 2);
        return (exp.Count, expenses, inSum, outSum, net, decimal.Round(fromOffices, 2), decimal.Round(fromEmployees, 2));
    }

    /// <summary>آخر وردية مقفلة لنفس الحساب قبل وقت معيّن — سطر «آخر وردية» في الكشف المطبوع.</summary>
    public async Task<Shift?> LastClosedForUserAsync(int userId, DateTime beforeUtc, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        int? id = null;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = Data.SqlDialect.Apply("SELECT Id FROM Shifts WHERE UserId=@u AND IsOpen=0 AND ClosedAtUtc IS NOT NULL AND ClosedAtUtc < @t ORDER BY ClosedAtUtc DESC LIMIT 1", _db.Database.IsSqlServer());
            foreach (var (k, v) in new (string, object)[] { ("@u", userId), ("@t", beforeUtc.ToString("yyyy-MM-ddTHH:mm:ss")) })
            { var pr = cmd.CreateParameter(); pr.ParameterName = k; pr.Value = v; cmd.Parameters.Add(pr); }
            var got = await cmd.ExecuteScalarAsync(ct);
            if (got is not null && got is not DBNull) id = Convert.ToInt32(got);
        }
        return id is int shiftId ? await FindAsync(shiftId, ct) : null;
    }

    public async Task<OperationResult> OpenAsync(int officeId, decimal openingFloat, Actor actor, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult.Fail("فتح الوردية من صلاحية المالك أو المحاسب.", "forbidden");
        if (openingFloat < 0) return OperationResult.Fail("الفكة لا تكون سالبة.", "invalid_float");
        if (await CurrentAsync(officeId, ct) is not null)
            return OperationResult.Fail("هناك وردية مفتوحة لهذا المكتب، أقفلها أولًا.", "already_open");
        if (!await _db.Offices.AnyAsync(o => o.Id == officeId, ct))
            return OperationResult.Fail("المكتب غير موجود.", "office_not_found");

        var now = _clock.UtcNow;
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "INSERT INTO Shifts (OfficeId, UserId, OpenedAtUtc, OpeningFloat, IsOpen) VALUES (@o,@u,@t,@f,1)";
            foreach (var (k, v) in new (string, object)[] { ("@o", officeId), ("@u", actor.UserId), ("@t", now.ToString("yyyy-MM-ddTHH:mm:ss")), ("@f", decimal.Round(openingFloat, 2).ToString("0.00")) })
            { var pr = cmd.CreateParameter(); pr.ParameterName = k; pr.Value = v; cmd.Parameters.Add(pr); }
            await cmd.ExecuteNonQueryAsync(ct);
        }

        _audit.Log(actor, "فتح وردية", "Shift", officeId.ToString(), $"فكة {Fmt.Money(openingFloat)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>إقفال الوردية: يحسب المتوقع من الفكة + حركات المكتب منذ الفتح، ويرفض فرقًا بلا سبب.</summary>
    /// <summary>
    /// تنبيه الفرق قبل التقفيل (طلب المالك ٢٧ ديسمبر): يقيّد إشعارًا لمكتب الوردية
    /// «بعد X دقيقة تقفل الوردية — راجعوا حركاتكم وسلّموا النقدية». لا يمسّ أي رصيد ولا يقفل شيئًا.
    /// </summary>
    public async Task<OperationResult> NotifyClosingSoonAsync(int officeId, int minutes, Actor actor, CancellationToken ct = default)
    {
        var office = await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == officeId, ct);
        if (office is null) return OperationResult.Fail("المكتب غير موجود.", "not_found");
        if (!actor.CanAccessOffice(officeId)) return OperationResult.Fail("هذا المكتب ليس من نطاقك.", "forbidden");
        var shift = await CurrentAsync(officeId, ct);
        if (shift is null || !shift.IsOpen) return OperationResult.Fail("لا وردية مفتوحة في هذا المكتب الآن.", "no_shift");
        var m = minutes <= 0 ? 15 : Math.Min(minutes, 240);
        var title = $"تقفيل وردية {office.Name} بعد {m} دقيقة";
        var detail = $"تنبيه للفريق: بعد {m} دقيقة تُقفل وردية {office.Name} (فتحها {shift.UserName}). " +
                     "راجعوا حركاتكم النقدية وسلّموا العهدة قبل التقفيل.";
        await new NotificationService(_db, _clock).RaiseAsync("shift_close", title, detail, officeId, ct);
        _audit.Log(actor, "تنبيه قبل التقفيل", "Shift", shift.Id.ToString(), $"{office.Name} — بعد {m} دقيقة");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult<decimal>> CloseAsync(int officeId, decimal declaredCash, string? reason, string? receivedBy, string? notes, Actor actor, CancellationToken ct = default,
        string? depositPhoto = null, string? depositNote = null)
    {
        var shift = await CurrentAsync(officeId, ct);
        if (shift is null) return OperationResult<decimal>.Fail("لا توجد وردية مفتوحة لهذا المكتب.", "no_open_shift");
        if (declaredCash < 0) return OperationResult<decimal>.Fail("المبلغ المُسلَّم لا يكون سالبًا.", "invalid_amount");

        var movements = await _db.TreasuryTransactions.AsNoTracking()
            .Where(t => t.OfficeId == officeId && t.OccurredAtUtc >= shift.OpenedAtUtc).ToListAsync(ct);
        var expected = shift.OpeningFloat
                       + movements.Where(m => m.Direction == LedgerDirection.In).Sum(m => m.Amount)
                       - movements.Where(m => m.Direction == LedgerDirection.Out).Sum(m => m.Amount);
        expected = decimal.Round(expected, 2);
        var difference = decimal.Round(declaredCash - expected, 2);
        var why = (reason ?? string.Empty).Trim();
        if (difference != 0 && why.Length < 3)
            return OperationResult<decimal>.Fail($"الفرق النقدي {Fmt.Money(difference)} يحتاج سببًا مكتوبًا قبل الإقفال.", "reason_required");

        var now = _clock.UtcNow;
        var who = (receivedBy ?? string.Empty).Trim();
        var note = (notes ?? string.Empty).Trim();
        var closerName = await ActorNameAsync(actor, ct);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE Shifts SET ClosedAtUtc=@c, DeclaredCash=@d, ExpectedCash=@e, Difference=@f, Reason=@r, IsOpen=0, ClosedBy=@cb, ReceivedBy=@rb, Notes=@nt, DepositPhoto=@dp, DepositNote=@dn WHERE Id=@id";
            foreach (var (k, v) in new (string, object?)[] { ("@c", now.ToString("yyyy-MM-ddTHH:mm:ss")), ("@d", declaredCash.ToString("0.00")), ("@e", expected.ToString("0.00")), ("@f", difference.ToString("0.00")), ("@r", why.Length == 0 ? null : why), ("@cb", closerName), ("@rb", who.Length == 0 ? null : who), ("@nt", note.Length == 0 ? null : note), ("@dp", string.IsNullOrWhiteSpace(depositPhoto) ? null : depositPhoto), ("@dn", string.IsNullOrWhiteSpace(depositNote) ? null : depositNote!.Trim()), ("@id", shift.Id) })
            { var pr = cmd.CreateParameter(); pr.ParameterName = k; pr.Value = v ?? DBNull.Value; cmd.Parameters.Add(pr); }
            await cmd.ExecuteNonQueryAsync(ct);
        }

        // أمر المالك ٢٥ ديسمبر: المبلغ المسلَّم يصبح عرضًا لوردية تالية في نفس المكتب.
        if (declaredCash > 0)
            await OfferHandoverAsync(officeId, shift.Id, closerName, declaredCash, actor, ct);

        if (!string.IsNullOrWhiteSpace(depositPhoto))
            _audit.Log(actor, "إيصال إيداع مرفق", "Shift", shift.Id.ToString(), $"صورة إيصال الإيداع: {depositPhoto}");

        _audit.Log(actor, "إقفال وردية", "Shift", shift.Id.ToString(),
            $"متوقع {Fmt.Money(expected)} · مُسلَّم {Fmt.Money(declaredCash)} · فرق {Fmt.Money(difference)}"
            + (who.Length > 0 ? $" · استلمها: {who}" : "") + (why.Length > 0 ? $" · السبب: {why}" : ""));
        await _db.SaveChangesAsync(ct);
        return OperationResult<decimal>.Ok(difference);
    }

    /// <summary>اسم ملف صورة إيصال الإيداع لهذه الوردية (أمر المالك ٢٥ ديسمبر)، أو null.</summary>
    public async Task<string?> DepositPhotoAsync(int shiftId, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT DepositPhoto FROM Shifts WHERE Id=@id";
        var pr = cmd.CreateParameter(); pr.ParameterName = "@id"; pr.Value = shiftId; cmd.Parameters.Add(pr);
        var v = await cmd.ExecuteScalarAsync(ct);
        return v is string s2 && s2.Length > 0 ? s2 : null;
    }

    public sealed record Handover(int Id, string Number, int OfficeId, int FromShiftId, string FromUserName,
        decimal Amount, DateTime OfferedAtUtc, int? ToShiftId, string? ReceivedByUserName, DateTime? ReceivedAtUtc, string Status,
        string? SignatureName = null, DateTime? SignatureAtUtc = null, string? SignatureDevice = null);

    private static Handover ReadHandover(System.Data.Common.DbDataReader r) => new(
        Convert.ToInt32(r["Id"]), r["Number"] as string ?? "", Convert.ToInt32(r["OfficeId"]),
        Convert.ToInt32(r["FromShiftId"]), r["FromUserName"] as string ?? "",
        decimal.TryParse(r["Amount"] as string, out var a) ? a : 0m,
        Parse(r["OfferedAtUtc"] as string ?? ""),
        r["ToShiftId"] is DBNull or null ? null : Convert.ToInt32(r["ToShiftId"]),
        r["ReceivedByUserName"] as string,
        r["ReceivedAtUtc"] is DBNull or null ? null : Parse(r["ReceivedAtUtc"] as string ?? ""),
        r["Status"] as string ?? "offered",
        Has(r, "ReceivedSignatureName") ? r["ReceivedSignatureName"] as string : null,
        Has(r, "ReceivedSignatureAtUtc") && r["ReceivedSignatureAtUtc"] is not (DBNull or null) ? Parse(r["ReceivedSignatureAtUtc"] as string ?? "") : null,
        Has(r, "ReceivedDevice") ? r["ReceivedDevice"] as string : null);

    private static bool Has(System.Data.Common.DbDataReader r, string column)
    {
        for (var i = 0; i < r.FieldCount; i++) if (string.Equals(r.GetName(i), column, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>المبلغ المسلَّم من آخر وردية مُقفلة ولم يُستلم بعد — يعرضه للوردية التالية.</summary>
    public async Task<Handover?> PendingHandoverAsync(int officeId, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = Data.SqlDialect.Apply("SELECT * FROM ShiftHandovers WHERE OfficeId=@o AND Status='offered' ORDER BY Id DESC LIMIT 1", _db.Database.IsSqlServer());
        var pr = cmd.CreateParameter(); pr.ParameterName = "@o"; pr.Value = officeId; cmd.Parameters.Add(pr);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadHandover(r) : null;
    }

    public async Task<IReadOnlyList<Handover>> HandoversForShiftAsync(int shiftId, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM ShiftHandovers WHERE FromShiftId=@s OR ToShiftId=@s ORDER BY Id";
        var pr = cmd.CreateParameter(); pr.ParameterName = "@s"; pr.Value = shiftId; cmd.Parameters.Add(pr);
        var list = new List<Handover>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(ReadHandover(r));
        return list;
    }

    private async Task<string> NextHandoverNumberAsync(CancellationToken ct)
    {
        var prefix = $"HND-{Fmt.ToCairo(_clock.UtcNow).Year}-";
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM ShiftHandovers WHERE Number LIKE @p";
        var pr = cmd.CreateParameter(); pr.ParameterName = "@p"; pr.Value = prefix + "%"; cmd.Parameters.Add(pr);
        var n = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct) ?? 0);
        return prefix + (n + 1).ToString("0000");
    }

    /// <summary>عرض المبلغ المسلَّم على الوردية التالية في نفس المكتب + تنبيه للمالك والمدير.</summary>
    public async Task<OperationResult<Handover>> OfferHandoverAsync(int officeId, int shiftId, string fromUserName,
        decimal amount, Actor actor, CancellationToken ct = default)
    {
        if (amount <= 0) return OperationResult<Handover>.Fail("لا تسليم بمبلغ صفر.", "invalid_amount");
        var number = await NextHandoverNumberAsync(ct);
        var now = _clock.UtcNow;
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"INSERT INTO ShiftHandovers (Number,OfficeId,FromShiftId,FromUserName,Amount,OfferedAtUtc,Status)
VALUES (@n,@o,@s,@u,@a,@t,'offered')";
            foreach (var (k, v) in new (string, object)[] { ("@n", number), ("@o", officeId), ("@s", shiftId), ("@u", fromUserName), ("@a", amount.ToString("0.00")), ("@t", now.ToString("yyyy-MM-ddTHH:mm:ss")) })
            { var p2 = cmd.CreateParameter(); p2.ParameterName = k; p2.Value = v; cmd.Parameters.Add(p2); }
            await cmd.ExecuteNonQueryAsync(ct);
        }
        var officeName = await _db.Offices.AsNoTracking().Where(o => o.Id == officeId).Select(o => o.Name).FirstOrDefaultAsync(ct) ?? "مكتب";
        _audit.Log(actor, "تسليم وردية", "Shift", shiftId.ToString(), $"تسليم رقم {number} — {Fmt.Money(amount)} إلى وردية تالية في {officeName}");

        // تنبيه للمالك والمدير: المبلغ معلّق حتى يستلمه أحد.
        var notif = new UserNotificationService(_db, _clock);
        var managers = await _db.Users.AsNoTracking()
            .Where(u => u.IsActive && (u.Role == Role.Owner || u.Role == Role.Manager))
            .Select(u => u.Id).ToListAsync(ct);
        foreach (var uid in managers)
            await notif.AddAsync(uid, "shift_handover", "تسليم وردية معلّق",
                $"تسليم رقم {number}: {Fmt.Money(amount)} من وردية {fromUserName} في {officeName} — لم يُستلم بعد.", "Shift", shiftId.ToString(), ct);

        await _db.SaveChangesAsync(ct);
        var pending = await PendingHandoverAsync(officeId, ct);
        return pending is null
            ? OperationResult<Handover>.Fail("تعذّر إنشاء التسليم.", "not_found")
            : OperationResult<Handover>.Ok(pending);
    }

    /// <summary>استلام الوردية التالية لمبلغ التسليم: يصبح فكة افتتاحها، ومرة واحدة فقط.</summary>
    /// <summary>
    /// بند ١١ (قرار المالك ٢٦ ديسمبر): توقيع المستلم = اسم مكتوب بخط يده + الوقت + الجهاز.
    /// الاسم لا يُقبل فارغًا ولا مسافات، ولا يُعدَّل بعد الاستلام — التصحيح بقيد عكسي مسجَّل.
    /// </summary>
    public async Task<OperationResult<decimal>> ReceiveHandoverAsync(int handoverId, Actor actor, string? signatureName,
        string? device, CancellationToken ct = default)
    {
        var signed = (signatureName ?? string.Empty).Trim();
        if (signed.Length < 3)
            return OperationResult<decimal>.Fail("اكتب اسم المستلم بخط يده قبل الاستلام (٣ أحرف على الأقل).", "signature_required");
        if (signed.Length > 120)
            return OperationResult<decimal>.Fail("اسم المستلم طويل جدًا (الحد ١٢٠ حرفًا).", "signature_too_long");

        await EnsureTableAsync(ct);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        int officeId; string status;
        await using (var cmd0 = conn.CreateCommand())
        {
            cmd0.CommandText = "SELECT OfficeId,Status FROM ShiftHandovers WHERE Id=@id";
            var p0 = cmd0.CreateParameter(); p0.ParameterName = "@id"; p0.Value = handoverId; cmd0.Parameters.Add(p0);
            await using var r0 = await cmd0.ExecuteReaderAsync(ct);
            if (!await r0.ReadAsync(ct)) return OperationResult<decimal>.Fail("التسليم غير موجود.", "not_found");
            officeId = Convert.ToInt32(r0["OfficeId"]);
            status = r0["Status"] as string ?? "offered";
        }
        if (status == "received")
            return OperationResult<decimal>.Fail("هذا التسليم مُستلَم باسم موقّع بالفعل — لا يُعدَّل التوقيع ولا يُستلم مرتين.", "already_received");

        var result = await ReceiveHandoverAsync(handoverId, actor, ct);
        if (!result.Succeeded) return result;

        var now = _clock.UtcNow;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE ShiftHandovers SET ReceivedSignatureName=@sn, ReceivedSignatureAtUtc=@st, ReceivedDevice=@sd WHERE Id=@id AND ReceivedSignatureName IS NULL";
            foreach (var (k, v) in new (string, object)[] { ("@sn", signed), ("@st", now.ToString("yyyy-MM-ddTHH:mm:ss")), ("@sd", (device ?? "").Length > 400 ? (device![..400]) : (device ?? "")), ("@id", handoverId) })
            { var pr = cmd.CreateParameter(); pr.ParameterName = k; pr.Value = v; cmd.Parameters.Add(pr); }
            await cmd.ExecuteNonQueryAsync(ct);
        }
        _audit.Log(actor, "استلام تسليم بتوقيع مكتوب", "ShiftHandover", handoverId.ToString(),
            $"المستلم كتب اسمه: «{signed}» · المبلغ {Fmt.Money(result.Value)} · الجهاز {(device ?? "").Split('|')[0].Trim()}");
        await _db.SaveChangesAsync(ct);
        return result;
    }

    public async Task<OperationResult<decimal>> ReceiveHandoverAsync(int handoverId, Actor actor, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<decimal>.Fail("استلام الوردية من صلاحية من يفتح ويقفل الوردية.", "forbidden");
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);

        int officeId; int fromShiftId; decimal amount; string number; string status;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT OfficeId,FromShiftId,Amount,Number,Status FROM ShiftHandovers WHERE Id=@id";
            var pr = cmd.CreateParameter(); pr.ParameterName = "@id"; pr.Value = handoverId; cmd.Parameters.Add(pr);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return OperationResult<decimal>.Fail("التسليم غير موجود.", "not_found");
            officeId = Convert.ToInt32(r["OfficeId"]);
            fromShiftId = Convert.ToInt32(r["FromShiftId"]);
            amount = decimal.TryParse(r["Amount"] as string, out var a) ? a : 0m;
            number = r["Number"] as string ?? "";
            status = r["Status"] as string ?? "offered";
        }
        if (!actor.CanAccessOffice(officeId))
            return OperationResult<decimal>.Fail("هذا التسليم يخص مكتبًا آخر.", "forbidden_office");
        if (status != "offered")
            return OperationResult<decimal>.Fail("هذا التسليم مُستلَم بالفعل — لا استلام مرتين.", "already_received");
        var open = await CurrentAsync(officeId, ct);
        if (open is null)
            return OperationResult<decimal>.Fail("افتح وردية هذا المكتب أولًا ثم استلم المبلغ.", "no_open_shift");

        var now = _clock.UtcNow;
        var who = await ActorNameAsync(actor, ct);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE ShiftHandovers SET Status='received', ToShiftId=@to, ReceivedByUserId=@uid, ReceivedByUserName=@n, ReceivedAtUtc=@t WHERE Id=@id AND Status='offered'";
            foreach (var (k, v) in new (string, object)[] { ("@to", open.Id), ("@uid", actor.UserId), ("@n", who), ("@t", now.ToString("yyyy-MM-ddTHH:mm:ss")), ("@id", handoverId) })
            { var p2 = cmd.CreateParameter(); p2.ParameterName = k; p2.Value = v; cmd.Parameters.Add(p2); }
            var affected = await cmd.ExecuteNonQueryAsync(ct);
            if (affected == 0) return OperationResult<decimal>.Fail("هذا التسليم مُستلَم بالفعل — لا استلام مرتين.", "already_received");
        }
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE Shifts SET OpeningFloat=@f WHERE Id=@id";
            var f = decimal.Round(open.OpeningFloat + amount, 2);
            foreach (var (k, v) in new (string, object)[] { ("@f", f.ToString("0.00")), ("@id", open.Id) })
            { var p2 = cmd.CreateParameter(); p2.ParameterName = k; p2.Value = v; cmd.Parameters.Add(p2); }
            await cmd.ExecuteNonQueryAsync(ct);
        }

        _audit.Log(actor, "استلام تسليم وردية", "Shift", open.Id.ToString(),
            $"تسليم رقم {number} — {Fmt.Money(amount)} من وردية {fromShiftId} إلى وردية {open.Id} — صار فكة افتتاحها");
        await _db.SaveChangesAsync(ct);
        return OperationResult<decimal>.Ok(amount);
    }

    /// <summary>
    /// إلغاء سجل وردية بقيد عكسي على السجل نفسه: لا يُحذف أي سطر، ويُحفظ من ألغاه وسببه ووقته،
    /// ويُستبعد السجل من أرقام الورديات ومن الطباعة كسجل ملغى. (إقفال الوردية لا يُرحّل قيد يومية،
    /// فالإلغاء هنا إلغاء سجل لا عكس قيد — والقيد العكسي المالي يبقى لحركات الخزينة نفسها.)
    /// </summary>
    public async Task<OperationResult> VoidAsync(int shiftId, string? reason, Actor actor, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult.Fail("إلغاء سجل وردية من صلاحية المالك فقط.", "forbidden");
        var shift = await FindAsync(shiftId, ct);
        if (shift is null) return OperationResult.Fail("سجل الوردية غير موجود.", "not_found");
        if (shift.IsOpen) return OperationResult.Fail("لا يُلغى سجل وردية مفتوحة — أقفلها أولًا.", "shift_open");
        if (shift.IsVoid) return OperationResult.Fail("هذا السجل ملغى بالفعل.", "already_void");
        var why = (reason ?? string.Empty).Trim();
        if (why.Length < 3) return OperationResult.Fail("سبب الإلغاء مكتوب إلزامي (٣ أحرف على الأقل).", "reason_required");

        var now = _clock.UtcNow;
        var voiderName = await ActorNameAsync(actor, ct);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE Shifts SET VoidedAtUtc=@v, VoidReason=@r, VoidBy=@b WHERE Id=@id";
            foreach (var (k, v) in new (string, object?)[] { ("@v", now.ToString("yyyy-MM-ddTHH:mm:ss")), ("@r", why), ("@b", voiderName), ("@id", shiftId) })
            { var pr = cmd.CreateParameter(); pr.ParameterName = k; pr.Value = v ?? DBNull.Value; cmd.Parameters.Add(pr); }
            await cmd.ExecuteNonQueryAsync(ct);
        }
        _audit.Log(actor, "إلغاء سجل وردية", "Shift", shiftId.ToString(), $"السبب: {why}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }
}
