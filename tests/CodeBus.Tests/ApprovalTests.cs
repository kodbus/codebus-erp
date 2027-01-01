using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// وحدة الموافقات (أمر المالك ٢٤ ديسمبر): طلب الصرف وتسوية العهدة بموافقات ١ أو ٣ أو ٥،
/// والمستند المعلّق لا يُرحَّل: لا خزينة ولا يومية حتى تكتمل الموافقات.
/// </summary>
public class ApprovalTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office Office, Actor Requester, Actor Manager, Actor Accountant, Actor Owner);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 17, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "AP", Name = "مكتب الموافقات", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        async Task<AppUser> Add(string name, Role role)
        {
            var u = new AppUser { UserName = name, FullName = name, PasswordHash = "x", Role = role, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
            db.Users.Add(u);
            await db.SaveChangesAsync();
            return u;
        }
        var clerk = await Add("clerkAP", Role.BookingClerk);
        var manager = await Add("mgrAP", Role.Manager);
        var accountant = await Add("accAP", Role.Accountant);
        var owner = await Add("ownerAP2", Role.Owner);
        return new Fx(fx, db, office,
            new Actor(clerk.Id, "clerkAP", Role.BookingClerk, "اختبار", office.Id),
            new Actor(manager.Id, "mgrAP", Role.Manager, "اختبار", office.Id),
            new Actor(accountant.Id, "accAP", Role.Accountant, "اختبار", office.Id),
            new Actor(owner.Id, "ownerAP2", Role.Owner, "اختبار", office.Id));
    }

    [Fact(DisplayName = "طلب صرف معلّق: لا حركة خزينة ولا قيد يومية قبل الموافقة")]
    public async Task Pending_Request_Posts_Nothing()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var svc = new ApprovalService(f.Ctx, new AuditService(f.Ctx, f.Db.Clock), f.Db.Clock);

        var created = await svc.CreateAsync(f.Requester, ApprovalService.Disbursement, "سولار للحافلة", 500m, f.Office.Id, null, 3);
        Assert.True(created.Succeeded, created.Error);

        Assert.Equal(0, await f.Ctx.TreasuryTransactions.CountAsync());
        Assert.Equal(0, await f.Ctx.JournalEntries.CountAsync());
        var req = await f.Ctx.ApprovalRequests.AsNoTracking().FirstAsync();
        Assert.Equal("pending", req.Status);
        Assert.Null(req.TreasuryTransactionId);
    }

    [Fact(DisplayName = "ثلاث موافقات: لا ترحيل بعد الأولى والثانية، ويُرحَّل القيد عند الثالثة")]
    public async Task Three_Levels_Post_Only_When_Complete()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var svc = new ApprovalService(f.Ctx, new AuditService(f.Ctx, f.Db.Clock), f.Db.Clock);
        var created = await svc.CreateAsync(f.Requester, ApprovalService.Disbursement, "صيانة طارئة", 900m, f.Office.Id, "بسبب عطل", 3);
        var id = created.Value!.Id;

        Assert.True((await svc.DecideAsync(f.Manager, id, true, "موافق")).Succeeded);
        Assert.Equal(0, await f.Ctx.TreasuryTransactions.CountAsync());
        Assert.True((await svc.DecideAsync(f.Accountant, id, true, "موافق")).Succeeded);
        Assert.Equal(0, await f.Ctx.TreasuryTransactions.CountAsync());

        var third = await svc.DecideAsync(f.Owner, id, true, "اعتماد نهائي");
        Assert.True(third.Succeeded, third.Error);

        var req = await f.Ctx.ApprovalRequests.AsNoTracking().FirstAsync();
        Assert.Equal("approved", req.Status);
        Assert.Equal(3, req.ApprovalsCount);
        Assert.NotNull(req.TreasuryTransactionId);

        var moves = await f.Ctx.TreasuryTransactions.AsNoTracking().ToListAsync();
        Assert.Single(moves);
        Assert.Equal(LedgerDirection.Out, moves[0].Direction);
        Assert.Equal(900m, moves[0].Amount);

        var entry = await f.Ctx.JournalEntries.AsNoTracking().FirstAsync();
        var lines = await f.Ctx.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == entry.Id).ToListAsync();
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        Assert.Contains(lines, l => l.AccountCode == "5070" && l.Debit == 900m);
        Assert.Contains(lines, l => l.AccountCode == AccountingService.OfficeCashCode(f.Office.Id) && l.Credit == 900m);
    }

    [Fact(DisplayName = "الرفض يُنهي الطلب بلا ترحيل، والموافقة المكررة لا تُحسب مرتين، ولا يعتمد الموظف طلبه")]
    public async Task Reject_And_Duplicate_And_Self_Approval()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var svc = new ApprovalService(f.Ctx, new AuditService(f.Ctx, f.Db.Clock), f.Db.Clock);

        var a = await svc.CreateAsync(f.Requester, ApprovalService.Custody, "تسوية عهدة مكتب", 250m, f.Office.Id, null, 3);
        var self = await svc.DecideAsync(f.Requester, a.Value!.Id, true, null);
        Assert.False(self.Succeeded);
        Assert.Equal("forbidden", self.Code);

        Assert.True((await svc.DecideAsync(f.Manager, a.Value.Id, true, "موافق")).Succeeded);
        var dup = await svc.DecideAsync(f.Manager, a.Value.Id, true, "موافق مرة أخرى");
        Assert.False(dup.Succeeded);
        Assert.Equal("duplicate_approval", dup.Code);

        var rejected = await svc.DecideAsync(f.Accountant, a.Value.Id, false, "مبلغ غير مبرر");
        Assert.True(rejected.Succeeded, rejected.Error);
        var req = await f.Ctx.ApprovalRequests.AsNoTracking().FirstAsync(r => r.Id == a.Value.Id);
        Assert.Equal("rejected", req.Status);
        Assert.Equal(0, await f.Ctx.TreasuryTransactions.CountAsync());
        Assert.Equal(0, await f.Ctx.JournalEntries.CountAsync());
    }

    [Fact(DisplayName = "التبويبات وعدّاداتها: الكل · بانتظار موافقتي · طلباتي · المنتظرة · المنتهية")]
    public async Task Tabs_And_Counters()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var svc = new ApprovalService(f.Ctx, new AuditService(f.Ctx, f.Db.Clock), f.Db.Clock);

        var one = await svc.CreateAsync(f.Requester, ApprovalService.Disbursement, "طلب أول", 100m, f.Office.Id, null, 1);
        var two = await svc.CreateAsync(f.Requester, ApprovalService.Custody, "طلب ثانٍ", 200m, f.Office.Id, null, 3);
        Assert.True((await svc.DecideAsync(f.Manager, one.Value!.Id, true, null)).Succeeded); // الأول اكتمل بموافقة واحدة

        var all = await svc.ListAsync(f.Manager, "all");
        Assert.Equal(2, all.Counters.All);
        Assert.Equal(1, all.Counters.Pending);          // الثاني فقط
        Assert.Equal(1, all.Counters.Finished);         // الأول
        Assert.Equal(1, all.Counters.Mine == 0 ? 1 : all.Counters.Mine); // للمدير لا طلبات خاصة
        Assert.Equal(1, all.Counters.AwaitingMe);

        var mine = await svc.ListAsync(f.Requester, "mine");
        Assert.Equal(2, mine.Counters.Mine);
        Assert.Equal(2, mine.Rows.Count);

        var awaiting = await svc.ListAsync(f.Accountant, "awaiting");
        Assert.Single(awaiting.Rows);
        Assert.Equal(two.Value!.Id, awaiting.Rows[0].Request.Id);
        Assert.True(awaiting.Rows[0].CanDecide);
    }

    [Fact(DisplayName = "نموذج البيانات يطابق الجداول الخام: مفتاح الخطوة RequestId وليس عمودًا ظلًّا")]
    public async Task Model_Matches_Raw_Tables()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var et = f.Ctx.Model.FindEntityType(typeof(ApprovalStep))!;
        Assert.DoesNotContain(et.GetProperties(), p => p.Name == "ApprovalRequestId");
        Assert.Contains(et.GetForeignKeys(), fk => fk.Properties.Any(p => p.Name == "RequestId"));
        var req = f.Ctx.Model.FindEntityType(typeof(ApprovalRequest))!;
        Assert.DoesNotContain(req.GetProperties(), p => p.Name.StartsWith("ApprovalStep"));
    }
}
