using CodeBus.Core.Domain;
using CodeBus.Core.Security;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Data;

public sealed class SeedOptions
{
    public string OwnerUserName { get; set; } = "owner";
    public string OwnerPassword { get; set; } = "";
    public string OwnerEmail { get; set; } = "owner@codebus.app";
    public string OwnerFullName { get; set; } = "مهندس محمود الكودي - مالك الشركة";
    public bool DemoData { get; set; } = true;
}

/// <summary>تهيئة أولية: حساب المالك دائمًا، وبيانات تجريبية عند الطلب فقط. لا بيانات حقيقية.</summary>
public static class DbSeeder
{
    /// <summary>كلمة المرور الافتراضية للحسابات المُهيَّأة. تُستخدم فقط لتمييز الحسابات التي لم يغيّرها المالك بعد — لا تُعرض في أي شاشة.</summary>
    /// <summary>
    /// كلمة مرور الحسابات التجريبية — عشوائية لكل تشغيل ولا تُكتب في المصدر ولا تُطبع.
    /// (كانت ثابتة في الكود، وهي أخطر ما في البرنامج: كلمة معروفة تفتح حسابات نشطة.)
    /// </summary>
    private static string RandomDemoPassword() => Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(18));

    public static async Task SeedAsync(CodeBusDbContext db, IAppClock clock, SeedOptions options, CancellationToken ct = default)
    {
        if (!await db.Users.AnyAsync(ct))
        {
            db.Users.Add(new AppUser
            {
                UserName = options.OwnerUserName.Trim().ToLowerInvariant(),
                Email = options.OwnerEmail.Trim().ToLowerInvariant(),
                FullName = options.OwnerFullName,
                PasswordHash = PasswordHasher.Hash(options.OwnerPassword),
                Role = Role.Owner,
                IsActive = true,
                CreatedAtUtc = clock.UtcNow
            });
            await db.SaveChangesAsync(ct);
        }

        // حسابا المالك بالبريد: يُنشآن دائمًا إن لم يكونا موجودين، والمستخدم القديم يُحوَّل إلى بريده.
        foreach (var ownerEmail in CodeBus.Core.Security.OwnerGuard.OwnerEmails)
        {
            var existing = await db.Users.FirstOrDefaultAsync(
                u => (u.Email != null && u.Email.ToLower() == ownerEmail) || u.UserName.ToLower() == ownerEmail, ct);
            if (existing is null)
            {
                db.Users.Add(new AppUser
                {
                    UserName = ownerEmail,
                    Email = ownerEmail,
                    FullName = ownerEmail == CodeBus.Core.Security.OwnerGuard.OwnerEmails[0]
                        ? options.OwnerFullName
                        : "مالك ثانٍ - الشركة",
                    PasswordHash = PasswordHasher.Hash(options.OwnerPassword),
                    Role = Role.Owner,
                    IsActive = true,
                    CreatedAtUtc = clock.UtcNow
                });
            }
            else
            {
                existing.Role = Role.Owner;
                existing.IsActive = true;
                existing.Email = ownerEmail;
                if (!existing.UserName.Contains('@')) existing.UserName = ownerEmail;
            }
        }
        await db.SaveChangesAsync(ct);

        // تعبئة بريد الدخول للحسابات القائمة التي لا بريد لها (ترقية بلا فقدان بيانات).
        var withoutEmail = await db.Users.Where(u => u.Email == null).ToListAsync(ct);
        if (withoutEmail.Count > 0)
        {
            foreach (var u in withoutEmail)
                u.Email = u.Role == Role.Owner ? options.OwnerEmail.Trim().ToLowerInvariant() : u.UserName + "@codebus.app";
            await db.SaveChangesAsync(ct);
        }

        if (!options.DemoData || await db.Trips.AnyAsync(ct)) return;

        // أمر المالك ٢٩ ديسمبر: لا بذر تجريبي على قاعدة فيها تاريخ حقيقي — ولو فُتح الإعداد.
        // السبب: بعد حذف الرحلات كلها أعاد الإقلاع زرع أربع رحلات تجريبية في قاعدة المالك.
        var hasHistory = await db.AuditLogs.AnyAsync(ct)
                         || await db.Tickets.AnyAsync(ct)
                         || await db.TreasuryTransactions.AnyAsync(ct)
                         || await db.Offices.AnyAsync(ct);
        if (hasHistory)
        {
            db.AuditLogs.Add(new CodeBus.Core.Domain.AuditLog
            {
                OccurredAtUtc = clock.UtcNow,
                UserName = "تهيئة النظام",
                RoleName = "نظام",
                Action = "رفض بذر بيانات تجريبية",
                EntityType = "System",
                EntityId = "DemoSeed",
                Details = "رُفض بذر البيانات التجريبية: القاعدة فيها تاريخ حقيقي (سجلات/تذاكر/حركات/مكاتب). لا تُزرع بيانات تجريبية في قاعدة المالك.",
                Machine = "DbSeeder"
            });
            await db.SaveChangesAsync(ct);
            return;
        }

        var owner = await db.Users.FirstAsync(u => u.Role == Role.Owner, ct);
        var now = clock.UtcNow;

        var main = new Office { Code = "OFF-01", Name = "المكتب الرئيسي - الجيزة", Phone = "0233333333", Address = "الجيزة - شارع الهرم", IsActive = true, CreatedAtUtc = now };
        var alex = new Office { Code = "OFF-02", Name = "مكتب الإسكندرية", Phone = "0344444444", Address = "الإسكندرية - محطة مصر", IsActive = true, CreatedAtUtc = now };
        db.Offices.AddRange(main, alex);
        await db.SaveChangesAsync(ct);

        var demoPassword = PasswordHasher.Hash(RandomDemoPassword());
        var people = new (string UserName, string FullName, Role Role, string Phone, int? OfficeId)[]
        {
            ("manager", "أحمد سعيد - مدير الحركة", Role.Manager, "01000000001", main.Id),
            ("accountant", "منى إبراهيم - المحاسبة", Role.Accountant, "01000000002", main.Id),
            ("supervisor", "خالد فؤاد - مشرف الرحلات", Role.Supervisor, "01000000003", main.Id),
            ("clerk", "سارة مصطفى - موظفة حجز", Role.BookingClerk, "01000000004", main.Id),
            ("clerk2", "عمرو حسن - موظف مكتب الإسكندرية", Role.BookingClerk, "01000000005", alex.Id)
        };
        foreach (var person in people)
        {
            if (await db.Users.AnyAsync(u => u.UserName == person.UserName, ct)) continue;
            db.Users.Add(new AppUser
            {
                UserName = person.UserName,
                Email = person.UserName + "@codebus.app",
                FullName = person.FullName,
                PasswordHash = demoPassword,
                Role = person.Role,
                Phone = person.Phone,
                OfficeId = person.OfficeId,
                IsActive = true,
                CreatedAtUtc = now,
                CreatedByUserId = owner.Id
            });
        }
        await db.SaveChangesAsync(ct);

        var buses = new[]
        {
            new Bus { Number = "101", SeatCapacity = 49, BusType = "مكيفة", OfficeId = main.Id, IsActive = true, CreatedAtUtc = now },
            new Bus { Number = "205", SeatCapacity = 45, BusType = "عادية", OfficeId = main.Id, IsActive = true, CreatedAtUtc = now },
            new Bus { Number = "310", SeatCapacity = 49, BusType = "VIP", OfficeId = alex.Id, IsActive = true, CreatedAtUtc = now },
            new Bus { Number = "118", SeatCapacity = 32, BusType = "ميني باص", OfficeId = main.Id, IsActive = true, CreatedAtUtc = now }
        };
        db.Buses.AddRange(buses);

        var drivers = new[]
        {
            new Driver { FullName = "حسن عبد العال", Phone = "01111110001", LicenseNumber = "DL-1001", OfficeId = main.Id, IsActive = true, CreatedAtUtc = now },
            new Driver { FullName = "رمضان محمود", Phone = "01111110002", LicenseNumber = "DL-1002", OfficeId = main.Id, IsActive = true, CreatedAtUtc = now },
            new Driver { FullName = "سيد الشريف", Phone = "01111110003", LicenseNumber = "DL-1003", OfficeId = alex.Id, IsActive = true, CreatedAtUtc = now }
        };
        db.Drivers.AddRange(drivers);
        await db.SaveChangesAsync(ct);

        var audit = new AuditService(db, clock);
        var trips = new TripService(db, clock, audit);
        var booking = new BookingService(db, clock, audit);
        var ownerActor = new Actor(owner.Id, owner.UserName, owner.Role, "تهيئة النظام");
        var clerk = await db.Users.FirstAsync(u => u.UserName == "clerk", ct);
        var clerk2 = await db.Users.FirstAsync(u => u.UserName == "clerk2", ct);
        var clerkActor = new Actor(clerk.Id, clerk.UserName, clerk.Role, "تهيئة النظام", clerk.OfficeId);
        var clerk2Actor = new Actor(clerk2.Id, clerk2.UserName, clerk2.Role, "تهيئة النظام", clerk2.OfficeId);

        var cairoNow = Fmt.ToCairo(now);
        var today = cairoNow.ToString("yyyy-MM-dd");
        var tomorrow = cairoNow.AddDays(1).ToString("yyyy-MM-dd");
        var afterTomorrow = cairoNow.AddDays(2).ToString("yyyy-MM-dd");

        var plan = new (CreateTripRequest Trip, Actor Actor)[]
        {
            (new CreateTripRequest { LineName = "القاهرة - الإسكندرية", OriginCity = "القاهرة", DestinationCity = "الإسكندرية", Date = tomorrow, Time = "08:00", BusId = buses[0].Id, DriverId = drivers[0].Id, DurationMinutes = 180, TicketPrice = 120m, OfficeId = main.Id, Notes = "خط سريع عبر الطريق الصحراوي" }, ownerActor),
            (new CreateTripRequest { LineName = "القاهرة - أسيوط", OriginCity = "القاهرة", DestinationCity = "أسيوط", Date = tomorrow, Time = "22:30", BusId = buses[1].Id, DriverId = drivers[1].Id, DurationMinutes = 420, TicketPrice = 250m, OfficeId = main.Id, Notes = "رحلة ليلية" }, ownerActor),
            (new CreateTripRequest { LineName = "القاهرة - المنصورة", OriginCity = "القاهرة", DestinationCity = "المنصورة", Date = today, Time = "16:00", BusId = buses[3].Id, DriverId = drivers[0].Id, DurationMinutes = 150, TicketPrice = 75m, OfficeId = main.Id }, ownerActor),
            (new CreateTripRequest { LineName = "الإسكندرية - مرسى مطروح", OriginCity = "الإسكندرية", DestinationCity = "مرسى مطروح", Date = afterTomorrow, Time = "06:00", BusId = buses[2].Id, DriverId = drivers[2].Id, DurationMinutes = 240, TicketPrice = 300m, OfficeId = alex.Id }, ownerActor)
        };

        var created = new List<Trip>();
        foreach (var item in plan)
        {
            var result = await trips.CreateAsync(item.Actor, item.Trip, ct);
            if (result.Succeeded && result.Value is not null) created.Add(result.Value);
        }

        var mainTrips = created.Where(t => t.OfficeId == main.Id).OrderBy(t => t.Id).ToList();
        var alexTrips = created.Where(t => t.OfficeId == alex.Id).OrderBy(t => t.Id).ToList();

        if (mainTrips.Count >= 1)
        {
            await booking.BookSeatAsync(new BookSeatRequest { TripId = mainTrips[0].Id, SeatNumber = 1, PassengerName = "محمد عبد الرحمن", PassengerPhone = "01111111111" }, clerkActor, ct);
            await booking.BookSeatAsync(new BookSeatRequest { TripId = mainTrips[0].Id, SeatNumber = 2, PassengerName = "هدى سالم", PassengerPhone = "01222222222" }, clerkActor, ct);
            await booking.BookSeatAsync(new BookSeatRequest { TripId = mainTrips[0].Id, SeatNumber = 5, PassengerName = "ياسر عبد الله", PassengerPhone = "01333333333" }, clerkActor, ct);
        }
        if (mainTrips.Count >= 2)
            await booking.BookSeatAsync(new BookSeatRequest { TripId = mainTrips[1].Id, SeatNumber = 12, PassengerName = "إيمان فتحي", PassengerPhone = "01444444444" }, clerkActor, ct);
        if (alexTrips.Count >= 1)
            await booking.BookSeatAsync(new BookSeatRequest { TripId = alexTrips[0].Id, SeatNumber = 3, PassengerName = "سامي درويش", PassengerPhone = "01555555555" }, clerk2Actor, ct);
    }
}
