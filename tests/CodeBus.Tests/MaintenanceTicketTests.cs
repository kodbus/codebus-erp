using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// تذاكر الصيانة (البند ١٣ من قائمة الفجوات): مستند لكل مركبة — نوع العطل، الفني ووقته،
/// القطع المصروفة من المخزون، الأجرة، الحالة مفتوحة/مغلقة، وسجل وتحليلات لكل حافلة. بلا قيد محاسبي.
/// </summary>
public class MaintenanceTicketTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, Actor Actor, Bus Bus, Part Part, MaintenanceTicketService Svc)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "MT1", Name = "مكتب صيانة", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "mtOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "mtOwner", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "MT-BUS", SeatCapacity = 20, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var part = new Part { Name = "فلتر زيت", Code = "F1", Quantity = 10, UnitPrice = 120m, OfficeId = office.Id, IsActive = true };
        db.Parts.Add(part);
        await db.SaveChangesAsync();
        return (fx, db, actor, bus, part, new MaintenanceTicketService(db, fx.Clock, audit));
    }

    [Fact(DisplayName = "فتح تذكرة صيانة: رقم مستند وحالة مفتوحة وأجرة مسجَّلة")]
    public async Task Opening_a_ticket_creates_a_document()
    {
        var (fx, db, actor, bus, _, svc) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var r = await svc.CreateAsync(actor, new MaintenanceTicketService.TicketInput
        {
            BusId = bus.Id, FaultType = "فرامل", Description = "صوت عند الفرملة",
            TechnicianName = "محمود الفني", TechnicianAt = "2026-12-24 10:30", LaborCost = 200m
        });
        Assert.True(r.Succeeded, r.Error);
        var t = r.Value!;
        Assert.StartsWith("MT-", t.Number);
        Assert.Equal(MaintenanceTicketStatus.Open, t.Status);
        Assert.Equal(200m, t.LaborCost);
        Assert.Equal(200m, t.TotalCost);
        Assert.Equal(bus.OfficeId, t.OfficeId);
        Assert.NotNull(t.TechnicianAtUtc);
    }

    [Fact(DisplayName = "صرف قطعة: تُخصم من المخزون وتُسجَّل على التذكرة، والإرجاع يعيدها")]
    public async Task Issuing_a_part_deducts_stock_and_can_be_returned()
    {
        var (fx, db, actor, bus, part, svc) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var t = (await svc.CreateAsync(actor, new MaintenanceTicketService.TicketInput { BusId = bus.Id, FaultType = "زيت وفلاتر", LaborCost = 100m })).Value!;

        var add = await svc.AddPartAsync(actor, t.Id, part.Id, 2);
        Assert.True(add.Succeeded, add.Error);
        var p = await db.Parts.AsNoTracking().FirstAsync(x => x.Id == part.Id);
        Assert.Equal(8, p.Quantity);
        var move = await db.PartMoves.AsNoTracking().Where(m => m.PartId == part.Id).ToListAsync();
        Assert.Single(move);
        Assert.Equal("out", move[0].Type);
        Assert.Equal(2, move[0].Quantity);
        var after = (await svc.ListAsync(actor)).First(x => x.Id == t.Id);
        Assert.Single(after.Parts);
        Assert.Equal(240m, after.PartsCost);
        Assert.Equal(340m, after.TotalCost);

        var line = after.Parts[0];
        var ret = await svc.ReturnPartAsync(actor, line.Id);
        Assert.True(ret.Succeeded, ret.Error);
        Assert.Equal(10, (await db.Parts.AsNoTracking().FirstAsync(x => x.Id == part.Id)).Quantity);
        Assert.Equal(0m, (await svc.ListAsync(actor)).First(x => x.Id == t.Id).PartsCost);
    }

    [Fact(DisplayName = "لا صرف بعد الإغلاق، وإغلاق التذكرة يسجّل وقته")]
    public async Task Closing_locks_the_ticket()
    {
        var (fx, db, actor, bus, part, svc) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var t = (await svc.CreateAsync(actor, new MaintenanceTicketService.TicketInput { BusId = bus.Id, FaultType = "كهرباء", LaborCost = 50m })).Value!;
        Assert.True((await svc.AddPartAsync(actor, t.Id, part.Id, 1)).Succeeded);
        var close = await svc.CloseAsync(actor, t.Id, "تم الإصلاح");
        Assert.True(close.Succeeded, close.Error);
        var closed = (await svc.ListAsync(actor)).First(x => x.Id == t.Id);
        Assert.Equal(MaintenanceTicketStatus.Closed, closed.Status);
        Assert.NotNull(closed.ClosedAtUtc);
        Assert.Equal(170m, closed.TotalCost);

        var after = await svc.AddPartAsync(actor, t.Id, part.Id, 1);
        Assert.False(after.Succeeded);
        Assert.Equal("closed", after.Code);
    }

    [Fact(DisplayName = "تحليلات لكل مركبة: عدد التذاكر والمفتوح والتكلفة")]
    public async Task Summary_groups_by_bus()
    {
        var (fx, db, actor, bus, part, svc) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var t1 = (await svc.CreateAsync(actor, new MaintenanceTicketService.TicketInput { BusId = bus.Id, FaultType = "عام", LaborCost = 100m })).Value!;
        var t2 = (await svc.CreateAsync(actor, new MaintenanceTicketService.TicketInput { BusId = bus.Id, FaultType = "إطارات", LaborCost = 300m })).Value!;
        Assert.True((await svc.AddPartAsync(actor, t2.Id, part.Id, 1)).Succeeded);
        Assert.True((await svc.CloseAsync(actor, t2.Id, null)).Succeeded);

        var sum = (await svc.SummaryAsync(actor)).First(x => x.BusId == bus.Id);
        Assert.Equal(2, sum.Tickets);
        Assert.Equal(1, sum.Open);
        Assert.Equal(1, sum.Closed);
        Assert.Equal(400m, sum.Labor);
        Assert.Equal(120m, sum.Parts);
        Assert.NotNull(t1);
    }
}

/// <summary>
/// البند ١٤: فاتورة صيانة ومصروف آخر مستندان يحملان التكلفة ويَرتبطان بالتذكرة ويُرحَّلان قيدًا متوازنًا.
/// </summary>
public class MaintenanceCostDocTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, Actor Actor, Bus Bus, MaintenanceTicket Ticket, MaintenanceTicketService Svc)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "MD1", Name = "مكتب مستندات", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "mdOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "mdOwner", Role.Owner, "اختبار");
        await new AccountService(db, fx.Clock).SeedAsync(actor);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "MD-BUS", SeatCapacity = 20, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var svc = new MaintenanceTicketService(db, fx.Clock, audit);
        var ticket = (await svc.CreateAsync(actor, new MaintenanceTicketService.TicketInput { BusId = bus.Id, FaultType = "محرك", LaborCost = 100m })).Value!;
        return (fx, db, actor, bus, ticket, svc);
    }

    [Fact(DisplayName = "فاتورة صيانة مدفوعة: قيد متوازن على 5020 وخزينة المكتب وتُضاف لتكلفة التذكرة")]
    public async Task Invoice_posts_balanced_entry_and_adds_to_ticket_cost()
    {
        var (fx, db, actor, bus, ticket, svc) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var r = await svc.AddCostDocAsync(actor, ticket.Id, bus.Id, "invoice", "2026-12-24", 500m, "5020", true, null, "ورشة النور", null);
        Assert.True(r.Succeeded, r.Error);
        var doc = r.Value!;
        Assert.StartsWith("MI-", doc.Number);
        Assert.NotNull(doc.JournalEntryId);

        var lines = await db.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == doc.JournalEntryId).ToListAsync();
        Assert.Equal(2, lines.Count);
        Assert.Equal(500m, lines.Sum(l => l.Debit));
        Assert.Equal(500m, lines.Sum(l => l.Credit));
        Assert.Contains(lines, l => l.AccountCode == "5020" && l.Debit == 500m);
        Assert.Contains(lines, l => l.AccountCode == AccountingService.OfficeCashCode(bus.OfficeId) && l.Credit == 500m);

        var after = (await svc.ListAsync(actor)).First(t => t.Id == ticket.Id);
        Assert.Equal(500m, after.DocsCost);
        Assert.Equal(600m, after.TotalCost);
    }

    [Fact(DisplayName = "مصروف آجل: يُقيَّد على الموردين 2010 لا على الخزينة")]
    public async Task Unpaid_doc_credits_suppliers()
    {
        var (fx, db, actor, bus, ticket, svc) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var r = await svc.AddCostDocAsync(actor, ticket.Id, bus.Id, "expense", "2026-12-24", 120m, "5060", false, null, "مورد قطع", "زيارة فنية");
        Assert.True(r.Succeeded, r.Error);
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == r.Value!.JournalEntryId).ToListAsync();
        Assert.Contains(lines, l => l.AccountCode == "2010" && l.Credit == 120m);
        Assert.DoesNotContain(lines, l => l.AccountCode!.StartsWith("1010"));
        Assert.Equal(120m, (await svc.ListAsync(actor)).First(t => t.Id == ticket.Id).DocsCost);
    }

    [Fact(DisplayName = "مستند بلا تذكرة: يُرحَّل ويظهر في قائمة المستندات بلا تكلفة تذكرة")]
    public async Task Doc_without_ticket_is_allowed()
    {
        var (fx, db, actor, bus, ticket, svc) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var r = await svc.AddCostDocAsync(actor, null, bus.Id, "expense", "2026-12-24", 75m, "5030", true, null, null, "قطعة نقدية");
        Assert.True(r.Succeeded, r.Error);
        Assert.Null(r.Value!.TicketId);
        Assert.Single(await svc.ListCostDocsAsync(actor));
        Assert.Equal(0m, (await svc.ListAsync(actor)).First(t => t.Id == ticket.Id).DocsCost);
    }
}

/// <summary>البند ١٧: تقرير الأعطال مجمَّعًا بنوع العطل.</summary>
public class MaintenanceFaultReportTests
{
    [Fact(DisplayName = "تقرير الأعطال: تجميع بنوع العطل بعددها وتكلفتها ومتوسط أيام إغلاقها")]
    public async Task Fault_report_groups_by_type()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        var db = await fx.CreateAsync();
        await using var _db = db;
        var office = new Office { Code = "FR1", Name = "مكتب تقرير", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "frOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "frOwner", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "FR-BUS", SeatCapacity = 20, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var svc = new MaintenanceTicketService(db, fx.Clock, audit);
        var t1 = (await svc.CreateAsync(actor, new MaintenanceTicketService.TicketInput { BusId = bus.Id, FaultType = "فرامل", LaborCost = 100m })).Value!;
        var t2 = (await svc.CreateAsync(actor, new MaintenanceTicketService.TicketInput { BusId = bus.Id, FaultType = "فرامل", LaborCost = 50m })).Value!;
        var t3 = (await svc.CreateAsync(actor, new MaintenanceTicketService.TicketInput { BusId = bus.Id, FaultType = "محرك", LaborCost = 400m })).Value!;
        // قاعدة البند ٦ (٢٨ ديسمبر): الإغلاق بتكلفة بلا قطعة يحتاج بيانًا مكتوبًا.
        Assert.True((await svc.CloseAsync(actor, t1.Id, "ضُبطت الفرامل — لا قطع مطلوبة")).Succeeded);
        Assert.NotNull(t2); Assert.NotNull(t3);

        var report = await svc.FaultSummaryAsync(actor);
        var brakes = report.First(f => f.FaultType == "فرامل");
        Assert.Equal(2, brakes.Tickets);
        Assert.Equal(1, brakes.Closed);
        Assert.Equal(1, brakes.Open);
        Assert.Equal(150m, brakes.Labor);
        var engine = report.First(f => f.FaultType == "محرك");
        Assert.Equal(1, engine.Tickets);
        Assert.Equal(400m, engine.Total);
        Assert.Equal("محرك", report[0].FaultType); // الأعلى تكلفة أولًا
    }
}

/// <summary>
/// البند ١٥: تذكرة صيانة دورية — موافقة قبل الإغلاق، وقيد تلقائي عند الاعتماد بمركز تكلفة المركبة.
/// </summary>
public class ScheduledMaintenanceTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, Actor Actor, Bus Bus, MaintenanceTicketService Svc)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "SM1", Name = "مكتب دورية", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "smOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "smOwner", Role.Owner, "اختبار");
        await new AccountService(db, fx.Clock).SeedAsync(actor);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "SM-BUS", SeatCapacity = 20, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        bus.CostCenter = "CC-2616";
        db.Buses.Update(bus);
        await db.SaveChangesAsync();
        return (fx, db, actor, bus, new MaintenanceTicketService(db, fx.Clock, audit));
    }

    [Fact(DisplayName = "تذكرة دورية: تُفتح معلَّقة ولا تُغلق قبل الاعتماد")]
    public async Task Scheduled_ticket_needs_approval_before_close()
    {
        var (fx, db, actor, bus, svc) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var t = (await svc.CreateScheduledAsync(actor, bus.Id, "تغيير زيت", 200m, true, null)).Value!;
        Assert.True(t.IsScheduled);
        Assert.Equal("تغيير زيت", t.MaintType);
        Assert.Equal(1, t.ApprovalStatus);

        var close = await svc.CloseAsync(actor, t.Id, null);
        Assert.False(close.Succeeded);
        Assert.Equal("not_approved", close.Code);
    }

    [Fact(DisplayName = "الاعتماد يُرحّل قيدًا على 5020 و5030 بمركز تكلفة المركبة، ويسمح بالإغلاق بعده")]
    public async Task Approval_posts_entry_with_bus_cost_center()
    {
        var (fx, db, actor, bus, svc) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var part = new Part { Name = "فلتر هواء", Code = "P2", Quantity = 5, UnitPrice = 100m, OfficeId = bus.OfficeId, IsActive = true };
        db.Parts.Add(part);
        await db.SaveChangesAsync();

        var t = (await svc.CreateScheduledAsync(actor, bus.Id, "تغيير فلاتر", 150m, true, null)).Value!;
        Assert.True((await svc.AddPartAsync(actor, t.Id, part.Id, 2)).Succeeded); // 200 قطع

        var ok = await svc.ApproveAsync(actor, t.Id, paidNow: true);
        Assert.True(ok.Succeeded, ok.Error);

        var after = (await svc.ListAsync(actor)).First(x => x.Id == t.Id);
        Assert.Equal(2, after.ApprovalStatus);
        Assert.NotNull(after.JournalEntryId);
        var entry = await db.JournalEntries.AsNoTracking().FirstAsync(e => e.Id == after.JournalEntryId);
        Assert.Equal("CC-2616", entry.CostCenter);
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == entry.Id).ToListAsync();
        Assert.Contains(lines, l => l.AccountCode == "5020" && l.Debit == 150m);
        Assert.Contains(lines, l => l.AccountCode == "5030" && l.Debit == 200m);
        Assert.Contains(lines, l => l.AccountCode == AccountingService.OfficeCashCode(bus.OfficeId) && l.Credit == 350m);
        Assert.Equal(350m, lines.Sum(l => l.Debit));
        Assert.Equal(350m, lines.Sum(l => l.Credit));

        // الاعتماد مرة ثانية مرفوض، والإغلاق صار مسموحًا.
        Assert.False((await svc.ApproveAsync(actor, t.Id, true)).Succeeded);
        Assert.True((await svc.CloseAsync(actor, t.Id, null)).Succeeded);
    }

    [Fact(DisplayName = "الاعتماد الآجل يُقيَّد على الموردين 2010 لا على الخزينة")]
    public async Task Approval_on_credit_credits_suppliers()
    {
        var (fx, db, actor, bus, svc) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var t = (await svc.CreateScheduledAsync(actor, bus.Id, "فحص فرامل", 90m, false, null)).Value!;
        Assert.True((await svc.ApproveAsync(actor, t.Id, paidNow: false)).Succeeded);
        var entry = await db.JournalEntries.AsNoTracking().FirstAsync(e => e.SourceType == "manual" || e.Id == (db.MaintenanceTickets.First(x => x.Id == t.Id).JournalEntryId ?? 0));
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == entry.Id).ToListAsync();
        Assert.Contains(lines, l => l.AccountCode == "2010" && l.Credit == 90m);
        Assert.DoesNotContain(lines, l => l.AccountCode!.StartsWith("1010"));
    }
}
