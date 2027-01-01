using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أقفال الدردشة العامة (طلب المالك ٢٨ ديسمبر):
/// الموظف يحذف رسالته وحدها، والمالك/المدير يحذفان أي رسالة · الحذف لا يمحو الأثر (الصف يبقى «حُذفت») ·
/// غير المقروء لا يحسب رسائلك أنت ولا المحذوفة · النص فقط وبحد أقصى ٢٠٠٠ حرف.
/// </summary>
public class ChatServiceTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, AppUser owner, AppUser clerk, AppUser manager, Office office)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 29, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "CH", Name = "مكتب الدردشة", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerChat", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var manager = new AppUser { UserName = "mgrChat", FullName = "المدير", PasswordHash = "x", Role = Role.Manager, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        var clerk = new AppUser { UserName = "clerkChat", FullName = "الموظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.AddRange(owner, manager, clerk);
        await db.SaveChangesAsync();
        return (fx, db, owner, clerk, manager, office);
    }

    [Fact(DisplayName = "الدردشة: الموظف يحذف رسالته ولا يحذف رسالة غيره، والمدير يحذف أي رسالة، والأثر يبقى")]
    public async Task Delete_Keeps_Tombstone_And_Respects_Author()
    {
        var (fx, db, owner, clerk, manager, office) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var svc = new ChatService(db, fx.Clock, new AuditService(db, fx.Clock));
        var a1 = new Actor(clerk.Id, "clerkChat", Role.BookingClerk, "اختبار", office.Id);
        var a2 = new Actor(manager.Id, "mgrChat", Role.Manager, "اختبار", office.Id);

        var id1 = (await svc.SendAsync(a1, ChatService.General, "رسالة الموظف")).Value;
        var id2 = (await svc.SendAsync(a2, ChatService.General, "رسالة المدير")).Value;

        var wrong = await svc.DeleteAsync(a1, id2);
        Assert.False(wrong.Succeeded);

        var own = await svc.DeleteAsync(a1, id1);
        Assert.True(own.Succeeded);
        var row = await db.ChatMessages.AsNoTracking().FirstAsync(m => m.Id == id1);
        Assert.NotNull(row.DeletedAtUtc);
        Assert.Equal("clerkChat", row.DeletedByName);
        Assert.Equal("رسالة الموظف", row.Body);

        Assert.True((await svc.DeleteAsync(a2, id2)).Succeeded);
    }

    [Fact(DisplayName = "الدردشة: غير المقروء يستثني رسائلك ورسائل غيرك المحذوفة")]
    public async Task Unread_Excludes_Own_And_Deleted()
    {
        var (fx, db, owner, clerk, manager, office) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var svc = new ChatService(db, fx.Clock, new AuditService(db, fx.Clock));
        var clerkActor = new Actor(clerk.Id, "clerkChat", Role.BookingClerk, "اختبار", office.Id);
        var mgrActor = new Actor(manager.Id, "mgrChat", Role.Manager, "اختبار", office.Id);

        await svc.SendAsync(clerkActor, ChatService.General, "١");
        var del = (await svc.SendAsync(mgrActor, ChatService.General, "٢")).Value;
        await svc.SendAsync(mgrActor, ChatService.General, "٣");
        await svc.DeleteAsync(mgrActor, del);

        Assert.Equal(1, await svc.UnreadAsync(clerkActor, ChatService.General));
        // المدير أرسل بعد رسالة الموظف، وكتابته تُعلّم الغرفة مقروءة عنده — فلا غير مقروء له.
        Assert.Equal(0, await svc.UnreadAsync(mgrActor, ChatService.General));
    }

    [Fact(DisplayName = "الدردشة: النص فقط — الفارغ والطويل جدًّا يُرفضان")]
    public async Task Send_Rejects_Empty_And_Too_Long()
    {
        var (fx, db, owner, clerk, manager, office) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var svc = new ChatService(db, fx.Clock, new AuditService(db, fx.Clock));
        var a = new Actor(clerk.Id, "clerkChat", Role.BookingClerk, "اختبار", office.Id);
        Assert.False((await svc.SendAsync(a, ChatService.General, "   ")).Succeeded);
        Assert.False((await svc.SendAsync(a, ChatService.General, new string('x', ChatService.MaxLength + 1))).Succeeded);
        Assert.True((await svc.SendAsync(a, ChatService.General, "نص عادي")).Succeeded);
    }

    [Fact(DisplayName = "الدردشة: البحث في النص يجد الرسالة، والمحذوفة تظهر بلا نص")]
    public async Task Search_Finds_And_Deleted_Hides_Body()
    {
        var (fx, db, owner, clerk, manager, office) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var svc = new ChatService(db, fx.Clock, new AuditService(db, fx.Clock));
        var a = new Actor(clerk.Id, "clerkChat", Role.BookingClerk, "اختبار", office.Id);
        await svc.SendAsync(a, ChatService.General, "تأخير حافلة 736 على الطريق");
        await svc.SendAsync(a, ChatService.General, "رسالة أخرى بلا كلمة البحث");
        var found = await svc.ListAsync(a, ChatService.General, 50, "736");
        Assert.Single(found);
        var id = found[0].Id;
        await svc.DeleteAsync(a, id);
        var after = await svc.ListAsync(a, ChatService.General, 50, "736");
        Assert.True(after[0].Deleted);
        Assert.Equal(string.Empty, after[0].Body);
    }

    [Theory(DisplayName = "الدردشة: غرفة المجموعة لأهلها فقط، والمديرون للمالك والمدير، وOF1 مراقب عام")]
    [InlineData("general", Role.BookingClerk, "said", "OF2", true)]
    [InlineData("said", Role.BookingClerk, "said", "OF2", true)]
    [InlineData("cairo", Role.BookingClerk, "said", "OF2", false)]
    [InlineData("cairo", Role.BookingClerk, "cairo", "OF3", true)]
    [InlineData("managers", Role.BookingClerk, "said", "OF2", false)]
    [InlineData("managers", Role.Manager, "cairo", "OF3", true)]
    [InlineData("said", Role.BookingClerk, null, "OF1", true)]
    [InlineData("cairo", Role.BookingClerk, null, "OF1", true)]
    [InlineData("managers", Role.BookingClerk, null, "OF1", false)]
    public void Room_Access_Matrix(string room, Role role, string? group, string? code, bool allowed)
        => Assert.Equal(allowed, ChatService.CanAccess(room, role, group, code));
}
