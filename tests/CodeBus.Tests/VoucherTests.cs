using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٢٧ — سندات القبض والصرف: كل سند حركة خزينة على خزنة مختارة بقيد متوازن،
/// القبض «تحصيل» يقفل الذمم 1100، والصرف يتبع حساب تصنيف المصروف.
/// </summary>
public class VoucherTests
{
    [Fact(DisplayName = "سند قبض وسند صرف: حركة على الخزنة وقيد متوازن على حسابها")]
    public async Task Vouchers_Post_Movement_And_Balanced_Entry()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "VC", Name = "مكتب السندات", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerVC", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerVC", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var box = (await new CashBoxService(db, fx.Clock, audit).CreateAsync(actor, office.Id, "خزنة السندات", 0m, null)).Value!;

        var svc = new VoucherService(db, fx.Clock, audit);

        // سند قبض تحصيل ٧٥٠
        var rec = await svc.CreateReceiptAsync(actor, box.Id, 750m, "عميل المدرسة", "تحصيل", "دفعة تحت الحساب", "cash");
        Assert.True(rec.Succeeded, rec.Error);
        var rm = rec.Value!;
        Assert.StartsWith("RCV-", rm.ReferenceNumber);
        Assert.Equal(LedgerDirection.In, rm.Direction);
        Assert.Equal(box.Id, rm.CashBoxId);
        Assert.Equal(office.Id, rm.OfficeId);

        var rEntry = await db.JournalEntries.AsNoTracking()
            .FirstAsync(e => e.SourceType == TreasuryPostingService.SourceType && e.SourceId == rm.Id.ToString());
        var rLines = await db.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == rEntry.Id).ToListAsync();
        Assert.Equal(rLines.Sum(l => l.Debit), rLines.Sum(l => l.Credit));
        Assert.Contains(rLines, l => l.AccountCode == AccountingService.OfficeCashCode(office.Id) && l.Debit == 750m);
        Assert.Contains(rLines, l => l.AccountCode == "1100" && l.Credit == 750m);

        // سند صرف صيانة ٣٠٠ → مدين 5020 / دائن الخزنة
        var pay = await svc.CreatePaymentAsync(actor, box.Id, 300m, "ورشة النور", "صيانة", "إصلاح فرامل", "cash");
        Assert.True(pay.Succeeded, pay.Error);
        var pm = pay.Value!;
        Assert.StartsWith("PAY-", pm.ReferenceNumber);
        Assert.Equal(LedgerDirection.Out, pm.Direction);
        var pEntry = await db.JournalEntries.AsNoTracking()
            .FirstAsync(e => e.SourceType == TreasuryPostingService.SourceType && e.SourceId == pm.Id.ToString());
        var pLines = await db.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == pEntry.Id).ToListAsync();
        Assert.Equal(pLines.Sum(l => l.Debit), pLines.Sum(l => l.Credit));
        Assert.Contains(pLines, l => l.AccountCode == "5020" && l.Debit == 300m);
        Assert.Contains(pLines, l => l.AccountCode == AccountingService.OfficeCashCode(office.Id) && l.Credit == 300m);

        // مرفوضات: بلا طرف، وبمبلغ صفر، وخزنة غير موجودة
        Assert.False((await svc.CreateReceiptAsync(actor, box.Id, 100m, "", "تحصيل", null, "cash")).Succeeded);
        Assert.False((await svc.CreateReceiptAsync(actor, box.Id, 0m, "طرف", "تحصيل", null, "cash")).Succeeded);
        Assert.False((await svc.CreatePaymentAsync(actor, 9999, 50m, "طرف", "عام", null, "cash")).Succeeded);

        // القائمة تُظهر السندين بالمرجع
        var list = await svc.ListAsync(actor);
        Assert.Equal(2, list.Count);
        Assert.Contains(list, r => r.Reference == rm.ReferenceNumber && r.Kind == "قبض");
        Assert.Contains(list, r => r.Reference == pm.ReferenceNumber && r.Kind == "صرف");
    }
}
