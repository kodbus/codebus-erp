using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٢٢: طلبات تجديد الرخص والتأمين — تُفتح على حافلة أو مستند، وتُتابَع حتى الإنجاز،
/// وتحدّث تاريخ انتهاء المستند عند إدخال التاريخ الجديد.
/// </summary>
public class FleetRenewalTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, Actor Actor, Bus Bus, FleetService Fleet)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "RN1", Name = "مكتب تراخيص", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "rnOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "rnOwner", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "RN-BUS", SeatCapacity = 20, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        return (fx, db, actor, bus, fleet);
    }

    [Fact(DisplayName = "طلب تجديد يُفتح مفتوحًا ثم يُنجز ويُسجَّل تاريخه")]
    public async Task Request_opens_and_completes()
    {
        var (fx, db, actor, bus, fleet) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var r = (await fleet.CreateRenewalRequestAsync(actor, bus.Id, null, "رخصة حافلة", new DateTime(2026, 12, 31), "قبل الانتهاء")).Value!;
        Assert.Equal(RenewalStatus.Open, r.Status);
        Assert.Single(await fleet.ListRenewalRequestsAsync(actor));

        var done = await fleet.CompleteRenewalRequestAsync(actor, r.Id, new DateTime(2027, 12, 31), null);
        Assert.True(done.Succeeded, done.Error);
        var after = (await fleet.ListRenewalRequestsAsync(actor)).First(x => x.Id == r.Id);
        Assert.Equal(RenewalStatus.Done, after.Status);
        Assert.NotNull(after.DoneAtUtc);
        Assert.Equal(new DateTime(2027, 12, 31), after.NewExpiry);
        Assert.False((await fleet.CompleteRenewalRequestAsync(actor, r.Id, null, null)).Succeeded); // لا إنجاز مرتين
    }

    [Fact(DisplayName = "إنجاز طلب مرتبط بمستند يحدّث تاريخ انتهاء المستند نفسه")]
    public async Task Completing_updates_the_linked_document_expiry()
    {
        var (fx, db, actor, bus, fleet) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var doc = (await fleet.SaveDocumentAsync(actor, 0, new FleetDocumentRequest
        {
            OwnerType = "bus", OwnerId = bus.Id, Kind = "تأمين حافلة", Number = "INS-1",
            ExpiresAt = "2026-12-20"
        })).Value!;
        var r = (await fleet.CreateRenewalRequestAsync(actor, bus.Id, doc.Id, null, null, null)).Value!;
        Assert.Equal("تأمين حافلة", r.Kind);
        Assert.Equal(new DateTime(2026, 12, 20), r.CurrentExpiry);

        Assert.True((await fleet.CompleteRenewalRequestAsync(actor, r.Id, new DateTime(2027, 12, 20), null)).Succeeded);
        var updated = await db.FleetDocuments.AsNoTracking().FirstAsync(d => d.Id == doc.Id);
        Assert.Equal(new DateTime(2027, 12, 20), updated.ExpiresAt);
    }
}

/// <summary>البند ٢٠: مصروف ترخيص يُسجَّل مصروفًا على حافلته ويُقيَّد على خزينة مكتبها.</summary>
public class LicenceExpenseTests
{
    [Fact(DisplayName = "مصروف ترخيص: يُسجَّل بفئة «تراخيص» وحركة خزينة على مكتب الحافلة")]
    public async Task Licence_expense_is_recorded_and_posted()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        var db = await fx.CreateAsync();
        await using var _db = db;
        var office = new Office { Code = "LX1", Name = "مكتب ترخيص", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "lxOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "lxOwner", Role.Owner, "اختبار");
        await new AccountService(db, fx.Clock).SeedAsync(actor);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "LX-BUS", SeatCapacity = 20, BusType = "مكيفة", OfficeId = office.Id })).Value!;

        var expenses = new ExpenseService(db, fx.Clock, audit);
        var r = await expenses.AddAsync(actor, bus.OfficeId, "تراخيص", 850m, $"رخصة — حافلة {bus.Number}", bus.Id);
        Assert.True(r.Succeeded, r.Error);
        var saved = await db.Expenses.AsNoTracking().FirstAsync(e => e.Id == r.Value!.Id);
        Assert.Equal("تراخيص", saved.Category);
        Assert.Equal(bus.Id, saved.BusId);
        Assert.Equal(office.Id, saved.OfficeId);
        var movement = await db.TreasuryTransactions.AsNoTracking().FirstAsync(t => t.Id == saved.TreasuryTransactionId);
        Assert.Equal(office.Id, movement.OfficeId);
        Assert.Equal(850m, movement.Amount);
        Assert.Contains("تراخيص", ExpenseService.Categories);
    }
}

/// <summary>البند ٢١: وثيقة تأمين بأقساطها — التوزيع بالقروش الصحيحة والسداد يسجّل مصروفًا.</summary>
public class InsuranceInstallmentTests
{
    [Fact(DisplayName = "أقساط التأمين: التوزيع يساوي الإجمالي بالضبط، والسداد يسجّل مصروفًا على مكتب الحافلة")]
    public async Task Installments_split_exactly_and_payment_records_expense()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        var db = await fx.CreateAsync();
        await using var _db = db;
        var office = new Office { Code = "IN1", Name = "مكتب تأمين", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "inOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "inOwner", Role.Owner, "اختبار");
        await new AccountService(db, fx.Clock).SeedAsync(actor);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "IN-BUS", SeatCapacity = 20, BusType = "مكيفة", OfficeId = office.Id })).Value!;

        var pol = (await fleet.CreateInsurancePolicyAsync(actor, bus.Id, "مصر للتأمين", "P-1",
            new DateTime(2027, 1, 1), new DateTime(2027, 12, 31), 1000m, 3, null)).Value!;
        Assert.Equal(3, pol.Installments.Count);
        Assert.Equal(1000m, pol.Installments.Sum(i => i.Amount)); // 333.33 + 333.33 + 333.34
        Assert.Equal(333.34m, pol.Installments.Last().Amount);

        var inDb = await db.FleetInsurancePolicies.AsNoTracking().CountAsync();
        Assert.True(inDb >= 1, $"الوثيقة لم تُحفظ — العدد في القاعدة {inDb}");
        var listed = await fleet.ListInsurancePoliciesAsync(actor);
        Assert.True(listed.Count >= 1, $"القائمة فارغة — actor.OfficeId={actor.OfficeId} seesAll={actor.SeesAllOffices}");
        var first = listed.First(p => p.Id == pol.Id).Installments.OrderBy(i => i.Seq).First();
        var pay = await fleet.PayInsuranceInstallmentAsync(actor, first.Id, null);
        Assert.True(pay.Succeeded, pay.Error);
        var after = (await fleet.ListInsurancePoliciesAsync(actor)).First(p => p.Id == pol.Id);
        Assert.Equal(333.33m, after.PaidTotal);
        Assert.Equal(666.67m, after.RemainingTotal);
        var paidInst = after.Installments.First(i => i.Seq == 1);
        Assert.NotNull(paidInst.ExpenseId);
        var exp = await db.Expenses.AsNoTracking().FirstAsync(e => e.Id == paidInst.ExpenseId);
        Assert.Equal("تراخيص", exp.Category);
        Assert.Equal(333.33m, exp.Amount);
        Assert.Equal(office.Id, exp.OfficeId);
        Assert.False((await fleet.PayInsuranceInstallmentAsync(actor, first.Id, null)).Succeeded); // لا سداد مرتين
    }
}
