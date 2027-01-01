using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// عطل المالك على الحيّة (٢٧ ديسمبر): «محادثة المكاتب» ترفض الإرسال برسالة
/// «لا مكتب لهذا المستخدم» لأن حساب المالك بلا مكتب (وهذا صحيح: المالك يرى كل المكاتب).
/// القاعدة: من يرى كل المكاتب يخاطب أي مكتب ويُرسَل باسم المكتب الرئيسي؛
/// والمنع يبقى لموظف بلا مكتب. لا يُغيَّر ربط أي حساب.
/// </summary>
public class OfficeChatOwnerTests
{
    private static async Task<(TestDb Fx, CodeBus.Core.Data.CodeBusDbContext Db, Office Main, Office Other)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 27, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var main = new Office { Code = "OFF-01", Name = "المكتب الرئيسي - الجيزة", Group = "cairo", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var other = new Office { Code = "OFF-02", Name = "مكتب الإسكندرية", Group = "cairo", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(main, other);
        await db.SaveChangesAsync();
        return (fx, db, main, other);
    }

    [Fact(DisplayName = "المالك بلا مكتب يرسل لأي مكتب، وتُسجَّل الرسالة باسم المكتب الرئيسي")]
    public async Task Owner_Without_Office_Sends_As_Main_Office()
    {
        var (fx, db, main, other) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var owner = new AppUser { UserName = "chatOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = null };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, owner.UserName, Role.Owner, "اختبار");
        var svc = new OfficeMessageService(db, fx.Clock, new AuditService(db, fx.Clock));

        var (ok, message) = await svc.SendAsync(actor, other.Id, null, null, null, "اجتماع الغد ٩ صباحًا");

        Assert.True(ok, message);
        var stored = await db.OfficeMessages.AsNoTracking().OrderByDescending(m => m.Id).FirstAsync();
        Assert.Equal(main.Id, stored.FromOfficeId);
        Assert.Equal(main.Name, stored.FromOfficeName);
        Assert.Equal(other.Id, stored.ToOfficeId);
    }

    [Fact(DisplayName = "الموظف بلا مكتب يبقى ممنوعًا من إرسال رسالة بين المكاتب")]
    public async Task Employee_Without_Office_Is_Still_Blocked()
    {
        var (fx, db, main, other) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var clerk = new AppUser { UserName = "chatClerk", FullName = "موظف بلا مكتب", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = null };
        db.Users.Add(clerk);
        await db.SaveChangesAsync();
        var actor = new Actor(clerk.Id, clerk.UserName, Role.BookingClerk, "اختبار");
        var svc = new OfficeMessageService(db, fx.Clock, new AuditService(db, fx.Clock));

        var (ok, message) = await svc.SendAsync(actor, other.Id, null, null, null, "رسالة موظف بلا مكتب");

        Assert.False(ok);
        Assert.Contains("لا مكتب لهذا المستخدم", message);
        Assert.Equal(0, await db.OfficeMessages.CountAsync());
    }

    [Fact(DisplayName = "القفل: الإرسال يسمح لمن يرى كل المكاتب بلا مكتب، ويكتب باسم المكتب الرئيسي")]
    public void Chat_Send_Guard_Allows_SeesAll_Without_Office()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "CodeBus.Core", "Services", "OfficeMessageService.cs"));
        var src = File.ReadAllText(path);
        Assert.Contains("else if (actor.SeesAllOffices)", src);
        Assert.Contains("MainOfficeAsync", src);
        Assert.DoesNotContain("if (actor.OfficeId is not int fromOfficeId) return (false, \"لا مكتب لهذا المستخدم", src);
    }
}
