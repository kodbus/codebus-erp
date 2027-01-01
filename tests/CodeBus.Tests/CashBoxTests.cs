using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>الخزائن المتعددة داخل المكتب: إضافة برصيد افتتاحي، رصيد محسوب، تحويل بينها، وتعطيل بدل الحذف.</summary>
public class CashBoxTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, Office office, Actor actor, CashBoxService boxes)> Setup()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "TH", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "own", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        var boxes = new CashBoxService(db, fx.Clock, audit);
        return (fx, db, office, new Actor(owner.Id, "own", Role.Owner, "اختبار"), boxes);
    }

    [Fact(DisplayName = "خزنة: تُضاف باسم حر ورصيد افتتاحي، ورصيدها = الافتتاحي + الداخل − الخارج")]
    public async Task Box_Opening_And_Balance()
    {
        var (fx, db, office, actor, boxes) = await Setup();
        await using var _ = fx;
        var created = await boxes.CreateAsync(actor, office.Id, "خزنة الوردية الصباحية", 500m, null);
        Assert.True(created.Succeeded, created.Error);
        var box = created.Value!;

        db.TreasuryTransactions.Add(new TreasuryTransaction
        {
            OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.In, Amount = 300m, Method = "cash",
            Category = "تحصيل", Description = "داخل", UserId = actor.UserId, OfficeId = office.Id, CashBoxId = box.Id
        });
        db.TreasuryTransactions.Add(new TreasuryTransaction
        {
            OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.Out, Amount = 120m, Method = "cash",
            Category = "وقود", Description = "خارج", UserId = actor.UserId, OfficeId = office.Id, CashBoxId = box.Id
        });
        await db.SaveChangesAsync();

        var line = Assert.Single(await boxes.ListAsync(office.Id));
        Assert.Equal(500m, line.Opening);
        Assert.Equal(300m, line.In);
        Assert.Equal(120m, line.Out);
        Assert.Equal(680m, line.Balance);

        Assert.Equal("duplicate_name", (await boxes.CreateAsync(actor, office.Id, "خزنة الوردية الصباحية", 0m, null)).Code);
        Assert.Equal("invalid_opening", (await boxes.CreateAsync(actor, office.Id, "خزنة ثالثة", -1m, null)).Code);
        Assert.Equal("account_not_found", (await boxes.CreateAsync(actor, office.Id, "خزنة رابعة", 0m, "9999")).Code);
    }

    [Fact(DisplayName = "خزنة: تعديل الاسم، والتعطيل بدل الحذف، والتحويل بين خزنتين صفّان لكل طريقة")]
    public async Task Rename_Disable_And_Transfer()
    {
        var (fx, db, office, actor, boxes) = await Setup();
        await using var _ = fx;
        var a = (await boxes.CreateAsync(actor, office.Id, "خزنة صباحية", 1000m, null)).Value!;
        var b = (await boxes.CreateAsync(actor, office.Id, "خزنة مسائية", 0m, null)).Value!;

        Assert.True((await boxes.RenameAsync(actor, a.Id, "خزنة الصباح")).Succeeded);
        Assert.Equal("خزنة الصباح", (await boxes.FindAsync(a.Id))!.Name);

        var moved = await boxes.TransferAsync(actor, a.Id, b.Id, 200m, 50m, 0m, "تسليم وردية");
        Assert.True(moved.Succeeded, moved.Error);

        var lines = await boxes.ListAsync(office.Id);
        Assert.Equal(750m, lines.Single(x => x.Box.Id == a.Id).Balance);
        Assert.Equal(250m, lines.Single(x => x.Box.Id == b.Id).Balance);

        var rows = await db.TreasuryTransactions.Where(t => t.Category == "تحويل بين الخزائن").ToListAsync();
        Assert.Equal(4, rows.Count);
        Assert.Equal(250m, rows.Where(r => r.Direction == LedgerDirection.Out).Sum(r => r.Amount));
        Assert.Equal(250m, rows.Where(r => r.Direction == LedgerDirection.In).Sum(r => r.Amount));

        Assert.Equal("same_box", (await boxes.TransferAsync(actor, a.Id, a.Id, 10m, 0m, 0m, null)).Code);
        Assert.Equal("insufficient", (await boxes.TransferAsync(actor, b.Id, a.Id, 9999m, 0m, 0m, null)).Code);

        Assert.True((await boxes.SetActiveAsync(actor, b.Id, false)).Succeeded);
        Assert.DoesNotContain(await boxes.ListAsync(office.Id), x => x.Box.Id == b.Id);
        Assert.Contains(await boxes.ListAsync(office.Id, true), x => x.Box.Id == b.Id);
        Assert.Equal("box_inactive", (await boxes.TransferAsync(actor, a.Id, b.Id, 10m, 0m, 0m, null)).Code);
    }
    [Fact(DisplayName = "الخزنة تُقيَّد عليها حركة الخزينة والمصروف، وتُرفض خزنة مكتب آخر")]
    public async Task Manual_Entry_And_Expense_Post_To_Box()
    {
        var (fx, db, office, actor, boxes) = await Setup();
        await using var _ = fx;
        var other = new Office { Code = "MX", Name = "مكتب آخر", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(other);
        await db.SaveChangesAsync();
        var box = (await boxes.CreateAsync(actor, office.Id, "خزنة الوردية المسائية", 0m, null)).Value!;
        var otherBox = (await boxes.CreateAsync(actor, other.Id, "خزنة المكتب الآخر", 0m, null)).Value!;

        var audit = new AuditService(db, fx.Clock);
        var treasury = new TreasuryService(db, fx.Clock, audit);
        var entry = await treasury.AddManualEntryAsync(actor, LedgerDirection.In, 100m, 50m, 0m, "تحصيل", "تحصيل مختلط", office.Id, box.Id);
        Assert.True(entry.Succeeded, entry.Error);
        Assert.Equal("bad_cash_box", (await treasury.AddManualEntryAsync(actor, LedgerDirection.In, 10m, 0m, 0m, "تحصيل", "خزنة مكتب آخر", office.Id, otherBox.Id)).Code);

        var line = Assert.Single(await boxes.ListAsync(office.Id));
        Assert.Equal(150m, line.Balance);

        var expenses = new ExpenseService(db, fx.Clock, audit);
        var exp = await expenses.AddAsync(actor, office.Id, "وقود", 60m, "سولار", null, box.Id);
        Assert.True(exp.Succeeded, exp.Error);
        Assert.Equal(90m, (await boxes.ListAsync(office.Id)).Single().Balance);
    }
    [Fact(DisplayName = "الرصيد الافتتاحي للخزنة: حركة خزينة داخل مرة واحدة، وقيد مدين نقدية المكتب / دائن 3010")]
    public async Task Opening_Balance_Posts_Movement_And_Capital_Entry()
    {
        var (fx, db, office, actor, boxes) = await Setup();
        await using var _ = fx;
        var created = await boxes.CreateAsync(actor, office.Id, "خزنة افتتاحية", 1000m, null);
        Assert.True(created.Succeeded, created.Error);
        var box = created.Value!;

        var moves = await db.TreasuryTransactions.Where(t => t.CashBoxId == box.Id).ToListAsync();
        var move = Assert.Single(moves);
        Assert.Equal(LedgerDirection.In, move.Direction);
        Assert.Equal(1000m, move.Amount);
        Assert.Equal("رصيد افتتاحي", move.Category);

        var lines = await db.JournalLines.ToListAsync();
        Assert.Contains(lines, l => l.AccountCode == "3010" && l.Credit == 1000m);
        Assert.Contains(lines, l => l.Debit == 1000m && l.AccountCode.StartsWith("1010"));

        // إعادة التسمية أو التعطيل لا تُنشئ حركة ثانية.
        Assert.True((await boxes.RenameAsync(actor, box.Id, "خزنة افتتاحية معدلة")).Succeeded);
        Assert.True((await boxes.SetActiveAsync(actor, box.Id, false)).Succeeded);
        Assert.True((await boxes.SetActiveAsync(actor, box.Id, true)).Succeeded);
        Assert.Single(await db.TreasuryTransactions.Where(t => t.CashBoxId == box.Id).ToListAsync());
    }
}
