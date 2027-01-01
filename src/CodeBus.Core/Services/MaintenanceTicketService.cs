using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// تذاكر الصيانة (البند ١٣): مستند لكل مركبة فيه نوع العطل، الفني ووقته، القطع المصروفة من المخزون،
/// التكلفة (أجرة + قطع)، والحالة مفتوحة/مغلقة، وسجل تذاكر لكل حافلة وتحليلاتها.
/// **بلا قيد محاسبي هنا**: التكلفة تُسجَّل على التذكرة فقط، والقيد يأتي من فاتورة/مصروف مرتبط (البند ١٤).
/// </summary>
public class MaintenanceTicketService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public MaintenanceTicketService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db;
        _clock = clock;
        _audit = audit;
    }

    public sealed class TicketInput
    {
        public int BusId { get; set; }
        public string? FaultType { get; set; }
        public string? Description { get; set; }
        public string? Workshop { get; set; }
        public string? TechnicianName { get; set; }
        public string? TechnicianAt { get; set; }
        public int? OdometerKm { get; set; }
        public decimal? LaborCost { get; set; }
        public string? Note { get; set; }
    }

    public async Task<OperationResult<MaintenanceTicket>> CreateAsync(Actor actor, TicketInput input, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<MaintenanceTicket>.Fail("إدارة الأسطول من صلاحية المالك أو المدير فقط.", "forbidden");
        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == input.BusId, ct);
        if (bus is null) return OperationResult<MaintenanceTicket>.Fail("الحافلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(bus.OfficeId)) return OperationResult<MaintenanceTicket>.Fail("هذه الحافلة تتبع مكتبًا آخر.", "forbidden");

        var now = _clock.UtcNow;
        var number = $"MT-{Fmt.ToCairo(now):yyyyMMdd}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";
        var ticket = new MaintenanceTicket
        {
            Number = number,
            BusId = bus.Id,
            OfficeId = bus.OfficeId,
            FaultType = string.IsNullOrWhiteSpace(input.FaultType) ? "عام" : input.FaultType!.Trim(),
            Description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description!.Trim(),
            Workshop = string.IsNullOrWhiteSpace(input.Workshop) ? null : input.Workshop!.Trim(),
            TechnicianName = string.IsNullOrWhiteSpace(input.TechnicianName) ? null : input.TechnicianName!.Trim(),
            TechnicianAtUtc = ParseWhen(input.TechnicianAt),
            OdometerKm = input.OdometerKm is > 0 ? input.OdometerKm : null,
            LaborCost = decimal.Round(Math.Max(0m, input.LaborCost ?? 0m), 2),
            Status = MaintenanceTicketStatus.Open,
            OpenedAtUtc = now,
            Note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note!.Trim(),
            CreatedByUserId = actor.UserId
        };
        _db.MaintenanceTickets.Add(ticket);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "فتح تذكرة صيانة", "MaintenanceTicket", ticket.Id.ToString(),
            $"تذكرة {ticket.Number} — حافلة {bus.Number} — نوع {ticket.FaultType} — الفني {ticket.TechnicianName ?? "—"} — أجرة {Fmt.Money(ticket.LaborCost)}");
        return OperationResult<MaintenanceTicket>.Ok(ticket);
    }

    /// <summary>
    /// طلب صيانة تلقائي من «فحص ما قبل الإقلاع» (طلب المالك ٢٦ ديسمبر): لا يُشترط فيه صلاحية إدارة الأسطول،
    /// لأن الذي أنشأه هو الفحص الذي ملأه السائق أو المشرف، لا موظف يفتح تذكرة بيده.
    /// </summary>
    public async Task<MaintenanceTicket?> CreateFromInspectionAsync(int busId, string faultType, string description,
        string actorName, CancellationToken ct = default)
    {
        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == busId, ct);
        if (bus is null) return null;
        var now = _clock.UtcNow;
        var number = $"MT-{Fmt.ToCairo(now):yyyyMMdd}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";
        var ticket = new MaintenanceTicket
        {
            Number = number,
            BusId = bus.Id,
            OfficeId = bus.OfficeId,
            FaultType = string.IsNullOrWhiteSpace(faultType) ? "فحص ما قبل الإقلاع" : faultType.Trim(),
            Description = description,
            Status = MaintenanceTicketStatus.Open,
            OpenedAtUtc = now,
            Note = $"أُنشئت تلقائيًا من فحص ما قبل الإقلاع — {actorName}"
        };
        _db.MaintenanceTickets.Add(ticket);
        await _db.SaveChangesAsync(ct);
        return ticket;
    }

    /// <summary>وقت العمل عند الفني: يقبل تاريخًا فقط أو تاريخًا مع ساعة (datetime-local).</summary>
    private static DateTime? ParseWhen(string? raw)
    {
        var v = (raw ?? string.Empty).Trim().Replace('T', ' ');
        if (v.Length == 0) return null;
        if (DateTime.TryParseExact(v, new[] { "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss" },
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var withTime))
            return Fmt.FromCairo(withTime);
        if (Fmt.TryParseCairo(v, "00:00", out var dayOnly)) return dayOnly;
        return null;
    }


    /// <summary>
    /// البند ١٥ — تذكرة صيانة دورية: تُفتح من نوع صيانة دوري، وتحتاج **موافقة** قبل الإغلاق،
    /// وعند الاعتماد يُرحَّل قيد تلقائي بمركز تكلفة المركبة: مدين 5020 (أجرة) و5030 (قطع) /
    /// دائن خزينة مكتب الحافلة إن دُفع الآن أو الموردون 2010 إن كان آجلًا.
    /// </summary>
    public async Task<OperationResult<MaintenanceTicket>> CreateScheduledAsync(Actor actor, int busId, string? maintType,
        decimal? laborCost, bool paidNow, string? note, CancellationToken ct = default)
    {
        var created = await CreateAsync(actor, new TicketInput
        {
            BusId = busId,
            FaultType = string.IsNullOrWhiteSpace(maintType) ? "عام" : maintType,
            Description = $"صيانة دورية — {maintType}",
            LaborCost = laborCost,
            Note = note
        }, ct);
        if (!created.Succeeded || created.Value is null) return created;
        var t = created.Value;
        t.IsScheduled = true;
        t.MaintType = string.IsNullOrWhiteSpace(maintType) ? "عام" : maintType!.Trim();
        t.ApprovalStatus = 1; // معلَّقة بانتظار الموافقة
        t.Note = (t.Note ?? string.Empty) + (paidNow ? " · الدفع: نقدي من الخزينة" : " · الدفع: آجل على الموردين");
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "فتح تذكرة صيانة دورية", "MaintenanceTicket", t.Id.ToString(),
            $"تذكرة {t.Number} — نوع دوري {t.MaintType} — بانتظار الموافقة");
        return OperationResult<MaintenanceTicket>.Ok(t);
    }

    /// <summary>اعتماد تذكرة الصيانة الدورية: يُرحَّل قيدها التلقائي بمركز تكلفة المركبة (مرة واحدة).</summary>
    public async Task<OperationResult> ApproveAsync(Actor actor, int ticketId, bool paidNow, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("اعتماد الصيانة من صلاحية المالك أو المدير فقط.", "forbidden");
        var t = await _db.MaintenanceTickets.FirstOrDefaultAsync(x => x.Id == ticketId, ct);
        if (t is null) return OperationResult.Fail("التذكرة غير موجودة.", "not_found");
        if (t.ApprovalStatus == 2) return OperationResult.Fail("التذكرة معتمدة بالفعل.", "already_approved");
        if (t.Status == MaintenanceTicketStatus.Closed) return OperationResult.Fail("التذكرة مغلقة.", "closed");
        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == t.BusId, ct);
        if (bus is null) return OperationResult.Fail("الحافلة غير موجودة.", "not_found");

        var cashCode = AccountingService.OfficeCashCode(t.OfficeId);
        if (paidNow && !await _db.Accounts.AnyAsync(a => a.Code == cashCode, ct))
        {
            var officeName = await _db.Offices.AsNoTracking().Where(o => o.Id == t.OfficeId).Select(o => o.Name).FirstOrDefaultAsync(ct);
            _db.Accounts.Add(new Account
            {
                Code = cashCode, Name = "خزينة " + (officeName ?? ("مكتب " + t.OfficeId)),
                Type = "asset", Nature = "dr", IsActive = true, CreatedAtUtc = _clock.UtcNow
            });
            await _db.SaveChangesAsync(ct);
        }
        var credit = paidNow ? cashCode : "2010";
        var lines = new List<(string Code, decimal Debit, decimal Credit, string? Memo)>();
        if (t.LaborCost > 0) lines.Add(("5020", t.LaborCost, 0m, $"صيانة دورية — أجرة — {bus.Number}"));
        if (t.PartsCost > 0) lines.Add(("5030", t.PartsCost, 0m, $"صيانة دورية — قطع — {bus.Number}"));
        if (lines.Count == 0) lines.Add(("5020", 0.01m, 0m, "قيد رمزي — لا تكلفة"));
        var total = lines.Sum(l => l.Debit);
        lines.Add((credit, 0m, total, paidNow ? $"دفع نقدي — {bus.Number}" : "آجل على الموردين"));

        var accounting = new AccountingService(_db, _clock, _audit, new SettingsService(_db));
        var entry = await accounting.AddEntryAsync(actor, Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd"),
            $"صيانة دورية {t.MaintType} — حافلة {bus.Number} — تذكرة {t.Number}", lines, t.OfficeId, ct);
        if (!entry.Succeeded) return OperationResult.Fail(entry.Error, entry.Code);
        // مركز التكلفة = مركز تكلفة المركبة (البند ٥: مراكز تكلفة لكل عربية).
        var je = await _db.JournalEntries.FirstOrDefaultAsync(e => e.Id == entry.Value!.Id, ct);
        if (je is not null && !string.IsNullOrWhiteSpace(bus.CostCenter)) je.CostCenter = bus.CostCenter!.Trim();

        t.ApprovalStatus = 2;
        t.ApprovedByUserId = actor.UserId;
        t.ApprovedAtUtc = _clock.UtcNow;
        t.JournalEntryId = entry.Value!.Id;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "اعتماد صيانة دورية", "MaintenanceTicket", t.Id.ToString(),
            $"تذكرة {t.Number} — حافلة {bus.Number} — قيد {entry.Value.Reference} بمبلغ {Fmt.Money(total)} — مركز التكلفة {bus.CostCenter ?? "—"}");
        return OperationResult.Ok();
    }

    public async Task<OperationResult> RejectAsync(Actor actor, int ticketId, string? reason, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("رفض الصيانة من صلاحية المالك أو المدير فقط.", "forbidden");
        var t = await _db.MaintenanceTickets.FirstOrDefaultAsync(x => x.Id == ticketId, ct);
        if (t is null) return OperationResult.Fail("التذكرة غير موجودة.", "not_found");
        if (t.ApprovalStatus == 2) return OperationResult.Fail("التذكرة معتمدة — لا تُرفض بعد الاعتماد.", "approved");
        t.ApprovalStatus = 3;
        t.Note = ((t.Note ?? string.Empty) + (string.IsNullOrWhiteSpace(reason) ? "" : $" · رفض: {reason!.Trim()}")).Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "رفض صيانة دورية", "MaintenanceTicket", t.Id.ToString(), $"تذكرة {t.Number} رُفضت — {reason}");
        return OperationResult.Ok();
    }

    /// <summary>
    /// قيد صرف قطع الغيار — يُنشأ من النظام تلقائيًا (لا يعتمد على صلاحية الموظف):
    /// مدين 5030 «قطع غيار» · دائن 1130 «مخزون قطع الغيار». يُضاف لنفس الحفظة فيصير الصرف والقيد شيئًا واحدًا:
    /// إن فشل أحدهما لا يقع الآخر (لا صرف بلا قيد).
    /// </summary>
    private void PostPartsEntry(Actor actor, MaintenanceTicket ticket, string memo, decimal amount, bool reverse)
    {
        if (amount <= 0) return;
        var entry = new JournalEntry
        {
            EntryDate = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd"),
            CreatedAtUtc = _clock.UtcNow,
            Memo = memo,
            SourceType = "maintenance",
            SourceId = ticket.Id.ToString(),
            OfficeId = ticket.OfficeId,
            CreatedBy = actor.UserName,
            // مرجع القيد = رقم تذكرة الصيانة، فيُتتبَّع القيد من اليومية إلى التذكرة مباشرة.
            Reference = ticket.Number
        };
        _db.JournalEntries.Add(entry);
        var debit = reverse ? "1130" : "5030";
        var credit = reverse ? "5030" : "1130";
        entry.Lines.Add(new JournalLine { AccountCode = debit, Debit = amount, Credit = 0m, Memo = memo });
        entry.Lines.Add(new JournalLine { AccountCode = credit, Debit = 0m, Credit = amount, Memo = memo });
    }

    public async Task<OperationResult> AddPartAsync(Actor actor, int ticketId, int partId, int quantity, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("إدارة الأسطول من صلاحية المالك أو المدير فقط.", "forbidden");
        if (quantity <= 0) return OperationResult.Fail("الكمية يجب أن تكون أكبر من صفر.", "invalid_qty");
        var ticket = await _db.MaintenanceTickets.FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return OperationResult.Fail("التذكرة غير موجودة.", "not_found");
        if (ticket.Status == MaintenanceTicketStatus.Closed) return OperationResult.Fail("التذكرة مغلقة — لا تُصرف لها قطع.", "closed");
        var part = await _db.Parts.FirstOrDefaultAsync(p => p.Id == partId, ct);
        if (part is null) return OperationResult.Fail("القطعة غير موجودة.", "part_not_found");
        if (part.Quantity < quantity)
            return OperationResult.Fail($"المتاح من «{part.Name}» {part.Quantity} فقط.", "no_stock");

        var now = _clock.UtcNow;
        part.Quantity -= quantity;
        _db.PartMoves.Add(new PartMove
        {
            PartId = part.Id,
            Quantity = quantity,
            Type = "out",
            Note = $"صرف على تذكرة صيانة {ticket.Number}",
            AtUtc = now,
            UserId = actor.UserId
        });
        _db.MaintenanceTicketParts.Add(new MaintenanceTicketPart
        {
            TicketId = ticket.Id,
            PartId = part.Id,
            PartName = part.Name,
            Quantity = quantity,
            UnitPrice = part.UnitPrice,
            AtUtc = now,
            UserId = actor.UserId,
            WarrantyUntilUtc = part.WarrantyMonths > 0 ? now.AddMonths(part.WarrantyMonths) : null
        });
        var lineAmount = decimal.Round(part.UnitPrice * quantity, 2);
        ticket.PartsCost = decimal.Round(ticket.PartsCost + lineAmount, 2);
        // القيد في نفس الحفظة: إن فشل القيد لا يُصرف شيء، وإن صُرف شيء فله قيد.
        PostPartsEntry(actor, ticket, $"صرف قطعة {part.Name} × {quantity} — تذكرة صيانة {ticket.Number}", lineAmount, reverse: false);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "صرف قطعة على تذكرة صيانة", "MaintenanceTicket", ticket.Id.ToString(),
            $"تذكرة {ticket.Number} — {part.Name} × {quantity} — {Fmt.Money(lineAmount)} — المتاح بعد الصرف {part.Quantity} — القيد: مدين 5030 / دائن 1130");
        return OperationResult.Ok();
    }

    /// <summary>إرجاع قطعة مصروفة: تُعاد للمخزون ويُخصم سطرها من التذكرة (قبل الإغلاق).</summary>
    public async Task<OperationResult> ReturnPartAsync(Actor actor, int lineId, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("إدارة الأسطول من صلاحية المالك أو المدير فقط.", "forbidden");
        var line = await _db.MaintenanceTicketParts.FirstOrDefaultAsync(l => l.Id == lineId, ct);
        if (line is null) return OperationResult.Fail("السطر غير موجود.", "not_found");
        var ticket = await _db.MaintenanceTickets.FirstOrDefaultAsync(t => t.Id == line.TicketId, ct);
        if (ticket is null) return OperationResult.Fail("التذكرة غير موجودة.", "not_found");
        if (ticket.Status == MaintenanceTicketStatus.Closed) return OperationResult.Fail("التذكرة مغلقة.", "closed");
        var part = await _db.Parts.FirstOrDefaultAsync(p => p.Id == line.PartId, ct);
        if (part is not null)
        {
            part.Quantity += line.Quantity;
            _db.PartMoves.Add(new PartMove
            {
                PartId = part.Id, Quantity = line.Quantity, Type = "in",
                Note = $"إرجاع من تذكرة صيانة {ticket.Number}", AtUtc = _clock.UtcNow, UserId = actor.UserId
            });
        }
        var backAmount = decimal.Round(Math.Min(line.LineTotal, ticket.PartsCost), 2);
        ticket.PartsCost = decimal.Round(Math.Max(0m, ticket.PartsCost - line.LineTotal), 2);
        // قيد عكسي جديد (لا حذف القيد الأول): مدين 1130 / دائن 5030.
        PostPartsEntry(actor, ticket, $"إرجاع قطعة {line.PartName} × {line.Quantity} — تذكرة صيانة {ticket.Number}", backAmount, reverse: true);
        _db.MaintenanceTicketParts.Remove(line);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إرجاع قطعة من تذكرة صيانة", "MaintenanceTicket", ticket.Id.ToString(),
            $"تذكرة {ticket.Number} — {line.PartName} × {line.Quantity} أُعيدت للمخزون");
        return OperationResult.Ok();
    }

    /// <summary>بدء العمل على تذكرة مفتوحة: تصبح «قيد العمل» (بين مفتوحة ومنجزة).</summary>
    public async Task<OperationResult> StartAsync(Actor actor, int ticketId, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("بدء العمل من صلاحية إدارة الأسطول.", "forbidden");
        var ticket = await _db.MaintenanceTickets.FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return OperationResult.Fail("التذكرة غير موجودة.", "not_found");
        if (ticket.Status == MaintenanceTicketStatus.Closed) return OperationResult.Fail("التذكرة منجزة بالفعل.", "closed");
        if (ticket.Status == MaintenanceTicketStatus.InProgress) return OperationResult.Ok();
        ticket.Status = MaintenanceTicketStatus.InProgress;
        _audit.Log(actor, "بدء عمل صيانة", "MaintenanceTicket", ticket.Number, "التذكرة صارت «قيد العمل».");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> CloseAsync(Actor actor, int ticketId, string? note, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult.Fail("إدارة الأسطول من صلاحية المالك أو المدير فقط.", "forbidden");
        var ticket = await _db.MaintenanceTickets.FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return OperationResult.Fail("التذكرة غير موجودة.", "not_found");
        if (ticket.Status == MaintenanceTicketStatus.Closed) return OperationResult.Fail("التذكرة مغلقة بالفعل.", "already_closed");
        // تذكرة دورية بلا اعتماد لا تُغلق (البند ١٥: الموافقة قبل الإتمام).
        if (ticket.IsScheduled && ticket.ApprovalStatus != 2)
            return OperationResult.Fail("تذكرة صيانة دورية تحتاج اعتمادًا قبل الإغلاق.", "not_approved");
        // الدفعة هـ: فوق مبلغ يحدده المالك لا يُغلق الأمر إلا باعتماد المالك نفسه.
        var thresholdRaw = (await new SettingsService(_db).AllAsync(ct)).TryGetValue(MaintenancePolicy.OwnerApprovalKey, out var tv) ? tv : null;
        var threshold = MaintenancePolicy.ParseLimit(thresholdRaw);
        if (MaintenancePolicy.NeedsOwnerApproval(ticket.TotalCost, threshold) && actor.Role != Role.Owner)
            return OperationResult.Fail(
                $"تكلفة هذا الأمر {Fmt.Money(ticket.TotalCost)} تتجاوز حد اعتماد المالك ({Fmt.Money(threshold)}) — لا يُغلق إلا باعتماده.",
                "needs_owner_approval");
        // البند ٦ (أمر المالك ٢٨ ديسمبر): لا يُغلق أمر الشغل بلا تكلفة فعلية وقطعة مسجَّلة، أو بسبب مكتوب.
        var written = !string.IsNullOrWhiteSpace(note) || !string.IsNullOrWhiteSpace(ticket.Note);
        var hasCost = ticket.TotalCost > 0m;
        var hasParts = await _db.MaintenanceTicketParts.AnyAsync(l => l.TicketId == ticket.Id, ct);
        if (!hasCost && !written)
            return OperationResult.Fail(
                "لا يُغلق أمر الشغل بلا تكلفة فعلية (أجرة أو قطعة أو فاتورة) — أو اكتب سببًا مكتوبًا للإغلاق.",
                "close_needs_cost_or_reason");
        if (hasCost && !hasParts && !written)
            return OperationResult.Fail(
                "التكلفة مسجَّلة بلا قطعة ولا سبب مكتوب — اكتب ما تمّ في الأمر ثم أغلقه.",
                "close_needs_parts_or_reason");
        ticket.Status = MaintenanceTicketStatus.Closed;
        ticket.ClosedAtUtc = _clock.UtcNow;
        ticket.ClosedByUserId = actor.UserId;
        if (!string.IsNullOrWhiteSpace(note)) ticket.Note = note!.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إغلاق تذكرة صيانة", "MaintenanceTicket", ticket.Id.ToString(),
            $"تذكرة {ticket.Number} أُغلقت — أجرة {Fmt.Money(ticket.LaborCost)} + قطع {Fmt.Money(ticket.PartsCost)} = {Fmt.Money(ticket.TotalCost)}");
        return OperationResult.Ok();
    }


    /// <summary>
    /// البند ١٤: فاتورة صيانة أو مصروف آخر يحمل التكلفة ويَرتبط بالتذكرة.
    /// يُرحَّل قيدًا متوازنًا (مدين حساب المصروف / دائن خزينة المكتب إن دُفع الآن، أو الموردون إن كان آجلًا)،
    /// وتُضاف قيمته إلى تكلفة التذكرة (DocsCost) وتظهر في إجماليها.
    /// </summary>
    public async Task<OperationResult<MaintenanceCostDoc>> AddCostDocAsync(Actor actor, int? ticketId, int busId,
        string? kind, string? docDate, decimal amount, string? accountCode, bool paidNow, int? supplierId,
        string? supplierName, string? note, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<MaintenanceCostDoc>.Fail("إدارة الأسطول من صلاحية المالك أو المدير فقط.", "forbidden");
        amount = decimal.Round(Math.Max(0m, amount), 2);
        if (amount <= 0) return OperationResult<MaintenanceCostDoc>.Fail("المبلغ مطلوب وأكبر من صفر.", "invalid_amount");
        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == busId, ct);
        if (bus is null) return OperationResult<MaintenanceCostDoc>.Fail("الحافلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(bus.OfficeId)) return OperationResult<MaintenanceCostDoc>.Fail("هذه الحافلة تتبع مكتبًا آخر.", "forbidden");
        MaintenanceTicket? ticket = null;
        if (ticketId is > 0)
        {
            ticket = await _db.MaintenanceTickets.FirstOrDefaultAsync(t => t.Id == ticketId, ct);
            if (ticket is null) return OperationResult<MaintenanceCostDoc>.Fail("التذكرة غير موجودة.", "not_found");
            if (ticket.BusId != bus.Id) return OperationResult<MaintenanceCostDoc>.Fail("التذكرة لحافلة أخرى.", "mismatch");
        }
        var acc = MaintenanceCostDoc.Accounts.Any(a => a.Code == accountCode) ? accountCode! : "5020";
        var now = _clock.UtcNow;
        var isInvoice = (kind ?? "invoice").Trim().ToLowerInvariant() != "expense";
        var number = $"{(isInvoice ? "MI" : "ME")}-{Fmt.ToCairo(now):yyyyMMdd}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";
        var date = string.IsNullOrWhiteSpace(docDate) ? Fmt.ToCairo(now).ToString("yyyy-MM-dd") : docDate!.Trim();

        // القيد: مدين المصروف / دائن خزينة المكتب (مدفوع) أو الموردون (آجل).
        var cashCode = AccountingService.OfficeCashCode(bus.OfficeId);
        // حساب خزينة المكتب في الدليل: يُنشأ عند أول ترحيل إن لم يكن موجودًا (كما تفعل بقية الخدمات).
        if (paidNow && !await _db.Accounts.AnyAsync(a => a.Code == cashCode, ct))
        {
            var officeName = await _db.Offices.AsNoTracking().Where(o => o.Id == bus.OfficeId).Select(o => o.Name).FirstOrDefaultAsync(ct);
            _db.Accounts.Add(new Account
            {
                Code = cashCode, Name = "خزينة " + (officeName ?? ("مكتب " + bus.OfficeId)),
                Type = "asset", Nature = "dr", IsActive = true, CreatedAtUtc = now
            });
            await _db.SaveChangesAsync(ct);
        }
        var creditCode = paidNow ? cashCode : "2010";
        var lines = new List<(string Code, decimal Debit, decimal Credit, string? Memo)>
        {
            (acc, amount, 0m, $"{(isInvoice ? "فاتورة صيانة" : "مصروف صيانة")} {number} — {bus.Number}"),
            (creditCode, 0m, amount, paidNow ? $"دفع نقدي — {bus.Number}" : "آجل على الموردين")
        };
        var accounting = new AccountingService(_db, _clock, _audit, new SettingsService(_db));
        var entry = await accounting.AddEntryAsync(actor, date, $"{(isInvoice ? "فاتورة صيانة" : "مصروف صيانة")} {number} — حافلة {bus.Number}"
            + (ticket is null ? "" : $" — تذكرة {ticket.Number}"), lines, bus.OfficeId, ct);
        if (!entry.Succeeded) return OperationResult<MaintenanceCostDoc>.Fail(entry.Error, entry.Code);

        var doc = new MaintenanceCostDoc
        {
            Number = number,
            Kind = isInvoice ? "invoice" : "expense",
            DocDate = date,
            TicketId = ticket?.Id,
            BusId = bus.Id,
            OfficeId = bus.OfficeId,
            SupplierId = supplierId is > 0 ? supplierId : null,
            SupplierName = string.IsNullOrWhiteSpace(supplierName) ? null : supplierName!.Trim(),
            Amount = amount,
            AccountCode = acc,
            PaidNow = paidNow,
            JournalEntryId = entry.Value!.Id,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            CreatedAtUtc = now,
            CreatedByUserId = actor.UserId
        };
        _db.MaintenanceCostDocs.Add(doc);
        if (ticket is not null)
        {
            ticket.DocsCost = decimal.Round(ticket.DocsCost + amount, 2);
        }
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, isInvoice ? "فاتورة صيانة" : "مصروف صيانة", "MaintenanceCostDoc", doc.Id.ToString(),
            $"{number} — حافلة {bus.Number}" + (ticket is null ? "" : $" — تذكرة {ticket.Number}")
            + $" — {Fmt.Money(amount)} — {(paidNow ? "مدفوع من خزينة المكتب" : "آجل على الموردين")} — قيد {entry.Value.Reference}");
        return OperationResult<MaintenanceCostDoc>.Ok(doc);
    }

    public async Task<IReadOnlyList<MaintenanceCostDoc>> ListCostDocsAsync(Actor actor, int? ticketId = null, CancellationToken ct = default)
    {
        var q = _db.MaintenanceCostDocs.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(d => d.OfficeId == oid);
        if (ticketId is > 0) q = q.Where(d => d.TicketId == ticketId);
        return await q.OrderByDescending(d => d.Id).Take(200).ToListAsync(ct);
    }

    /// <summary>
    /// التذاكر المفتوحة/قيد العمل لحافلات محددة — بنفس قاعدة الإخفاء التي في ListAsync.
    /// عيب أبلغ عنه المالك ٢٨ ديسمبر: صفحة «اليوم» كانت تحسب التذكرة الملغاة (المخفية) مفتوحة،
    /// فتُعلن الحافلة متوقفة وتُظهر تذكرة ملغاة. هذا المصدر الواحد يمنع الاختلاف بين الصفحتين.
    /// </summary>
    public async Task<IReadOnlyList<MaintenanceTicket>> OpenTicketsAsync(Actor actor, IReadOnlyCollection<int> busIds,
        CancellationToken ct = default)
    {
        if (busIds.Count == 0) return Array.Empty<MaintenanceTicket>();
        var q = _db.MaintenanceTickets.AsNoTracking()
            .Where(t => t.HiddenAtUtc == null && t.Status != MaintenanceTicketStatus.Closed && busIds.Contains(t.BusId));
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(t => t.OfficeId == oid);
        return await q.OrderBy(t => t.OpenedAtUtc).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<MaintenanceTicket>> ListAsync(Actor actor, int? busId = null,
        MaintenanceTicketStatus? status = null, CancellationToken ct = default)
    {
        var q = _db.MaintenanceTickets.AsNoTracking().Where(t => t.HiddenAtUtc == null).AsQueryable();
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(t => t.OfficeId == oid);
        if (busId is > 0) q = q.Where(t => t.BusId == busId);
        if (status is not null) q = q.Where(t => t.Status == status);
        var list = await q.OrderByDescending(t => t.Id).Take(200).ToListAsync(ct);
        if (list.Count == 0) return list;
        var ids = list.Select(t => t.Id).ToList();
        var parts = await _db.MaintenanceTicketParts.AsNoTracking().Where(p => ids.Contains(p.TicketId)).ToListAsync(ct);
        foreach (var t in list) t.Parts = parts.Where(p => p.TicketId == t.Id).OrderBy(p => p.Id).ToList();
        return list;
    }

    public sealed record BusTicketSummary(int BusId, int Tickets, int Open, int Closed, decimal Labor, decimal Parts, double AvgCloseDays, int InProgress = 0);

    /// <summary>تحليلات لكل مركبة (البند ١٧): عدد التذاكر ومفتوحها وتكلفتها ومتوسط أيام الإغلاق.</summary>
    public async Task<IReadOnlyList<BusTicketSummary>> SummaryAsync(Actor actor, CancellationToken ct = default)
    {
        var list = await ListAsync(actor, null, null, ct);
        return list.GroupBy(t => t.BusId)
            .Select(g =>
            {
                var closed = g.Where(t => t.Status == MaintenanceTicketStatus.Closed && t.ClosedAtUtc is not null).ToList();
                var avg = closed.Count == 0 ? 0d
                    : closed.Average(t => (t.ClosedAtUtc!.Value - t.OpenedAtUtc).TotalDays);
                return new BusTicketSummary(g.Key, g.Count(),
                    g.Count(t => t.Status == MaintenanceTicketStatus.Open),
                    closed.Count,
                    decimal.Round(g.Sum(t => t.LaborCost), 2),
                    decimal.Round(g.Sum(t => t.PartsCost), 2),
                    Math.Round(avg, 1),
                    g.Count(t => t.Status == MaintenanceTicketStatus.InProgress));
            })
            .OrderByDescending(s => s.Labor + s.Parts)
            .ToList();
    }


    public sealed record FaultSummary(string FaultType, int Tickets, int Open, int Closed, decimal Labor, decimal Parts, decimal Total, double AvgCloseDays, int InProgress = 0);

    public sealed record RepeatFault(int BusId, string BusNumber, string FaultType, int Count, DateTime LastAtUtc, string Advice, IReadOnlyList<DateTime>? Dates = null);

    /// <summary>
    /// البند ١٠: تكرار العطل — إذا تكرر العطل نفسه على الحافلة نفسها ثلاث مرات أو أكثر خلال ١٨٠ يومًا،
    /// فالنتيجة «استبدل لا تصلح» بدل إصلاح متكرر.
    /// </summary>
    public async Task<IReadOnlyList<RepeatFault>> RepeatFaultsAsync(Actor actor, int withinDays = 180, int threshold = 3, CancellationToken ct = default)
    {
        var since = _clock.UtcNow.AddDays(-Math.Abs(withinDays));
        var tickets = await ListAsync(actor, null, null, ct);
        var recent = tickets.Where(t => t.OpenedAtUtc >= since).ToList();
        if (recent.Count == 0) return Array.Empty<RepeatFault>();
        var buses = await _db.Buses.AsNoTracking().Select(b => new { b.Id, b.Number }).ToListAsync(ct);
        var numbers = buses.ToDictionary(b => b.Id, b => b.Number);
        return recent
            .GroupBy(t => new { t.BusId, Fault = string.IsNullOrWhiteSpace(t.FaultType) ? "عام" : t.FaultType!.Trim() })
            .Where(g => g.Count() >= threshold)
            .Select(g => new RepeatFault(g.Key.BusId, numbers.TryGetValue(g.Key.BusId, out var n) ? n : g.Key.BusId.ToString(),
                g.Key.Fault, g.Count(), g.Max(t => t.OpenedAtUtc),
                $"تكرر «{g.Key.Fault}» {g.Count()} مرات خلال {withinDays} يومًا — هذه الحافلة تحتاج فحصًا لا إصلاحًا",
                g.OrderBy(t => t.OpenedAtUtc).Select(t => t.OpenedAtUtc).ToList()))
            .OrderByDescending(r => r.Count)
            .ToList();
    }

    /// <summary>
    /// البند ٩: بلاغ عطل من الميدان (السائق أو المشرف) بزر واحد — يُفتح أمر شغل بلا اشتراط صلاحية إدارة الأسطول،
    /// ويُحفظ المرفق (صورة أو صوت) واسم المُبلِّغ، ويظهر للمسؤول في شاشة الصيانة فورًا.
    /// </summary>
    /// <summary>عتبة «التبليغ المبكر»: البلاغ قبل موعد الرحلة القادمة بهذا العدد من الساعات (قابل للتعديل بالكود).</summary>
    public const int EarlyReportHours = 12;

    /// <summary>تبليغ مبكر: أُبلغ عن العطل قبل رحلة قادمة للحافلة بـ١٢ ساعة أو أكثر.</summary>
    public static bool IsEarly(DateTime reportedAtUtc, DateTime? nextTripDepartureUtc, int hours = EarlyReportHours)
        => nextTripDepartureUtc is DateTime dep && (dep - reportedAtUtc).TotalHours >= hours;

    public async Task<OperationResult<MaintenanceTicket>> ReportFromFieldAsync(Actor actor, int busId, string? faultType,
        string? description, string? reportedByName, string? mediaPath, CancellationToken ct = default)
        => await ReportFromFieldAsync(actor, busId, faultType, description, reportedByName, mediaPath, null, ct);

    public async Task<OperationResult<MaintenanceTicket>> ReportFromFieldAsync(Actor actor, int busId, string? faultType,
        string? description, string? reportedByName, string? mediaPath, int? driverId, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ViewTrips))
            return OperationResult<MaintenanceTicket>.Fail("الإبلاغ متاح لمن يرى الرحلات (سائق أو مشرف أو إدارة).", "forbidden");
        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == busId, ct);
        if (bus is null) return OperationResult<MaintenanceTicket>.Fail("الحافلة غير موجودة.", "bus_not_found");
        if (!actor.CanAccessOffice(bus.OfficeId)) return OperationResult<MaintenanceTicket>.Fail("هذه الحافلة تتبع مكتبًا آخر.", "forbidden");
        var desc = (description ?? string.Empty).Trim();
        if (desc.Length < 5) return OperationResult<MaintenanceTicket>.Fail("اكتب وصف العطل (٥ أحرف على الأقل).", "invalid_description");

        var now = _clock.UtcNow;
        var number = $"MT-{Fmt.ToCairo(now):yyyyMMdd}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";
        var ticket = new MaintenanceTicket
        {
            Number = number,
            BusId = bus.Id,
            OfficeId = bus.OfficeId,
            FaultType = string.IsNullOrWhiteSpace(faultType) ? "عام" : faultType!.Trim(),
            Description = desc,
            ReportedByName = string.IsNullOrWhiteSpace(reportedByName) ? actor.UserName : reportedByName!.Trim(),
            ReportMediaPath = string.IsNullOrWhiteSpace(mediaPath) ? null : mediaPath,
            ReportedByDriverId = driverId is > 0 ? driverId : null,
            Status = MaintenanceTicketStatus.Open,
            OpenedAtUtc = now,
            CreatedByUserId = actor.UserId
        };
        _db.MaintenanceTickets.Add(ticket);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "بلاغ عطل من الميدان", "MaintenanceTicket", ticket.Id.ToString(),
            $"تذكرة {ticket.Number} — حافلة {bus.Number} — {ticket.FaultType} — {ticket.ReportedByName}"
            + (ticket.ReportMediaPath is null ? "" : " — بمرفق"));
        await _db.SaveChangesAsync(ct);
        return OperationResult<MaintenanceTicket>.Ok(ticket);
    }

    /// <summary>
    /// الدفعة ج: فتح أمر شغل من تنبيه الصيانة (وقائية مستحقة أو إطار مستحق أو قطع تحت الحد)
    /// بضغطة واحدة — التذكرة تُفتح باسم البند وسبب التنبيه، فلا يعيد المسؤول كتابة ما رآه.
    /// </summary>
    public async Task<OperationResult<MaintenanceTicket>> OpenFromAlertAsync(Actor actor, int busId, string? maintType,
        string? reason, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageMaintenance))
            return OperationResult<MaintenanceTicket>.Fail("فتح أمر الشغل من صلاحية مسؤول الصيانة.", "forbidden");
        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == busId, ct);
        if (bus is null) return OperationResult<MaintenanceTicket>.Fail("الحافلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(bus.OfficeId)) return OperationResult<MaintenanceTicket>.Fail("هذه الحافلة تتبع مكتبًا آخر.", "forbidden");

        var now = _clock.UtcNow;
        var type = string.IsNullOrWhiteSpace(maintType) ? "عام" : maintType!.Trim();
        var why = (reason ?? string.Empty).Trim();
        var ticket = new MaintenanceTicket
        {
            Number = $"MT-{Fmt.ToCairo(now):yyyyMMdd}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}",
            BusId = bus.Id,
            OfficeId = bus.OfficeId,
            FaultType = type,
            Description = why.Length == 0 ? $"من تنبيه الصيانة — {type}" : $"من تنبيه الصيانة — {why}",
            Status = MaintenanceTicketStatus.Open,
            OpenedAtUtc = now,
            CreatedByUserId = actor.UserId
        };
        _db.MaintenanceTickets.Add(ticket);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "فتح أمر شغل من تنبيه", "MaintenanceTicket", ticket.Id.ToString(),
            $"تذكرة {ticket.Number} — حافلة {bus.Number} — {type} — {why}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<MaintenanceTicket>.Ok(ticket);
    }

    /// <summary>
    /// الدفعة ج: «تم الإصلاح» من جوال الميكانيكي — يسجّل ملاحظته وصورة الإصلاح ووقته،
    /// ويحوّل التذكرة إلى «قيد العمل» لينظرها المسؤول ويغلقها بضوابطها. لا يغلق ولا يحذف.
    /// </summary>
    public async Task<OperationResult<MaintenanceTicket>> MarkRepairedAsync(Actor actor, int ticketId, string? note,
        string? mediaPath, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageMaintenance))
            return OperationResult<MaintenanceTicket>.Fail("«تم الإصلاح» من صلاحية مسؤول الصيانة أو الميكانيكي.", "forbidden");
        var t = await _db.MaintenanceTickets.FirstOrDefaultAsync(x => x.Id == ticketId, ct);
        if (t is null) return OperationResult<MaintenanceTicket>.Fail("التذكرة غير موجودة.", "not_found");
        if (t.Status == MaintenanceTicketStatus.Closed) return OperationResult<MaintenanceTicket>.Fail("التذكرة مغلقة بالفعل.", "closed");
        if (!actor.CanAccessOffice(t.OfficeId)) return OperationResult<MaintenanceTicket>.Fail("هذه التذكرة تتبع مكتبًا آخر.", "forbidden");

        t.RepairedAtUtc = _clock.UtcNow;
        t.RepairedByName = actor.UserName;
        if (!string.IsNullOrWhiteSpace(note)) t.RepairNote = note!.Trim();
        if (!string.IsNullOrWhiteSpace(mediaPath)) t.RepairMediaPath = mediaPath;
        if (t.Status == MaintenanceTicketStatus.Open) t.Status = MaintenanceTicketStatus.InProgress;
        _audit.Log(actor, "تم الإصلاح من الميدان", "MaintenanceTicket", t.Id.ToString(),
            $"تذكرة {t.Number} — أعلن الإصلاح {t.RepairedByName}"
            + (t.RepairMediaPath is null ? "" : " — بصورة")
            + (string.IsNullOrWhiteSpace(note) ? "" : $" — «{t.RepairNote}»"));
        await _db.SaveChangesAsync(ct);
        return OperationResult<MaintenanceTicket>.Ok(t);
    }

    /// <summary>
    /// إلغاء تذكرة صيانة بقيد عكسي (قرار المالك ٢٨ ديسمبر): لا محو لأمر شغل رُحّل قيده.
    /// يُنشأ قيد معاكس بنفس الحسابات والمبلغ، والتذكرة تخرج من القوائم موسومة، والأصل يبقى في الدفاتر.
    /// </summary>
    public async Task<OperationResult<MaintenanceTicket>> CancelWithReversalAsync(Actor actor, int ticketId, string? reason, CancellationToken ct = default)
    {
        if (actor.Role is not (Role.Owner or Role.Manager))
            return OperationResult<MaintenanceTicket>.Fail("إلغاء تذكرة صيانة بقيد عكسي من صلاحية المالك أو المدير.", "forbidden");
        var t = await _db.MaintenanceTickets.FirstOrDefaultAsync(x => x.Id == ticketId, ct);
        if (t is null) return OperationResult<MaintenanceTicket>.Fail("التذكرة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(t.OfficeId)) return OperationResult<MaintenanceTicket>.Fail("هذه التذكرة تتبع مكتبًا آخر.", "forbidden");
        if (t.HiddenAtUtc is not null && t.JournalEntryId is null)
            return OperationResult<MaintenanceTicket>.Fail("التذكرة ملغاة بالفعل.", "already_cancelled");

        var why = string.IsNullOrWhiteSpace(reason) ? "إلغاء تذكرة صيانة" : reason!.Trim();
        var reversed = 0m;
        if (t.JournalEntryId is int jeId)
        {
            var original = await _db.JournalEntries.AsNoTracking().Include(e => e.Lines).FirstOrDefaultAsync(e => e.Id == jeId, ct);
            if (original is not null && original.Lines.Count > 0)
            {
                var lines = original.Lines
                    .Select(l => (l.AccountCode, Debit: l.Credit, Credit: l.Debit, Memo: (string?)$"عكس — {l.Memo}"))
                    .ToList();
                var accounting = new AccountingService(_db, _clock, _audit, new SettingsService(_db));
                var rev = await accounting.AddEntryAsync(actor, Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd"),
                    $"قيد عكسي — إلغاء تذكرة صيانة {t.Number} — {why}", lines, t.OfficeId, ct);
                if (!rev.Succeeded) return OperationResult<MaintenanceTicket>.Fail(rev.Error, rev.Code);
                reversed = original.Lines.Sum(l => l.Debit);
            }
        }

        t.HiddenAtUtc = _clock.UtcNow;
        t.HiddenBy = actor.UserName;
        t.Note = string.IsNullOrWhiteSpace(t.Note) ? $"ملغاة: {why}" : $"{t.Note} · ملغاة: {why}";
        _audit.Log(actor, "إلغاء تذكرة صيانة بقيد عكسي", "MaintenanceTicket", t.Id.ToString(),
            $"تذكرة {t.Number} — السبب: {why} — " +
            (reversed > 0m ? $"قيد عكسي بمبلغ {Fmt.Money(reversed)}؛ الأصل محفوظ" : "بلا قيد مرحَّل (لا مال)") +
            " — التذكرة خرجت من القوائم وبقيت في السجل");
        await _db.SaveChangesAsync(ct);
        return OperationResult<MaintenanceTicket>.Ok(t);
    }

    /// <summary>إخفاء بلاغ من القوائم بلا حذف — المالك وحده، ويُسجَّل سطر تدقيق.</summary>
    public async Task<OperationResult<MaintenanceTicket>> HideReportAsync(Actor actor, int ticketId, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner) return OperationResult<MaintenanceTicket>.Fail("الإخفاء للمالك وحده.", "forbidden");
        var t = await _db.MaintenanceTickets.FirstOrDefaultAsync(x => x.Id == ticketId, ct);
        if (t is null) return OperationResult<MaintenanceTicket>.Fail("التذكرة غير موجودة.", "not_found");
        if (t.HiddenAtUtc is not null) return OperationResult<MaintenanceTicket>.Ok(t);
        t.HiddenAtUtc = _clock.UtcNow;
        t.HiddenBy = actor.UserName;
        _audit.Log(actor, "إخفاء بلاغ عطل", "MaintenanceTicket", t.Id.ToString(),
            $"تذكرة {t.Number} أُخفيت من القوائم — الصف باقٍ في السجل");
        await _db.SaveChangesAsync(ct);
        return OperationResult<MaintenanceTicket>.Ok(t);
    }

    /// <summary>إرجاع بلاغ مخفي إلى القوائم — المالك وحده.</summary>
    public async Task<OperationResult<MaintenanceTicket>> UnhideReportAsync(Actor actor, int ticketId, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner) return OperationResult<MaintenanceTicket>.Fail("الإظهار للمالك وحده.", "forbidden");
        var t = await _db.MaintenanceTickets.FirstOrDefaultAsync(x => x.Id == ticketId, ct);
        if (t is null) return OperationResult<MaintenanceTicket>.Fail("التذكرة غير موجودة.", "not_found");
        if (t.HiddenAtUtc is null) return OperationResult<MaintenanceTicket>.Ok(t);
        t.HiddenAtUtc = null;
        t.HiddenBy = null;
        _audit.Log(actor, "إظهار بلاغ عطل", "MaintenanceTicket", t.Id.ToString(), $"تذكرة {t.Number} رجعت إلى القوائم");
        await _db.SaveChangesAsync(ct);
        return OperationResult<MaintenanceTicket>.Ok(t);
    }

    /// <summary>تقرير الأعطال (البند ١٧): تجميع التذاكر بنوع العطل — عددها ومفتوحها ومغلقها وتكلفتها ومتوسط أيام الإغلاق.</summary>
    public async Task<IReadOnlyList<FaultSummary>> FaultSummaryAsync(Actor actor, CancellationToken ct = default)
    {
        var list = await ListAsync(actor, null, null, ct);
        return list.GroupBy(t => string.IsNullOrWhiteSpace(t.FaultType) ? "عام" : t.FaultType!.Trim())
            .Select(g =>
            {
                var closed = g.Where(t => t.Status == MaintenanceTicketStatus.Closed && t.ClosedAtUtc is not null).ToList();
                var avg = closed.Count == 0 ? 0d : closed.Average(t => (t.ClosedAtUtc!.Value - t.OpenedAtUtc).TotalDays);
                return new FaultSummary(g.Key, g.Count(),
                    g.Count(t => t.Status == MaintenanceTicketStatus.Open),
                    closed.Count,
                    decimal.Round(g.Sum(t => t.LaborCost), 2),
                    decimal.Round(g.Sum(t => t.PartsCost), 2),
                    decimal.Round(g.Sum(t => t.TotalCost), 2),
                    Math.Round(avg, 1),
                    g.Count(t => t.Status == MaintenanceTicketStatus.InProgress));
            })
            .OrderByDescending(f => f.Total)
            .ToList();
    }

    /// <summary>تنبيهات: تذاكر مفتوحة منذ أكثر من ٣ أيام (البند ١٧).</summary>
    public async Task<IReadOnlyList<MaintenanceTicket>> StaleOpenAsync(Actor actor, int days = 3, CancellationToken ct = default)
    {
        var limit = _clock.UtcNow.AddDays(-Math.Max(1, days));
        return (await ListAsync(actor, null, MaintenanceTicketStatus.Open, ct)).Where(t => t.OpenedAtUtc <= limit).ToList();
    }
}
