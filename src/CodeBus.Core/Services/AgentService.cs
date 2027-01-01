using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// وكلاء الحجز بالعمولة: سجل الوكلاء، ونسبة التذاكر إليهم، وتسوية العمولة (مبلغ ثابت لكل تذكرة) وصرفها.
/// لا يغيّر أي مبلغ في التذاكر أو الخزينة إلا عند اعتماد التسوية وحدها.
/// </summary>
public sealed class AgentService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public AgentService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public sealed record AgentRow(int Id, string Name, string Phone, string Office, decimal PerTicket, bool IsActive,
        decimal? CreditLimit = null, decimal Unsettled = 0m, int UnsettledTickets = 0)
    {
        /// <summary>تجاوز الحد = تنبيه فقط (البند ٦١) — لا يمنع البيع.</summary>
        public bool OverLimit => CreditLimit is decimal l && l > 0m && Unsettled > l;
    }
    public sealed record TicketRow(int Id, string Code, string Passenger, string Trip, string Date, decimal Price);

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS BookingAgents (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, Phone TEXT NULL, OfficeId INTEGER NULL,
  CommissionPerTicket TEXT NOT NULL DEFAULT '0', CreditLimit TEXT NULL, Note TEXT NULL, IsActive INTEGER NOT NULL DEFAULT 1,
  CreatedAtUtc TEXT NOT NULL, CreatedByUserId INTEGER NOT NULL DEFAULT 0);", ct);
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS AgentSettlements (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, AgentId INTEGER NOT NULL, AgentName TEXT NOT NULL,
  FromDate TEXT NOT NULL, ToDate TEXT NOT NULL, TicketsCount INTEGER NOT NULL DEFAULT 0,
  CommissionPerTicket TEXT NOT NULL DEFAULT '0', TotalCommission TEXT NOT NULL DEFAULT '0', Note TEXT NULL,
  Status TEXT NOT NULL, TreasuryTransactionId INTEGER NULL, JournalEntryId INTEGER NULL,
  CreatedAtUtc TEXT NOT NULL, CreatedByUserId INTEGER NOT NULL DEFAULT 0, ApprovedAtUtc TEXT NULL,
  ApprovedByUserId INTEGER NULL);", ct);
        try
        {
            await _db.Database.ExecuteSqlRawAsync("ALTER TABLE BookingAgents ADD COLUMN CreditLimit TEXT NULL;", ct);
        }
        catch
        {
            // العمود موجود بالفعل.
        }
        try
        {
            await _db.Database.ExecuteSqlRawAsync("ALTER TABLE Tickets ADD COLUMN AgentId INTEGER NULL;", ct);
        }
        catch
        {
            // العمود موجود بالفعل.
        }
    }

    public async Task<IReadOnlyList<AgentRow>> ListAsync(CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var rows = await _db.BookingAgents.AsNoTracking().Include(a => a.Office)
            .OrderByDescending(a => a.IsActive).ThenBy(a => a.Name).ToListAsync(ct);
        // المستحق غير المسوّى: كل تذكرة صادرة باسم الوكيل × عمولته، ناقص التسويات المعتمدة.
        var issued = await _db.Tickets.AsNoTracking()
            .Where(t => t.Status == TicketStatus.Issued && t.AgentId != null)
            .Select(t => new { t.AgentId, t.PaidAmount }).ToListAsync(ct);
        var approved = await _db.AgentSettlements.AsNoTracking()
            .Where(x => x.Status == "معتمد")
            .Select(x => new { x.AgentId, x.TotalCommission }).ToListAsync(ct);
        return rows.Select(a =>
        {
            var count = issued.Count(t => t.AgentId == a.Id);
            var earned = decimal.Round(count * a.CommissionPerTicket, 2);
            var paid = approved.Where(x => x.AgentId == a.Id).Sum(x => x.TotalCommission);
            var unsettled = decimal.Round(earned - paid, 2);
            if (unsettled < 0m) unsettled = 0m;
            return new AgentRow(a.Id, a.Name, a.Phone ?? "—", a.Office?.Name ?? "—", a.CommissionPerTicket, a.IsActive,
                a.CreditLimit, unsettled, count);
        }).ToList();
    }

    public async Task<OperationResult<BookingAgent>> SaveAsync(Actor actor, int id, string? name, string? phone,
        decimal perTicket, int? officeId, string? note, decimal? creditLimit = null, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<BookingAgent>.Fail("وكلاء الحجز من صلاحية المالك أو المدير.", "forbidden");
        var n = (name ?? string.Empty).Trim();
        if (n.Length < 2) return OperationResult<BookingAgent>.Fail("اسم الوكيل مطلوب.", "invalid_name");
        if (perTicket < 0) return OperationResult<BookingAgent>.Fail("العمولة لا تكون سالبة.", "negative");

        BookingAgent? a = id > 0 ? await _db.BookingAgents.FirstOrDefaultAsync(x => x.Id == id, ct) : null;
        if (id > 0 && a is null) return OperationResult<BookingAgent>.Fail("الوكيل غير موجود.", "not_found");
        if (a is null)
        {
            a = new BookingAgent { CreatedAtUtc = _clock.UtcNow, CreatedByUserId = actor.UserId };
            _db.BookingAgents.Add(a);
        }
        a.Name = n;
        a.Phone = string.IsNullOrWhiteSpace(phone) ? null : phone!.Trim();
        a.CommissionPerTicket = decimal.Round(perTicket, 2);
        a.OfficeId = officeId is > 0 ? officeId : null;
        a.Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        // البند ٦١: الحد اختياري — الفارغ أو الصفر يعني «بلا حد».
        a.CreditLimit = creditLimit is decimal l && l > 0m ? decimal.Round(l, 2) : null;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, id > 0 ? "تعديل وكيل حجز" : "وكيل حجز جديد", "BookingAgent", a.Id.ToString(), n);
        await _db.SaveChangesAsync(ct);
        return OperationResult<BookingAgent>.Ok(a);
    }

    public async Task<OperationResult<BookingAgent>> ToggleAsync(Actor actor, int id, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<BookingAgent>.Fail("وكلاء الحجز من صلاحية المالك أو المدير.", "forbidden");
        var a = await _db.BookingAgents.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return OperationResult<BookingAgent>.Fail("الوكيل غير موجود.", "not_found");
        a.IsActive = !a.IsActive;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, a.IsActive ? "تفعيل وكيل" : "إيقاف وكيل", "BookingAgent", a.Id.ToString(), a.Name);
        await _db.SaveChangesAsync(ct);
        return OperationResult<BookingAgent>.Ok(a);
    }

    /// <summary>تذاكر سارية لم تُنسب لوكيل، في مدة، لنسبها إليه.</summary>
    public async Task<IReadOnlyList<TicketRow>> UnattributedAsync(string? from, string? to, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var (f, t) = Range(from, to);
        var fromUtc = Fmt.FromCairo(f);
        var toUtc = Fmt.FromCairo(t.AddDays(1));
        var tickets = await _db.Tickets.AsNoTracking()
            .Where(x => x.Status == TicketStatus.Issued && x.IssuedAtUtc >= fromUtc && x.IssuedAtUtc < toUtc && x.AgentId == null)
            .OrderByDescending(x => x.IssuedAtUtc).Take(300).ToListAsync(ct);
        return await DescribeAsync(tickets, ct);
    }

    public async Task<OperationResult<int>> AttributeAsync(Actor actor, int agentId, IReadOnlyCollection<int> ticketIds, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<int>.Fail("نسبة التذاكر إلى وكيل من صلاحية المالك أو المدير.", "forbidden");
        var agent = await _db.BookingAgents.FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null) return OperationResult<int>.Fail("الوكيل غير موجود.", "not_found");
        if (ticketIds.Count == 0) return OperationResult<int>.Fail("لم تُحدَّد تذاكر.", "empty");
        var tickets = await _db.Tickets.Where(t => ticketIds.Contains(t.Id) && t.Status == TicketStatus.Issued).ToListAsync(ct);
        foreach (var t in tickets) t.AgentId = agent.Id;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "نسبة تذاكر لوكيل", "BookingAgent", agent.Id.ToString(), $"{agent.Name} — {tickets.Count} تذكرة");
        await _db.SaveChangesAsync(ct);

        // قرار المالك ٣٠ ديسمبر: يُخصم من محفظة الوكيل عند نسبة التذكرة إليه **صافي السعر بعد عمولته**
        // (العمولة تبقى له). الخصم صفّ في المحفظة فقط ولا يمسّ الخزينة — البيع دخلها بحركته.
        var wallet = new AgentWalletService(_db, _clock, _audit);
        foreach (var t in tickets)
            await wallet.ChargeTicketAsync(actor, agent.Id, t.Price, agent.CommissionPerTicket, t.TicketNumber, ct);

        return OperationResult<int>.Ok(tickets.Count);
    }

    public sealed record Preview(int Count, decimal PerTicket, decimal Total, bool Overlap);

    public async Task<Preview> PreviewAsync(int agentId, string? from, string? to, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var agent = await _db.BookingAgents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId, ct);
        var per = agent?.CommissionPerTicket ?? 0m;
        var (f, t) = Range(from, to);
        var fromUtc = Fmt.FromCairo(f);
        var toUtc = Fmt.FromCairo(t.AddDays(1));
        var count = await _db.Tickets.AsNoTracking()
            .CountAsync(x => x.AgentId == agentId && x.Status == TicketStatus.Issued
                && x.IssuedAtUtc >= fromUtc && x.IssuedAtUtc < toUtc, ct);
        // التقاطع يُحسب في الذاكرة: المقارنة النصية لا تُترجم إلى SQL.
        var fs = f.ToString("yyyy-MM-dd");
        var ts = t.ToString("yyyy-MM-dd");
        var mine = await _db.AgentSettlements.AsNoTracking()
            .Where(s => s.AgentId == agentId)
            .Select(s => new { s.FromDate, s.ToDate }).ToListAsync(ct);
        var overlap = mine.Any(s => string.CompareOrdinal(s.FromDate, ts) <= 0 && string.CompareOrdinal(s.ToDate, fs) >= 0);
        return new Preview(count, per, decimal.Round(count * per, 2), overlap);
    }

    /// <summary>سطر تذكرة في كشف حساب الوكيل.</summary>
    public sealed record StatementTicket(int TicketId, string Number, string Date, string Passenger, decimal Price,
        decimal Paid, decimal Due, string Status);

    /// <summary>
    /// كشف حساب الوكيل (أمر المالك ٣٠ ديسمبر): مبيعاته ومحصّله ومستحقه، وعمولته المستحقة والمسوّاة،
    /// وحدّ ائتمانه وما عليه الآن. قراءة فقط — لا يحرّك مالًا.
    /// </summary>
    public sealed record Statement(string AgentName, decimal? CreditLimit, int Tickets, decimal Sales, decimal Collected,
        decimal Due, decimal CommissionPerTicket, decimal CommissionAccrued, decimal CommissionSettled,
        IReadOnlyList<StatementTicket> Recent)
    {
        /// <summary>المكشوف الآن: ما على الأوكلاء من متبقيات تذاكر سارية.</summary>
        public decimal Exposure => Due;
        public bool OverLimit => CreditLimit is decimal lim && lim > 0 && Exposure > lim;
    }

    public async Task<Statement?> StatementAsync(int agentId, string? from, string? to, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var agent = await _db.BookingAgents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null) return null;
        var (f, t) = Range(from, to);
        var fromUtc = Fmt.FromCairo(f);
        var toUtc = Fmt.FromCairo(t.AddDays(1));
        var tickets = await _db.Tickets.AsNoTracking()
            .Where(x => x.AgentId == agentId && x.Status == TicketStatus.Issued
                && x.IssuedAtUtc >= fromUtc && x.IssuedAtUtc < toUtc)
            .OrderByDescending(x => x.IssuedAtUtc)
            .Select(x => new { x.Id, x.TicketNumber, x.IssuedAtUtc, x.PassengerName, x.Price, x.Discount, x.BagAmount, x.PaidAmount })
            .ToListAsync(ct);
        var sales = decimal.Round(tickets.Sum(x => x.Price - x.Discount + x.BagAmount), 2);
        var collected = decimal.Round(tickets.Sum(x => x.PaidAmount), 2);
        var settled = await _db.AgentSettlements.AsNoTracking()
            .Where(s => s.AgentId == agentId).Select(s => s.TotalCommission).ToListAsync(ct);
        var recent = tickets.Take(50).Select(x => new StatementTicket(x.Id, x.TicketNumber,
            Fmt.ToCairo(x.IssuedAtUtc).ToString("dd/MM/yyyy"), x.PassengerName,
            decimal.Round(x.Price - x.Discount + x.BagAmount, 2), decimal.Round(x.PaidAmount, 2),
            decimal.Round(x.Price - x.Discount + x.BagAmount - x.PaidAmount, 2), "سارية")).ToList();
        return new Statement(agent.Name, agent.CreditLimit, tickets.Count, sales, collected,
            decimal.Round(sales - collected, 2), agent.CommissionPerTicket,
            decimal.Round(tickets.Count * agent.CommissionPerTicket, 2), decimal.Round(settled.Sum(), 2), recent);
    }

    public async Task<OperationResult<AgentSettlement>> SettleAsync(Actor actor, int agentId, string? from, string? to,
        string? note, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<AgentSettlement>.Fail("تسوية العمولة من صلاحية المالك أو المدير.", "forbidden");
        var agent = await _db.BookingAgents.FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null) return OperationResult<AgentSettlement>.Fail("الوكيل غير موجود.", "not_found");
        var (f, t) = Range(from, to);
        var p = await PreviewAsync(agentId, from, to, ct);
        if (p.Overlap) return OperationResult<AgentSettlement>.Fail("توجد تسوية لهذا الوكيل تتقاطع مع هذه المدة.", "overlap");
        if (p.Count == 0) return OperationResult<AgentSettlement>.Fail("لا تذاكر منسوبة للوكيل في هذه المدة.", "no_tickets");

        var s = new AgentSettlement
        {
            AgentId = agent.Id,
            AgentName = agent.Name,
            FromDate = f.ToString("yyyy-MM-dd"),
            ToDate = t.ToString("yyyy-MM-dd"),
            TicketsCount = p.Count,
            CommissionPerTicket = p.PerTicket,
            TotalCommission = p.Total,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            Status = "مسودة",
            CreatedAtUtc = _clock.UtcNow,
            CreatedByUserId = actor.UserId
        };
        _db.AgentSettlements.Add(s);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تسوية عمولة وكيل", "AgentSettlement", s.Id.ToString(),
            $"{agent.Name} — {p.Count} تذكرة × {Fmt.Money(p.PerTicket)} = {Fmt.Money(p.Total)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<AgentSettlement>.Ok(s);
    }

    public async Task<OperationResult<decimal>> ApproveAsync(Actor actor, int id, bool paidNow, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<decimal>.Fail("اعتماد تسوية العمولة من صلاحية المالك أو المدير.", "forbidden");
        var s = await _db.AgentSettlements.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return OperationResult<decimal>.Fail("التسوية غير موجودة.", "not_found");
        if (s.Status == "معتمد") return OperationResult<decimal>.Fail("التسوية معتمدة بالفعل.", "already_approved");

        if (paidNow && s.TotalCommission > 0)
        {
            var agent = await _db.BookingAgents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == s.AgentId, ct);
            var movement = new TreasuryTransaction
            {
                OccurredAtUtc = _clock.UtcNow,
                Direction = LedgerDirection.Out,
                Amount = s.TotalCommission,
                Category = "عمولة وكلاء",
                Description = $"عمولة وكيل — {s.AgentName} ({s.FromDate} إلى {s.ToDate})",
                UserId = actor.UserId,
                ReferenceNumber = $"AGT-{s.Id}",
                OfficeId = agent?.OfficeId ?? actor.OfficeId
            };
            _db.TreasuryTransactions.Add(movement);
            await _db.SaveChangesAsync(ct);
            var posted = await _db.JournalEntries.AsNoTracking()
                .FirstOrDefaultAsync(j => j.SourceType == TreasuryPostingService.SourceType && j.SourceId == movement.Id.ToString(), ct);
            s.TreasuryTransactionId = movement.Id;
            s.JournalEntryId = posted?.Id;
        }

        s.Status = "معتمد";
        s.ApprovedAtUtc = _clock.UtcNow;
        s.ApprovedByUserId = actor.UserId;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "اعتماد عمولة وكيل", "AgentSettlement", s.Id.ToString(),
            $"{s.AgentName} — {Fmt.Money(s.TotalCommission)}{(paidNow ? " — مصروفة" : " — بلا صرف")}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<decimal>.Ok(s.TotalCommission);
    }

    public sealed record CommissionRow(int AgentId, string Name, int Tickets, decimal PerTicket, decimal Earned,
        decimal Settled, decimal Outstanding, int OpenSettlements);

    /// <summary>
    /// تقرير عمولات الوكلاء عن مدة: التذاكر المنسوبة لكل وكيل، والعمولة المستحقة (عدد × العمولة الثابتة)،
    /// والمسوّى المعتمد، والمتبقي، وعدد التسويات المفتوحة. وسطر «تذاكر بلا وكيل» بعددها.
    /// </summary>
    public async Task<(IReadOnlyList<CommissionRow> Rows, int Unattributed)> CommissionReportAsync(
        DateTime fromCairo, DateTime toCairo, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var fromUtc = Fmt.FromCairo(fromCairo.Date);
        var toUtc = Fmt.FromCairo(toCairo.Date.AddDays(1));
        var agents = await _db.BookingAgents.AsNoTracking().OrderBy(a => a.Name).ToListAsync(ct);
        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.Status == TicketStatus.Issued && t.IssuedAtUtc >= fromUtc && t.IssuedAtUtc < toUtc)
            .Select(t => new { t.AgentId }).ToListAsync(ct);
        var settlements = await _db.AgentSettlements.AsNoTracking().ToListAsync(ct);
        var fs = fromCairo.ToString("yyyy-MM-dd");
        var ts = toCairo.ToString("yyyy-MM-dd");

        var rows = new List<CommissionRow>();
        foreach (var a in agents)
        {
            var count = tickets.Count(t => t.AgentId == a.Id);
            var mine = settlements.Where(s => s.AgentId == a.Id).ToList();
            var settled = mine.Where(s => s.Status == "معتمد"
                    && string.CompareOrdinal(s.ToDate, fs) >= 0 && string.CompareOrdinal(s.FromDate, ts) <= 0)
                .Sum(s => s.TotalCommission);
            var open = mine.Count(s => s.Status != "معتمد");
            var earned = decimal.Round(count * a.CommissionPerTicket, 2);
            rows.Add(new CommissionRow(a.Id, a.Name, count, a.CommissionPerTicket, earned,
                decimal.Round(settled, 2), decimal.Round(earned - settled, 2), open));
        }
        return (rows, tickets.Count(t => t.AgentId == null));
    }

    public async Task<IReadOnlyList<AgentSettlement>> SettlementsAsync(CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        return await _db.AgentSettlements.AsNoTracking()
            .OrderBy(s => s.Status == "معتمد").ThenByDescending(s => s.Id).ToListAsync(ct);
    }

    private async Task<IReadOnlyList<TicketRow>> DescribeAsync(List<Ticket> tickets, CancellationToken ct)
    {
        var tripIds = tickets.Select(t => t.TripId).Distinct().ToList();
        var trips = await _db.Trips.AsNoTracking().Where(t => tripIds.Contains(t.Id))
            .Select(t => new { t.Id, t.DepartureAtUtc, t.LineName }).ToListAsync(ct);
        return tickets.Select(t =>
        {
            var trip = trips.FirstOrDefault(x => x.Id == t.TripId);
            var when = trip is null ? "" : Fmt.ToCairo(trip.DepartureAtUtc).ToString("yyyy-MM-dd HH:mm");
            return new TicketRow(t.Id, t.TicketNumber, t.PassengerName, trip?.LineName ?? "—", when, t.Price);
        }).ToList();
    }

    private static (DateTime From, DateTime To) Range(string? from, string? to)
    {
        DateTime Parse(string? s, DateTime fallback) =>
            DateTime.TryParseExact((s ?? "").Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var d) ? d : fallback;
        var today = Fmt.ToCairo(DateTime.UtcNow).Date;
        var f = Parse(from, new DateTime(today.Year, today.Month, 1));
        var t = Parse(to, today);
        if (t < f) (f, t) = (t, f);
        return (f, t);
    }
}
