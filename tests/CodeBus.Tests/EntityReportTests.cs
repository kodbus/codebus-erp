using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>تقرير المكاتب وتقرير الحافلات: صف لكل كيان + إجمالي + «غير موزّع» بلا أي توزيع تقديري.</summary>
public class EntityReportTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, EntityReportService Svc)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        return (fx, db, new EntityReportService(db, new SettingsService(db)));
    }

    [Fact(DisplayName = "تقرير المكاتب: مبيعات ومصروفات كل مكتب وصافي الدخل والإجمالي")]
    public async Task Offices_report_groups_sales_and_expenses_per_office()
    {
        var (fx, db, svc) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var o1 = new Office { Code = "O1", Name = "مكتب أول", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var o2 = new Office { Code = "O2", Name = "مكتب ثان", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(o1, o2);
        await db.SaveChangesAsync();
        var trip = new Trip { Code = "T1", LineName = "خط", DepartureAtUtc = new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc), OfficeId = o1.Id, SeatCapacity = 50, TicketPrice = 100m };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        db.Tickets.AddRange(
            new Ticket { TicketNumber = "K1", TripId = trip.Id, SeatNumber = 1, PassengerName = "أ", Price = 100m, PaidAmount = 100m, OfficeId = o1.Id, IssuedAtUtc = new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc), Status = TicketStatus.Issued },
            new Ticket { TicketNumber = "K2", TripId = trip.Id, SeatNumber = 2, PassengerName = "ب", Price = 100m, Discount = 10m, PaidAmount = 90m, OfficeId = o1.Id, IssuedAtUtc = new DateTime(2026, 12, 11, 9, 0, 0, DateTimeKind.Utc), Status = TicketStatus.Issued },
            new Ticket { TicketNumber = "K3", TripId = trip.Id, SeatNumber = 3, PassengerName = "ج", Price = 100m, PaidAmount = 100m, OfficeId = o2.Id, IssuedAtUtc = new DateTime(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc), Status = TicketStatus.Issued },
            new Ticket { TicketNumber = "K4", TripId = trip.Id, SeatNumber = 4, PassengerName = "د", Price = 100m, PaidAmount = 100m, OfficeId = o2.Id, IssuedAtUtc = new DateTime(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc), Status = TicketStatus.Cancelled });
        db.Expenses.Add(new Expense { OfficeId = o1.Id, Category = "وقود", Amount = 50m, OccurredAtUtc = new DateTime(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc) });
        await db.SaveChangesAsync();

        var r = await svc.OfficesAsync(new DateTime(2026, 12, 1), new DateTime(2026, 12, 31));
        var first = r.Rows.Single(x => x.Name == "مكتب أول");
        var second = r.Rows.Single(x => x.Name == "مكتب ثان");
        Assert.Equal(190m, first.Sales);          // 100 + (100 − 10)
        Assert.Equal(50m, first.Expenses);
        Assert.Equal(140m, first.Net);
        Assert.Equal(100m, second.Sales);          // الملغاة لا تُحسب
        Assert.Equal(0m, second.Expenses);
        Assert.Null(r.Unallocated);
    }

    [Fact(DisplayName = "تقرير الحافلات: إيراد الحافلة وتفصيل مصروفاتها وصافي الربح")]
    public async Task Buses_report_splits_expenses_per_bus()
    {
        var (fx, db, svc) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var office = new Office { Code = "OB", Name = "مكتب", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        var bus = new Bus { Number = "1234", SeatCapacity = 50 };
        db.Buses.Add(bus);
        await db.SaveChangesAsync();
        var trip = new Trip
        {
            Code = "TB", LineName = "خط", BusNumber = "1234", OfficeId = office.Id, SeatCapacity = 50, TicketPrice = 100m,
            DepartureAtUtc = new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc), DriverPay = 300m, SupervisorPay = 100m
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        db.Tickets.Add(new Ticket { TicketNumber = "KB1", TripId = trip.Id, SeatNumber = 1, PassengerName = "أ", Price = 1000m, PaidAmount = 1000m, OfficeId = office.Id, IssuedAtUtc = new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc), Status = TicketStatus.Issued });
        db.FuelLogs.Add(new FuelLog { BusId = bus.Id, OfficeId = office.Id, Date = new DateTime(2026, 12, 10), Litres = 100m, Cost = 200m });
        db.BusMaintenances.Add(new BusMaintenance { BusId = bus.Id, OfficeId = office.Id, Date = new DateTime(2026, 12, 11), Cost = 150m, Type = "زيت" });
        db.Expenses.Add(new Expense { OfficeId = office.Id, BusId = bus.Id, Category = "مصروف رحلة", Amount = 50m, OccurredAtUtc = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc) });
        await db.SaveChangesAsync();

        var r = await svc.BusesAsync(new DateTime(2026, 12, 1), new DateTime(2026, 12, 31));
        var row = r.Rows.Single(x => x.Name == "1234");
        Assert.Equal(1000m, row.Revenue);
        Assert.Equal(200m, row.Fuel);
        Assert.Equal(300m, row.DriverPay);
        Assert.Equal(100m, row.SupervisorPay);
        Assert.Equal(150m, row.Maintenance);
        Assert.Equal(50m, row.TripExpenses);
        Assert.Equal(800m, row.Expenses);
        Assert.Equal(200m, row.Net);
    }

    [Fact(DisplayName = "غير الموزّع: مصروف بلا مكتب معروف يظهر في سطر «غير موزّع» ولا يُوزَّع")]
    public async Task Unallocated_expense_shows_in_own_row()
    {
        var (fx, db, svc) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        db.Offices.Add(new Office { Code = "ON", Name = "مكتب", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow });
        db.Expenses.Add(new Expense { OfficeId = 999, Category = "عام", Amount = 70m, OccurredAtUtc = new DateTime(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc) });
        await db.SaveChangesAsync();
        var r = await svc.OfficesAsync(new DateTime(2026, 12, 1), new DateTime(2026, 12, 31));
        Assert.NotNull(r.Unallocated);
        Assert.Equal(70m, r.Unallocated!.Expenses);
        Assert.Equal(0m, r.Rows.Sum(x => x.Expenses));
    }

    [Fact(DisplayName = "السنة المالية تتبع إعداد المحاسبة: بداية من الشهر المحفوظ")]
    public async Task Fiscal_year_range_follows_settings()
    {
        var (fx, db, svc) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        Assert.Equal(1, await svc.FiscalStartMonthAsync());
        await new SettingsService(db).SetAsync(SettingsService.FiscalStartMonth, "7", default);
        Assert.Equal(7, await svc.FiscalStartMonthAsync());
        var (from, to) = EntityReportService.FiscalYearRange(2026, 7);
        Assert.Equal(new DateTime(2026, 7, 1), from);
        Assert.Equal(new DateTime(2027, 6, 30), to);
    }
}
