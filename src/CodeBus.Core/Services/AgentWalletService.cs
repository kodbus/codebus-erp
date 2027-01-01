using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// محفظة الوكيل (البند ١٥ — أمر المالك ٣٠ ديسمبر): إيداع الوكيل يدخل الخزينة كحركة قبض باسم «إيداع وكيل»
/// ويُقيَّد رصيدًا له عندنا (التزام علينا)، ويُخصم منه مع كل تذكرة يبيعها. السحب/التسوية تخرج من الخزينة
/// برصيد متبقٍّ ولا رصيد سالب. كل حركة صفّ تراكمي لا يُعدَّل ولا يُحذف.
/// </summary>
public sealed class AgentWalletService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public AgentWalletService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public sealed record WalletLine(int Id, string Kind, string KindName, int Direction, decimal Amount,
        DateTime AtUtc, string? Reference, string? Note, string ByUser);

    public sealed record WalletView(int AgentId, string AgentName, decimal Balance,
        decimal TotalIn, decimal TotalOut, IReadOnlyList<WalletLine> Lines);

    /// <summary>جدول المحفظة إن لم يكن موجودًا (قاعدة قائمة تُضاف إليها بأمان).</summary>
    public async Task EnsureTableAsync(CancellationToken ct = default)
    {
        try
        {
            await _db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS AgentWalletEntries (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, AgentId INTEGER NOT NULL,
  Kind TEXT NOT NULL DEFAULT 'deposit', Direction INTEGER NOT NULL DEFAULT 1,
  Amount TEXT NOT NULL DEFAULT '0', AtUtc TEXT NOT NULL, Reference TEXT NULL,
  Note TEXT NULL, ByUser TEXT NOT NULL DEFAULT '', OfficeId INTEGER NULL,
  TreasuryTransactionId INTEGER NULL);", ct);
        }
        catch { }
    }

    public async Task<decimal> BalanceAsync(int agentId, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var rows = await _db.AgentWalletEntries.AsNoTracking()
            .Where(e => e.AgentId == agentId).Select(e => new { e.Direction, e.Amount }).ToListAsync(ct);
        return decimal.Round(rows.Sum(r => r.Direction == 1 ? r.Amount : -r.Amount), 2);
    }

    public async Task<WalletView?> ViewAsync(int agentId, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var agent = await _db.BookingAgents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null) return null;
        var entries = await _db.AgentWalletEntries.AsNoTracking()
            .Where(e => e.AgentId == agentId).OrderBy(e => e.AtUtc).ThenBy(e => e.Id).ToListAsync(ct);
        var lines = entries.Select(e => new WalletLine(e.Id, e.Kind, AgentWalletEntry.KindName(e.Kind), e.Direction,
            e.Amount, e.AtUtc, e.Reference, e.Note, e.ByUser)).ToList();
        var bal = decimal.Round(entries.Sum(e => e.Direction == 1 ? e.Amount : -e.Amount), 2);
        return new WalletView(agent.Id, agent.Name, bal,
            decimal.Round(entries.Where(e => e.Direction == 1).Sum(e => e.Amount), 2),
            decimal.Round(entries.Where(e => e.Direction == 2).Sum(e => e.Amount), 2), lines);
    }

    /// <summary>إيداع وكيل: قبض في الخزينة باسم «إيداع وكيل» + رصيد للوكيل عندنا.</summary>
    public async Task<OperationResult<decimal>> DepositAsync(Actor actor, int agentId, decimal amount, string? note,
        CancellationToken ct = default)
    {
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Accountant))
            return OperationResult<decimal>.Fail("إيداع الوكيل من صلاحية المالك أو المدير أو المحاسب.", "forbidden");
        if (amount <= 0) return OperationResult<decimal>.Fail("المبلغ يجب أن يكون أكبر من صفر.", "bad_amount");
        await EnsureTableAsync(ct);
        var agent = await _db.BookingAgents.FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null) return OperationResult<decimal>.Fail("الوكيل غير موجود.", "not_found");

        var amt = decimal.Round(amount, 2);
        var now = _clock.UtcNow;
        var officeId = actor.OfficeId;
        var tr = new TreasuryTransaction
        {
            OccurredAtUtc = now, Direction = LedgerDirection.In, Amount = amt,
            Category = "إيداع وكيل",
            Description = $"إيداع وكيل — {agent.Name}" + (string.IsNullOrWhiteSpace(note) ? "" : $" — {note!.Trim()}"),
            UserId = actor.UserId, OfficeId = officeId
        };
        _db.TreasuryTransactions.Add(tr);
        await _db.SaveChangesAsync(ct);

        _db.AgentWalletEntries.Add(new AgentWalletEntry
        {
            AgentId = agentId, Kind = "deposit", Direction = 1, Amount = amt, AtUtc = now,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            ByUser = actor.UserName ?? "", OfficeId = officeId, TreasuryTransactionId = tr.Id
        });
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إيداع وكيل", "BookingAgent", agentId.ToString(), $"{agent.Name} — {Fmt.Money(amt)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<decimal>.Ok(await BalanceAsync(agentId, ct));
    }

    /// <summary>
    /// خصم تذكرة بيعها الوكيل (قرار المالك ٣٠ ديسمبر): يُخصم من محفظته **صافي سعر التذكرة بعد خصم عمولته**،
    /// فالعمولة تبقى له ولا تُخصم من رصيده. لا يمسّ الخزينة (البيع دخلها بحركته)، والخصم صفّ في المحفظة فقط.
    /// </summary>
    public async Task<OperationResult<decimal>> ChargeTicketAsync(Actor actor, int agentId, decimal ticketPrice,
        decimal commissionPerTicket, string? ticketNumber, CancellationToken ct = default)
    {
        if (ticketPrice <= 0) return OperationResult<decimal>.Fail("سعر التذكرة يجب أن يكون أكبر من صفر.", "bad_amount");
        await EnsureTableAsync(ct);
        var agent = await _db.BookingAgents.FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null) return OperationResult<decimal>.Fail("الوكيل غير موجود.", "not_found");
        var net = decimal.Round(ticketPrice - Math.Max(0m, commissionPerTicket), 2);
        if (net <= 0) return OperationResult<decimal>.Ok(await BalanceAsync(agentId, ct)); // عمولة تغطي السعر: لا خصم

        var now = _clock.UtcNow;
        _db.AgentWalletEntries.Add(new AgentWalletEntry
        {
            AgentId = agentId, Kind = "sale", Direction = 2, Amount = net, AtUtc = now,
            Reference = ticketNumber,
            Note = $"صافي بعد عمولة {Fmt.Money(commissionPerTicket)}",
            ByUser = actor.UserName ?? "", OfficeId = agent.OfficeId
        });
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "خصم تذكرة من محفظة وكيل", "BookingAgent", agentId.ToString(),
            $"{agent.Name} — تذكرة {ticketNumber ?? "—"} — خُصم {Fmt.Money(net)} (سعر {Fmt.Money(ticketPrice)} − عمولة {Fmt.Money(commissionPerTicket)})");
        await _db.SaveChangesAsync(ct);
        return OperationResult<decimal>.Ok(await BalanceAsync(agentId, ct));
    }

    /// <summary>
    /// حدّ ائتمان الوكيل عند البيع (أمر المالك ٣٠ ديسمبر): إذا كان رصيد المحفظة بعد خصم صافي التذكرة
    /// سينزل تحت الحدّ المسموح (الحد بالسالب) يُمنع البيع. الحساب قراءة فقط: لا يُخصم ولا يُكتب شيء هنا.
    /// </summary>
    public sealed record CreditCheck(bool Blocked, string AgentName, decimal? Limit, decimal Balance,
        decimal Required, decimal Commission, decimal After, decimal Gap);

    public async Task<CreditCheck> CheckCreditAsync(int agentId, decimal ticketPrice, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var agent = await _db.BookingAgents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null) return new CreditCheck(false, "", null, 0m, 0m, 0m, 0m, 0m);
        var commission = Math.Max(0m, agent.CommissionPerTicket);
        var net = decimal.Round(ticketPrice - commission, 2);
        var bal = await BalanceAsync(agentId, ct);
        var after = decimal.Round(bal - Math.Max(0m, net), 2);
        var limit = agent.CreditLimit is decimal l && l > 0m ? l : (decimal?)null;
        var floor = -(limit ?? 0m);
        var blocked = limit is not null && after < floor;
        var gap = blocked ? decimal.Round(floor - after, 2) : 0m;
        return new CreditCheck(blocked, agent.Name, limit, bal, Math.Max(0m, net), commission, after, gap);
    }

    /// <summary>سحب/تسوية: تخرج من الخزينة برصيد متبقٍّ، ولا رصيد سالب.</summary>
    public async Task<OperationResult<decimal>> WithdrawAsync(Actor actor, int agentId, decimal amount, string kind,
        string? note, CancellationToken ct = default)
    {
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Accountant))
            return OperationResult<decimal>.Fail("سحب الوكيل من صلاحية المالك أو المدير أو المحاسب.", "forbidden");
        if (amount <= 0) return OperationResult<decimal>.Fail("المبلغ يجب أن يكون أكبر من صفر.", "bad_amount");
        await EnsureTableAsync(ct);
        var agent = await _db.BookingAgents.FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null) return OperationResult<decimal>.Fail("الوكيل غير موجود.", "not_found");
        var bal = await BalanceAsync(agentId, ct);
        var amt = decimal.Round(amount, 2);
        if (amt > bal)
            return OperationResult<decimal>.Fail($"المبلغ أكبر من رصيد الوكيل ({Fmt.Money(bal)}) — لا رصيد سالب.", "insufficient");

        var k = kind == "settle" ? "settle" : "withdraw";
        var now = _clock.UtcNow;
        var officeId = actor.OfficeId;
        var tr = new TreasuryTransaction
        {
            OccurredAtUtc = now, Direction = LedgerDirection.Out, Amount = amt,
            Category = k == "settle" ? "تسوية وكيل" : "سحب وكيل",
            Description = $"{(k == "settle" ? "تسوية" : "سحب")} وكيل — {agent.Name}" + (string.IsNullOrWhiteSpace(note) ? "" : $" — {note!.Trim()}"),
            UserId = actor.UserId, OfficeId = officeId
        };
        _db.TreasuryTransactions.Add(tr);
        await _db.SaveChangesAsync(ct);

        _db.AgentWalletEntries.Add(new AgentWalletEntry
        {
            AgentId = agentId, Kind = k, Direction = 2, Amount = amt, AtUtc = now,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            ByUser = actor.UserName ?? "", OfficeId = officeId, TreasuryTransactionId = tr.Id
        });
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, k == "settle" ? "تسوية وكيل" : "سحب وكيل", "BookingAgent", agentId.ToString(),
            $"{agent.Name} — {Fmt.Money(amt)} — الرصيد المتبقي {Fmt.Money(bal - amt)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<decimal>.Ok(decimal.Round(bal - amt, 2));
    }
}
