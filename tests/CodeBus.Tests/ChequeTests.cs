using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٢٦ — الشيكات الواردة والصادرة: تسجيل الشيك ببنكه ورقمه وطرفه ومبلغه واستحقاقه،
/// ودورة حالته (مسجَّل ← تحت التحصيل ← محصَّل) مع منع تغيير الحالة النهائية.
/// </summary>
public class ChequeTests
{
    [Fact(DisplayName = "الشيكات: تسجيل وارد وصادر ودورة الحالة حتى التحصيل")]
    public async Task Cheques_Register_And_Follow_Status_Cycle()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "CQ", Name = "مكتب الشيكات", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerCQ", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        db.BankAccounts.Add(new BankAccount { Name = "بنك مصر", AccountCode = null, CreatedAtUtc = fx.Clock.UtcNow });
        await db.SaveChangesAsync();
        var bank = await db.BankAccounts.FirstAsync();
        var actor = new Actor(owner.Id, "ownerCQ", Role.Owner, "اختبار", office.Id);
        var svc = new ChequeService(db, fx.Clock, new AuditService(db, fx.Clock));

        var inc = await svc.CreateAsync(actor, new ChequeService.ChequeInput
        {
            Direction = 1, BankId = bank.Id, Number = "CQ-1001", Party = "عميل الجملة",
            Amount = 5000m, DueDate = "2027-01-10"
        });
        Assert.True(inc.Succeeded, inc.Error);
        Assert.Equal(ChequeDirection.Incoming, inc.Value!.Direction);
        Assert.Equal("بنك مصر", inc.Value.BankName);   // البنك من القائمة المرجعية
        Assert.Equal(ChequeStatus.Registered, inc.Value.Status);

        var outg = await svc.CreateAsync(actor, new ChequeService.ChequeInput
        {
            Direction = 2, BankName = "البنك الأهلي", Number = "CQ-2002", Party = "مورد الإطارات",
            Amount = 1500m, DueDate = "2026-12-30"
        });
        Assert.True(outg.Succeeded, outg.Error);
        Assert.Equal(ChequeDirection.Outgoing, outg.Value!.Direction);

        // مبلغ صفري مرفوض، ورقم الشيك مطلوب
        Assert.False((await svc.CreateAsync(actor, new ChequeService.ChequeInput { Number = "X", Party = "طرف", Amount = 0, DueDate = "2027-01-01", BankName = "بنك" })).Succeeded);
        Assert.False((await svc.CreateAsync(actor, new ChequeService.ChequeInput { Party = "طرف", Amount = 10, DueDate = "2027-01-01", BankName = "بنك" })).Succeeded);

        // دورة الحالة
        Assert.True((await svc.SetStatusAsync(actor, inc.Value.Id, (int)ChequeStatus.UnderCollection)).Succeeded);
        var collected = await svc.SetStatusAsync(actor, inc.Value.Id, (int)ChequeStatus.Collected);
        Assert.True(collected.Succeeded, collected.Error);
        Assert.Equal(ChequeStatus.Collected, collected.Value!.Status);
        Assert.NotNull(collected.Value.CollectedAtUtc);

        // المحصَّل حالة نهائية
        var again = await svc.SetStatusAsync(actor, inc.Value.Id, (int)ChequeStatus.Returned);
        Assert.False(again.Succeeded);
        Assert.Equal("final_state", again.Code);

        // الترتيب: المفتوح أولًا بالأقرب استحقاقًا
        var list = await svc.ListAsync(actor);
        Assert.Equal(2, list.Count);
        Assert.Equal("CQ-2002", list[0].Number);       // ٣٠/١٢/٢٠٢٦ مفتوح
        Assert.Equal(ChequeStatus.Collected, list[1].Status);
    }

    [Fact(DisplayName = "تحصيل الشيك على خزنة مختارة: حركة خزينة وقيد متوازن على حساب خزينتها")]
    public async Task Collect_Cheque_Posts_Movement_And_Balanced_Entry_On_Chosen_Box()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "CZ", Name = "مكتب التحصيل", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerCZ", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerCZ", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var boxes = new CashBoxService(db, fx.Clock, audit);
        var box = (await boxes.CreateAsync(actor, office.Id, "خزنة التحصيل", 0m, null)).Value!;

        var svc = new ChequeService(db, fx.Clock, audit);
        var inc = (await svc.CreateAsync(actor, new ChequeService.ChequeInput
        {
            Direction = 1, BankName = "بنك مصر", Number = "CQ-9001", Party = "عميل الجملة",
            Amount = 3000m, DueDate = "2026-12-26"
        })).Value!;

        // بلا خزنة لا يُحصَّل
        Assert.False((await svc.CollectAsync(actor, inc.Id, 0)).Succeeded);

        var collected = await svc.CollectAsync(actor, inc.Id, box.Id);
        Assert.True(collected.Succeeded, collected.Error);
        Assert.Equal(ChequeStatus.Collected, collected.Value!.Status);
        Assert.Equal(box.Id, collected.Value.CashBoxId);
        Assert.NotNull(collected.Value.TreasuryTransactionId);

        var movement = await db.TreasuryTransactions.AsNoTracking().FirstAsync(t => t.Id == collected.Value.TreasuryTransactionId);
        Assert.Equal(LedgerDirection.In, movement.Direction);
        Assert.Equal(3000m, movement.Amount);
        Assert.Equal(box.Id, movement.CashBoxId);
        Assert.Equal(office.Id, movement.OfficeId);
        Assert.Contains("تحصيل", movement.Category);

        // قيد متوازن على حساب خزينة المكتب
        var entry = await db.JournalEntries.AsNoTracking()
            .FirstAsync(e => e.SourceType == TreasuryPostingService.SourceType && e.SourceId == movement.Id.ToString());
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == entry.Id).ToListAsync();
        Assert.Equal(2, lines.Count);
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        Assert.Equal(3000m, lines.Sum(l => l.Debit));
        Assert.Contains(lines, l => l.AccountCode == AccountingService.OfficeCashCode(office.Id) && l.Debit == 3000m);
        Assert.Contains(lines, l => l.AccountCode == "1100" && l.Credit == 3000m);

        // لا تحصيل مرتين
        var twice = await svc.CollectAsync(actor, inc.Id, box.Id);
        Assert.False(twice.Succeeded);
        Assert.Equal("final_state", twice.Code);

        // الشيك الصادر: صرف من نفس الخزنة بنفس القاعدة
        var outg = (await svc.CreateAsync(actor, new ChequeService.ChequeInput
        {
            Direction = 2, BankName = "البنك الأهلي", Number = "CQ-9002", Party = "مورد",
            Amount = 500m, DueDate = "2026-12-27"
        })).Value!;
        var paid = await svc.CollectAsync(actor, outg.Id, box.Id);
        Assert.True(paid.Succeeded, paid.Error);
        var outMove = await db.TreasuryTransactions.AsNoTracking().FirstAsync(t => t.Id == paid.Value!.TreasuryTransactionId);
        Assert.Equal(LedgerDirection.Out, outMove.Direction);
        Assert.Equal(500m, outMove.Amount);
    }
}
