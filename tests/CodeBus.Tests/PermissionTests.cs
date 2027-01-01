using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>صلاحيات على البيانات: تجاوزات فردية، المالك فوق الجميع، ومن يغيّر هو المالك وحده.</summary>
public class PermissionTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow => new(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc); }

    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-perm-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    [Fact]
    public void Default_behaviour_is_exactly_todays_matrix()
    {
        foreach (var cap in Enum.GetValues<Capability>())
        {
            Assert.Equal(Permissions.Has(Role.BookingClerk, cap), PermissionService.Can(Role.BookingClerk, null, cap));
            Assert.Equal(Permissions.Has(Role.Manager, cap), PermissionService.Can(Role.Manager, "", cap));
        }
    }

    [Fact]
    public void Grant_and_deny_override_the_role_but_never_the_owner()
    {
        // منح رؤية الأرقام المالية لموظف حجز
        Assert.False(PermissionService.Can(Role.BookingClerk, null, Capability.ViewTreasury));
        Assert.True(PermissionService.Can(Role.BookingClerk, "+ViewTreasury", Capability.ViewTreasury));

        // سحب الإلغاء من مشرف
        Assert.True(PermissionService.Can(Role.Supervisor, null, Capability.CancelTicket));
        Assert.False(PermissionService.Can(Role.Supervisor, "-CancelTicket", Capability.CancelTicket));

        // المالك: كل شيء دائمًا حتى لو كُتب سحب في النص
        Assert.True(PermissionService.Can(Role.Owner, "-ViewTreasury,-ManageUsers", Capability.ViewTreasury));
        Assert.Equal(Enum.GetValues<Capability>().Length, PermissionService.Effective(Role.Owner, "-ViewTrips").Count);
    }

    [Fact]
    public async Task Only_the_owner_can_change_and_the_owner_row_is_immutable()
    {
        using var db = Db();
        var audit = new AuditService(db, new Clock());
        var svc = new PermissionService(db, audit, new Clock());
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        var manager = new AppUser { UserName = "mgr", FullName = "مدير", PasswordHash = "x", Role = Role.Manager, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        var clerk = new AppUser { UserName = "clerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Users.AddRange(owner, manager, clerk); await db.SaveChangesAsync();

        // المدير لا يغيّر
        var byManager = await svc.SaveAsync(new Actor(manager.Id, "mgr", Role.Manager), clerk.Id, null, "ViewTreasury", null);
        Assert.False(byManager.Ok);

        // المالك يغيّر
        var byOwner = await svc.SaveAsync(new Actor(owner.Id, "owner", Role.Owner), clerk.Id, "1,2", "ViewTreasury", "CancelTicket");
        Assert.True(byOwner.Ok);
        var row = await db.Users.AsNoTracking().SingleAsync(u => u.Id == clerk.Id);
        Assert.Equal("1,2", row.OfficeScope);
        Assert.Contains("+ViewTreasury", row.PermOverrides);
        Assert.Contains("-CancelTicket", row.PermOverrides);

        // المالك لا يُمسّ
        var onOwner = await svc.SaveAsync(new Actor(owner.Id, "owner", Role.Owner), owner.Id, null, "ViewTreasury", null);
        Assert.False(onOwner.Ok);

        // التغيير مسجَّل في سجل التدقيق
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action.Contains("صلاحيات")));
    }

    [Fact]
    public async Task Linking_a_driver_or_supervisor_account_needs_management_and_is_audited()
    {
        using var db = Db();
        var audit = new AuditService(db, new Clock());
        var svc = new PermissionService(db, audit, new Clock());
        var office = new Office { Code = "L", Name = "مكتب", IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "own2", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        var clerk = new AppUser { UserName = "clk2", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Users.AddRange(owner, clerk); await db.SaveChangesAsync();
        var driver = new Driver { FullName = "سائق ربط", Phone = "0100", OfficeId = office.Id };
        db.Drivers.Add(driver); await db.SaveChangesAsync();

        var byClerk = await svc.LinkAccountAsync(new Actor(clerk.Id, "clk2", Role.BookingClerk), "driver", driver.Id, clerk.Id);
        Assert.False(byClerk.Ok);

        var byOwner = await svc.LinkAccountAsync(new Actor(owner.Id, "own2", Role.Owner), "driver", driver.Id, clerk.Id);
        Assert.True(byOwner.Ok);
        var linked = await db.Drivers.AsNoTracking().SingleAsync();
        Assert.Equal(clerk.Id, linked.UserId);
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action.Contains("ربط حساب")));

        // فكّ الربط
        Assert.True((await svc.LinkAccountAsync(new Actor(owner.Id, "own2", Role.Owner), "driver", driver.Id, null)).Ok);
        Assert.Null((await db.Drivers.AsNoTracking().SingleAsync()).UserId);
    }
}
