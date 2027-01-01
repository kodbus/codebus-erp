using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الخزائن المتعددة داخل المكتب (طلب المالك ٢٤ ديسمبر): إضافة باسم حر ورصيد افتتاحي،
/// ربط اختياري بحساب من دليل الحسابات، تعديل الاسم، وتعطيل بدل الحذف.
/// لا يُنشأ أي حساب في الدليل من تلقاء نفسه.
/// </summary>
public sealed class CashBoxService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public CashBoxService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db;
        _clock = clock;
        _audit = audit;
    }

    public sealed record CashBoxLine(CashBox Box, decimal Opening, decimal In, decimal Out)
    {
        public decimal Balance => decimal.Round(Opening + In - Out, 2);
        public string AccountText => string.IsNullOrWhiteSpace(Box.AccountCode) ? "" : Box.AccountCode!;
    }

    /// <summary>الخزائن مع رصيد كل واحدة محسوبًا من حركاتها (بلا رصيد مخزَّن).</summary>
    public async Task<IReadOnlyList<CashBoxLine>> ListAsync(int? officeId = null, bool includeInactive = false, CancellationToken ct = default)
    {
        var boxes = await _db.CashBoxes.AsNoTracking()
            .Where(b => (officeId == null || b.OfficeId == officeId) && (includeInactive || b.IsActive))
            .ToListAsync(ct);
        // ترتيب الخزائن بترتيب مكاتبها (مجموعة ثم محطة) لا برقم المكتب (أمر المالك ٣١ ديسمبر).
        boxes = OfficeOrdering.SortBoxes(boxes, await _db.Offices.AsNoTracking().ToListAsync(ct));
        if (boxes.Count == 0) return Array.Empty<CashBoxLine>();
        var ids = boxes.Select(b => b.Id).ToList();
        var officeIds = boxes.Select(b => b.OfficeId).Distinct().ToList();
        // الخزنة الافتراضية لكل مكتب = أول خزنة نشطة له؛ حركات الخزينة غير الموسومة بخزنة تُحسب عليها،
        // وإلا ظهرت ردود التذاكر والعكوس خارج أي خزنة فصار رقم الخزنة أكبر من رصيد المكتب (عطب ٢٦ ديسمبر).
        var defaultBox = boxes.Where(b => b.IsActive).GroupBy(b => b.OfficeId)
            .ToDictionary(g => g.Key, g => g.OrderBy(b => b.Id).First().Id);
        var rows = await _db.TreasuryTransactions.AsNoTracking()
            // القيد العكسي يُستثنى أيضًا: أصله الملغى مستثنى، فاحتسابه وحده يجعل الخزنة أكبر من رصيد المكتب.
            .Where(t => t.ReversedAtUtc == null && t.Category != "قيد عكسي"
                        && ((t.CashBoxId != null && ids.Contains(t.CashBoxId!.Value))
                            || (t.CashBoxId == null && t.OfficeId != null && officeIds.Contains(t.OfficeId.Value))))
            .Select(t => new { t.CashBoxId, t.OfficeId, t.Direction, t.Amount, t.Category })
            .ToListAsync(ct);
        return boxes.Select(b =>
        {
            // حركة «رصيد افتتاحي» لا تُحسب «داخلًا» حتى لا يتكرر الرصيد: الافتتاحي يُضاف مرة واحدة من عمود الافتتاحي.
            var mine = rows.Where(r => r.CashBoxId == b.Id
                                       || (r.CashBoxId == null && r.OfficeId == b.OfficeId
                                           && defaultBox.TryGetValue(b.OfficeId, out var db) && db == b.Id)).ToList();
            return new CashBoxLine(b,
                b.OpeningBalance,
                mine.Where(r => r.Direction == LedgerDirection.In && r.Category != "رصيد افتتاحي").Sum(r => r.Amount),
                mine.Where(r => r.Direction == LedgerDirection.Out).Sum(r => r.Amount));
        }).ToList();
    }

    public async Task<CashBox?> FindAsync(int id, CancellationToken ct = default)
        => await _db.CashBoxes.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct);

    public async Task<OperationResult<CashBox>> CreateAsync(Actor actor, int officeId, string name, decimal openingBalance, string? accountCode, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageOffices))
            return OperationResult<CashBox>.Fail("إضافة الخزائن من صلاحية المالك فقط.", "forbidden");
        var clean = (name ?? string.Empty).Trim();
        if (clean.Length < 2) return OperationResult<CashBox>.Fail("اسم الخزنة مطلوب (حرفان على الأقل).", "invalid_name");
        if (openingBalance < 0) return OperationResult<CashBox>.Fail("الرصيد الافتتاحي لا يكون سالبًا.", "invalid_opening");
        var office = await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == officeId, ct);
        if (office is null) return OperationResult<CashBox>.Fail("المكتب غير موجود.", "office_not_found");
        if (!actor.CanAccessOffice(officeId)) return OperationResult<CashBox>.Fail("هذا المكتب ليس من مكاتبك.", "forbidden_office");
        if (await _db.CashBoxes.AnyAsync(b => b.OfficeId == officeId && b.Name == clean, ct))
            return OperationResult<CashBox>.Fail("يوجد خزنة بنفس الاسم في هذا المكتب.", "duplicate_name");

        var code = string.IsNullOrWhiteSpace(accountCode) ? null : accountCode!.Trim();
        if (code is not null && !await _db.Accounts.AnyAsync(a => a.Code == code, ct))
            return OperationResult<CashBox>.Fail("الحساب المختار غير موجود في دليل الحسابات.", "account_not_found");

        var box = new CashBox
        {
            OfficeId = officeId,
            Name = clean,
            OpeningBalance = decimal.Round(openingBalance, 2),
            AccountCode = code,
            IsActive = true,
            CreatedAtUtc = _clock.UtcNow
        };
        _db.CashBoxes.Add(box);
        await _db.SaveChangesAsync(ct);

        // الرصيد الافتتاحي يُقيَّد حركة خزينة «داخل» مرة واحدة عند الإنشاء (قرار المالك ٢٤ ديسمبر):
        // مدين نقدية المكتب / دائن 3010 رأس المال — فيدخل في إجمالي المكتب وفي الميزان.
        if (box.OpeningBalance > 0)
        {
            _db.TreasuryTransactions.Add(new TreasuryTransaction
            {
                OccurredAtUtc = _clock.UtcNow,
                Direction = LedgerDirection.In,
                Amount = box.OpeningBalance,
                Category = "رصيد افتتاحي",
                Description = $"رصيد افتتاحي — {box.Name}",
                UserId = actor.UserId,
                ReferenceNumber = $"OPEN-{box.Id}",
                OfficeId = box.OfficeId,
                CashBoxId = box.Id
            });
            await _db.SaveChangesAsync(ct);
        }

        _audit.Log(actor, "إضافة خزنة", "CashBox", box.Id.ToString(),
            $"{box.Name} · {office.Name} · رصيد افتتاحي {Fmt.Money(box.OpeningBalance)}" + (code is null ? "" : $" · حساب {code}"));
        await _db.SaveChangesAsync(ct);
        return OperationResult<CashBox>.Ok(box);
    }

    public async Task<OperationResult> RenameAsync(Actor actor, int id, string name, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageOffices))
            return OperationResult.Fail("تعديل الخزائن من صلاحية المالك فقط.", "forbidden");
        var box = await _db.CashBoxes.FirstOrDefaultAsync(b => b.Id == id, ct);
        if (box is null) return OperationResult.Fail("الخزنة غير موجودة.", "not_found");
        var clean = (name ?? string.Empty).Trim();
        if (clean.Length < 2) return OperationResult.Fail("اسم الخزنة مطلوب (حرفان على الأقل).", "invalid_name");
        if (await _db.CashBoxes.AnyAsync(b => b.OfficeId == box.OfficeId && b.Name == clean && b.Id != id, ct))
            return OperationResult.Fail("يوجد خزنة بنفس الاسم في هذا المكتب.", "duplicate_name");
        var old = box.Name;
        box.Name = clean;
        _audit.Log(actor, "تعديل خزنة", "CashBox", box.Id.ToString(), $"من {old} إلى {clean}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>تعطيل أو تنشيط. لا حذف لخزنة لها حركة إطلاقًا.</summary>
    public async Task<OperationResult> SetActiveAsync(Actor actor, int id, bool active, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageOffices))
            return OperationResult.Fail("تعديل الخزائن من صلاحية المالك فقط.", "forbidden");
        var box = await _db.CashBoxes.FirstOrDefaultAsync(b => b.Id == id, ct);
        if (box is null) return OperationResult.Fail("الخزنة غير موجودة.", "not_found");
        box.IsActive = active;
        _audit.Log(actor, active ? "تنشيط خزنة" : "تعطيل خزنة", "CashBox", box.Id.ToString(), box.Name);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>تحويل بين خزنتين بالخانات الثلاث (نقدي · محفظة · إنستاباي): صف خارج وصف داخل لكل طريقة.</summary>
    public async Task<OperationResult> TransferAsync(Actor actor, int fromBoxId, int toBoxId, decimal cash, decimal wallet, decimal insta, string? note, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult.Fail("التحويل بين الخزائن من صلاحية المالك أو المحاسب.", "forbidden");
        if (fromBoxId == toBoxId) return OperationResult.Fail("اختر خزنتين مختلفتين.", "same_box");
        if (cash < 0 || wallet < 0 || insta < 0) return OperationResult.Fail("لا مبالغ سالبة.", "invalid_amount");
        var total = decimal.Round(cash + wallet + insta, 2);
        if (total <= 0) return OperationResult.Fail("أدخل مبلغًا في خانة واحدة على الأقل.", "invalid_amount");
        var from = await _db.CashBoxes.FirstOrDefaultAsync(b => b.Id == fromBoxId, ct);
        var to = await _db.CashBoxes.FirstOrDefaultAsync(b => b.Id == toBoxId, ct);
        if (from is null || to is null) return OperationResult.Fail("الخزنة غير موجودة.", "not_found");
        if (!from.IsActive || !to.IsActive) return OperationResult.Fail("إحدى الخزنتين معطّلة.", "box_inactive");
        if (!actor.CanAccessOffice(from.OfficeId) || !actor.CanAccessOffice(to.OfficeId))
            return OperationResult.Fail("إحدى الخزنتين تتبع مكتبًا آخر.", "forbidden_office");
        var lines = await ListAsync(null, true, ct);
        var fromLine = lines.FirstOrDefault(l => l.Box.Id == fromBoxId);
        if (fromLine is not null && fromLine.Balance < total)
            return OperationResult.Fail($"رصيد {from.Name} {Fmt.Money(fromLine.Balance)} فقط.", "insufficient");

        var now = _clock.UtcNow;
        var reference = $"CB-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        var parts = new List<(decimal Value, string Method, string Label)>
        {
            (decimal.Round(cash, 2), "cash", "نقدي"),
            (decimal.Round(wallet, 2), "wallet", "محفظة إلكترونية"),
            (decimal.Round(insta, 2), "insta", "إنستاباي")
        }.Where(x => x.Value > 0).ToList();
        var memo = string.IsNullOrWhiteSpace(note) ? "تحويل بين الخزائن" : note!.Trim();
        foreach (var part in parts)
        {
            _db.TreasuryTransactions.Add(new TreasuryTransaction
            {
                OccurredAtUtc = now, Direction = LedgerDirection.Out, Amount = part.Value, Method = part.Method,
                Category = "تحويل بين الخزائن", Description = $"{memo} · من {from.Name} إلى {to.Name} · {part.Label}",
                UserId = actor.UserId, ReferenceNumber = reference, OfficeId = from.OfficeId, CashBoxId = from.Id
            });
            _db.TreasuryTransactions.Add(new TreasuryTransaction
            {
                OccurredAtUtc = now, Direction = LedgerDirection.In, Amount = part.Value, Method = part.Method,
                Category = "تحويل بين الخزائن", Description = $"{memo} · من {from.Name} إلى {to.Name} · {part.Label}",
                UserId = actor.UserId, ReferenceNumber = reference, OfficeId = to.OfficeId, CashBoxId = to.Id
            });
        }
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تحويل بين الخزائن", "CashBox", from.Id.ToString(),
            $"{from.Name} ← {to.Name} · " + string.Join(" + ", parts.Select(p => $"{Fmt.Money(p.Value)} {p.Label}")));
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>
    /// خزنة مكتب المحطة (أمر المالك ٢٤ ديسمبر): الخزنة النشطة الأولى لمكتب المحطة.
    /// تُرجع null إن كانت المحطة بلا مكتب أو مكتبها بلا خزنة نشطة — فيبقى الافتراضي خزنة مكتب الرحلة.
    /// </summary>
    public static int? BoxForOffice(IEnumerable<CashBoxLine> boxes, int? officeId)
    {
        if (officeId is not int oid || oid <= 0) return null;
        return boxes.Where(b => b.Box.IsActive && b.Box.OfficeId == oid)
            .OrderBy(b => b.Box.Id)
            .Select(b => (int?)b.Box.Id)
            .FirstOrDefault();
    }
}
