using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Security;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>قاعدة بيانات SQLite حقيقية في ملف مؤقت لكل اختبار: نفس ما يعمل عليه النظام فعلًا.</summary>
public sealed class TestDb : IAsyncDisposable
{
    public string Path { get; }
    public DbContextOptions<CodeBusDbContext> Options { get; }
    public IAppClock Clock { get; }

    public TestDb(DateTime? now = null)
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"codebus-test-{Guid.NewGuid():N}.db");
        var builder = new DbContextOptionsBuilder<CodeBusDbContext>();
        DatabaseSetup.Configure(builder, DbProvider.Sqlite, $"Data Source={Path}");
        Options = builder.Options;
        Clock = new FixedClock(now ?? new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc));
    }

    public CodeBusDbContext NewContext() => new(Options);

    public async Task<CodeBusDbContext> CreateAsync()
    {
        var db = NewContext();
        await DatabaseInitializer.InitializeAsync(db);
        return db;
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            if (File.Exists(Path)) File.Delete(Path);
            var wal = Path + "-wal";
            var shm = Path + "-shm";
            if (File.Exists(wal)) File.Delete(wal);
            if (File.Exists(shm)) File.Delete(shm);
        }
        catch (IOException) { /* ملف مؤقت، لا يهم */ }
        return ValueTask.CompletedTask;
    }
}

public sealed class SeedIds
{
    public int OwnerId { get; init; }
    public int ManagerId { get; init; }
    public int ClerkId { get; init; }
    public int AccountantId { get; init; }
    public int SupervisorId { get; init; }
    public int Clerk2Id { get; init; }
    public int OfficeId { get; init; }
    public int Office2Id { get; init; }
    public int TripId { get; init; }
    public int Trip2Id { get; init; }
    public int BusId { get; init; }
    public int DriverId { get; init; }
    public int Bus2Id { get; init; }
    public int Driver2Id { get; init; }
}

public static class Fixtures
{
    public static AppUser MakeUser(string userName, Role role, string password = "Passw0rd!2026", bool active = true, int? officeId = null) => new()
    {
        UserName = userName,
        FullName = userName + " - اسم تجريبي",
        PasswordHash = PasswordHasher.Hash(password),
        Role = role,
        IsActive = active,
        OfficeId = officeId,
        CreatedAtUtc = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc)
    };

    /// <summary>مكتبان، مستخدمون بأدوار مختلفة، حافلات وسائقون، ورحلة في كل مكتب.</summary>
    public static async Task<SeedIds> SeedAsync(CodeBusDbContext db, TestDb fixture, int capacity = 10, decimal price = 100m)
    {
        var office1 = new Office { Code = "OFF-01", Name = "مكتب القاهرة", IsActive = true, CreatedAtUtc = fixture.Clock.UtcNow };
        var office2 = new Office { Code = "OFF-02", Name = "مكتب الإسكندرية", IsActive = true, CreatedAtUtc = fixture.Clock.UtcNow };
        db.Offices.AddRange(office1, office2);
        await db.SaveChangesAsync();

        var owner = MakeUser("owner", Role.Owner);
        var manager = MakeUser("manager", Role.Manager, officeId: office1.Id);
        var clerk = MakeUser("clerk", Role.BookingClerk, officeId: office1.Id);
        var accountant = MakeUser("accountant", Role.Accountant, officeId: office1.Id);
        var supervisor = MakeUser("supervisor", Role.Supervisor, officeId: office1.Id);
        var clerk2 = MakeUser("clerk2", Role.BookingClerk, officeId: office2.Id);
        db.Users.AddRange(owner, manager, clerk, accountant, supervisor, clerk2);

        var bus1 = new Bus { Number = "101", SeatCapacity = capacity, BusType = "مكيفة", OfficeId = office1.Id, IsActive = true, CreatedAtUtc = fixture.Clock.UtcNow };
        var bus2 = new Bus { Number = "310", SeatCapacity = capacity, BusType = "عادية", OfficeId = office2.Id, IsActive = true, CreatedAtUtc = fixture.Clock.UtcNow };
        db.Buses.AddRange(bus1, bus2);

        var driver1 = new Driver { FullName = "حسن عبد العال", Phone = "01111110001", OfficeId = office1.Id, IsActive = true, CreatedAtUtc = fixture.Clock.UtcNow };
        var driver2 = new Driver { FullName = "سيد الشريف", Phone = "01111110003", OfficeId = office2.Id, IsActive = true, CreatedAtUtc = fixture.Clock.UtcNow };
        db.Drivers.AddRange(driver1, driver2);
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fixture.Clock);
        var trips = new TripService(db, fixture.Clock, audit);
        var ownerActor = new Actor(owner.Id, owner.UserName, owner.Role, "اختبار");

        var trip1 = await trips.CreateAsync(ownerActor, new CreateTripRequest
        {
            LineName = "القاهرة - الإسكندرية",
            OriginCity = "القاهرة",
            DestinationCity = "الإسكندرية",
            Date = "2026-12-25",
            Time = "08:00",
            DurationMinutes = 180,
            BusId = bus1.Id,
            DriverId = driver1.Id,
            OfficeId = office1.Id,
            TicketPrice = price
        });
        Assert.True(trip1.Succeeded, trip1.Error);

        var trip2 = await trips.CreateAsync(ownerActor, new CreateTripRequest
        {
            LineName = "الإسكندرية - مطروح",
            OriginCity = "الإسكندرية",
            DestinationCity = "مرسى مطروح",
            Date = "2026-12-26",
            Time = "06:00",
            DurationMinutes = 240,
            BusId = bus2.Id,
            DriverId = driver2.Id,
            OfficeId = office2.Id,
            TicketPrice = price
        });
        Assert.True(trip2.Succeeded, trip2.Error);

        return new SeedIds
        {
            OwnerId = owner.Id,
            ManagerId = manager.Id,
            ClerkId = clerk.Id,
            AccountantId = accountant.Id,
            SupervisorId = supervisor.Id,
            Clerk2Id = clerk2.Id,
            OfficeId = office1.Id,
            Office2Id = office2.Id,
            TripId = trip1.Value!.Id,
            Trip2Id = trip2.Value!.Id,
            BusId = bus1.Id,
            DriverId = driver1.Id,
            Bus2Id = bus2.Id,
            Driver2Id = driver2.Id
        };
    }

    public static Actor As(this SeedIds ids, int userId, string userName, Role role, int? officeId = null, string machine = "جهاز")
        => new(userId, userName, role, machine, officeId);
}
