using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// محفظة الراكب (طلب المالك ٢٦ ديسمبر): النقدي يُعتمد فورًا، والتحويل يبقى معلّقًا حتى يعتمده المحاسب،
/// والمرفوض لا يمسّ الرصيد، والخصم لا يزيد على المتاح، وكل حركة في سجل التغيير.
/// </summary>
public class WalletTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow { get; set; } = new(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc); }

    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-wallet-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    private static (Actor Clerk, Actor Accountant) Actors()
    {
        var clerk = new Actor(7, "clerk", Role.BookingClerk, "اختبار", 1);
        var acc = new Actor(9, "acc", Role.Accountant, "اختبار", 1);
        return (clerk, acc);
    }

    [Fact]
    public async Task Cash_topup_is_approved_immediately_and_raises_balance()
    {
        using var db = Db(); var clock = new Clock();
        var svc = new WalletService(db, new AuditService(db, clock), clock);
        var (clerk, _) = Actors();

        var r = await svc.TopUpAsync(clerk, "01012345678", "أحمد", 500m, WalletMethod.Cash, null, "شحن بالشباك");
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(WalletStatus.Approved, r.Value!.Status);
        var wallet = await svc.FindAsync("01012345678");
        Assert.NotNull(wallet);
        Assert.Equal(500m, await svc.BalanceAsync(wallet!.Id));
    }

    [Fact]
    public async Task Transfer_without_reference_is_rejected()
    {
        using var db = Db(); var clock = new Clock();
        var svc = new WalletService(db, new AuditService(db, clock), clock);
        var (clerk, _) = Actors();
        var r = await svc.TopUpAsync(clerk, "01012345678", "أحمد", 500m, WalletMethod.InstaPay, "  ", null);
        Assert.False(r.Succeeded);
        Assert.Equal("reference_required", r.Code);
    }

    [Fact]
    public async Task Transfer_stays_pending_and_does_not_touch_balance_until_approved()
    {
        using var db = Db(); var clock = new Clock();
        var svc = new WalletService(db, new AuditService(db, clock), clock);
        var (clerk, acc) = Actors();

        var req = await svc.TopUpAsync(clerk, "01111111111", "منى", 300m, WalletMethod.InstaPay, "IPN-8842", null);
        Assert.True(req.Succeeded, req.Error);
        Assert.Equal(WalletStatus.Pending, req.Value!.Status);
        var wallet = await svc.FindAsync("01111111111");
        Assert.Equal(0m, await svc.BalanceAsync(wallet!.Id));

        // المحاسب يعتمد ⇒ يدخل الرصيد ويُكتب سطر تدقيق
        var ok = await svc.ApproveAsync(acc, req.Value.Id, "وصل التحويل");
        Assert.True(ok.Succeeded, ok.Error);
        Assert.Equal(300m, await svc.BalanceAsync(wallet.Id));
        var log = await db.AuditLogs.AsNoTracking().Where(a => a.EntityType == "Wallet").Select(a => a.Action).ToListAsync();
        Assert.Contains("اعتماد شحن محفظة", log);
    }

    [Fact]
    public async Task Rejection_needs_a_reason_and_leaves_balance_untouched()
    {
        using var db = Db(); var clock = new Clock();
        var svc = new WalletService(db, new AuditService(db, clock), clock);
        var (clerk, acc) = Actors();
        var req = await svc.TopUpAsync(clerk, "01222222222", "سامي", 200m, WalletMethod.EWallet, "W-55", null);
        var wallet = await svc.FindAsync("01222222222");

        var noReason = await svc.RejectAsync(acc, req.Value!.Id, "");
        Assert.False(noReason.Succeeded);
        Assert.Equal("reason_required", noReason.Code);

        var rejected = await svc.RejectAsync(acc, req.Value.Id, "رقم العملية غير موجود");
        Assert.True(rejected.Succeeded, rejected.Error);
        Assert.Equal(0m, await svc.BalanceAsync(wallet!.Id));
    }

    [Fact]
    public async Task Debit_cannot_exceed_balance_and_works_within_it()
    {
        using var db = Db(); var clock = new Clock();
        var svc = new WalletService(db, new AuditService(db, clock), clock);
        var (clerk, _) = Actors();
        await svc.TopUpAsync(clerk, "01000000001", "راكب", 100m, WalletMethod.Cash, null, null);

        var tooMuch = await svc.PayAsync(clerk, "01000000001", 150m, null, null);
        Assert.False(tooMuch.Succeeded);
        Assert.Equal("insufficient", tooMuch.Code);

        var ok = await svc.PayAsync(clerk, "01000000001", 60m, 12, "حجز مقعد");
        Assert.True(ok.Succeeded, ok.Error);
        var wallet = await svc.FindAsync("01000000001");
        Assert.Equal(40m, await svc.BalanceAsync(wallet!.Id));
    }

    [Theory]
    [InlineData("01012345678", "201012345678")]
    [InlineData("+20 101 234 5678", "201012345678")]
    [InlineData("1012345678", "201012345678")]
    public void Normalizes_phone(string raw, string expected) => Assert.Equal(expected, WalletService.NormalizePhone(raw));
}
