using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// تسوية فرق المطابقة (قرار المالك ٢٥ ديسمبر): طلب بسبب مكتوب ومبلغ وحسابين، ولا يُرحَّل قيده إلا بموافقة المالك،
/// والفرق يبقى ظاهرًا حتى الاعتماد. لا تصحيح تلقائي ولا حساب جديد.
/// </summary>
public class ReconSettlementTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office Office, Actor Owner, Actor Manager,
        AccountingService Accounting, ReconSettlementService Svc);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "RS", Name = "مكتب التسوية", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "rsOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var manager = new AppUser { UserName = "rsManager", FullName = "مدير", PasswordHash = "x", Role = Role.Manager, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.AddRange(owner, manager);
        await db.SaveChangesAsync();
        var ownerActor = new Actor(owner.Id, "rsOwner", Role.Owner, "اختبار");
        await new AccountService(db, fx.Clock).SeedAsync(ownerActor);

        // حركة خزينة ١٠٩٠ بلا قيد مقابل (فرق ٣٥٠ مع ٧٤٠ في الدفتر) — كما في الحيّة.
        // تُدخل خامًا: أي صف يمرّ على DbContext يُرحَّل تلقائيًا، فلا يبقى فرق.
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO TreasuryTransactions (OccurredAtUtc,Direction,Amount,Category,Description,UserId,ReferenceNumber,OfficeId,Method) VALUES ({0},{1},{2},{3},{4},{5},{6},{7},{8})",
            fx.Clock.UtcNow.AddHours(-3).ToString("yyyy-MM-dd HH:mm:ss"), 1, "1090", "بيع تذكرة", "حركة الخزينة",
            owner.Id, "RS-BOX", office.Id, "cash");
        // الدفتر: نقدية ٧٤٠ فقط
        var entry = new JournalEntry
        {
            EntryDate = "2026-12-25", CreatedAtUtc = fx.Clock.UtcNow, Memo = "قيد الدفتر", SourceType = "manual",
            SourceId = "1", OfficeId = office.Id, CreatedBy = "اختبار", Reference = "JE-1"
        };
        entry.Lines.Add(new JournalLine { AccountCode = AccountingService.OfficeCashCode(office.Id), Debit = 740m, Credit = 0m, Memo = "نقدية" });
        entry.Lines.Add(new JournalLine { AccountCode = "4010", Debit = 0m, Credit = 740m, Memo = "إيراد" });
        db.JournalEntries.Add(entry);
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var settings = new SettingsService(db);
        return new Fx(fx, db, office, ownerActor,
            new Actor(manager.Id, "rsManager", Role.Manager, "اختبار", office.Id),
            new AccountingService(db, fx.Clock, audit, settings), new ReconSettlementService(db, audit, fx.Clock));
    }

    [Fact(DisplayName = "الفرق ٣٥٠ ظاهر في المطابقة، والطلب لا يُرحّل شيئًا، والمالك وحده يعتمده فيُرحَّل القيد ويُقفل الفرق")]
    public async Task Difference_Stays_Visible_Until_Owner_Approves()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var rows = await f.Accounting.ReconcileByOfficeAsync();
        var row = rows.Single(r => r.OfficeId == f.Office.Id);
        Assert.Equal(1090m, row.BoxMovement);
        Assert.Equal(740m, row.LedgerMovement);
        Assert.Equal(350m, row.Difference);

        var created = await f.Svc.CreateAsync(f.Owner, f.Office.Id, 350m, AccountingService.OfficeCashCode(f.Office.Id), "3020",
            "حركة خزينة قديمة بلا قيد");
        Assert.True(created.Succeeded, created.Error);
        var req = created.Value!;
        Assert.Equal("pending", req.Status);

        // الطلب المعلّق لا يُنشئ قيدًا، والفرق كما هو.
        var entriesBefore = await f.Ctx.JournalEntries.CountAsync();
        rows = await f.Accounting.ReconcileByOfficeAsync();
        Assert.Equal(350m, rows.Single(r => r.OfficeId == f.Office.Id).Difference);
        Assert.Equal(entriesBefore, await f.Ctx.JournalEntries.CountAsync());

        // المدير لا يعتمد — المالك فقط.
        Assert.False((await f.Svc.DecideAsync(f.Manager, req.Id, true, "موافق")).Succeeded);

        var approved = await f.Svc.DecideAsync(f.Owner, req.Id, true, "معتمد بعد المراجعة");
        Assert.True(approved.Succeeded, approved.Error);
        Assert.Equal("approved", approved.Value!.Status);
        Assert.NotNull(approved.Value.JournalEntryId);

        var je = await f.Ctx.JournalEntries.AsNoTracking().Include(e => e.Lines)
            .FirstAsync(e => e.Id == approved.Value.JournalEntryId);
        Assert.Equal(2, je.Lines.Count);
        Assert.Contains(je.Lines, l => l.AccountCode == AccountingService.OfficeCashCode(f.Office.Id) && l.Debit == 350m);
        Assert.Contains(je.Lines, l => l.AccountCode == "3020" && l.Credit == 350m);
        Assert.Equal(350m, je.Lines.Sum(l => l.Debit));

        // بعد الاعتماد: الفرق صار صفرًا.
        rows = await f.Accounting.ReconcileByOfficeAsync();
        Assert.Equal(0m, rows.Single(r => r.OfficeId == f.Office.Id).Difference);
    }

    [Fact(DisplayName = "لا يُقبل حساب غير موجود في الدليل، ولا سبب أقل من ٣ أحرف، ولا رفض بلا سبب")]
    public async Task Validation_Rules()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        Assert.False((await f.Svc.CreateAsync(f.Owner, f.Office.Id, 100m, "1010", "9999", "سبب واضح")).Succeeded);
        Assert.False((await f.Svc.CreateAsync(f.Owner, f.Office.Id, 100m, "1010", "3020", "لا")).Succeeded);
        Assert.False((await f.Svc.CreateAsync(f.Owner, f.Office.Id, 0m, "1010", "3020", "مبلغ صفر")).Succeeded);

        var ok = await f.Svc.CreateAsync(f.Owner, f.Office.Id, 100m, "1010", "3020", "فرق افتتاحي");
        Assert.True(ok.Succeeded, ok.Error);
        var rejected = await f.Svc.DecideAsync(f.Owner, ok.Value!.Id, false, "لا");
        Assert.False(rejected.Succeeded);
        Assert.Equal("reason_required", rejected.Code);
    }
}
