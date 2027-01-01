using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٥١ — عمولة البيع: نسبة من مبيعات الموظف (تذاكر أصدرها ولم تُلغَ) في الشهر،
/// وتدخل الصافي، والافتراضي ٠ = لا عمولة ولا تغيير في أي مرتب.
/// </summary>
public class CommissionTests
{
    [Fact(DisplayName = "عمولة ١٠٪ على مبيعات الموظف تُضاف للصافي، والإلغاء لا يُحسب، والافتراضي صفر")]
    public async Task Commission_Is_Computed_From_Sales()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 20, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "CM", Name = "مكتب العمولة", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var seller = new AppUser { UserName = "seller1", FullName = "بائع", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(seller);
        await db.SaveChangesAsync();
        var bus = new Bus { Number = "CM-1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Buses.Add(bus);
        await db.SaveChangesAsync();
        var trip = new Trip
        {
            Code = "R-20261210-0001", LineName = "خط الاختبار", OriginCity = "القاهرة", DestinationCity = "سوهاج",
            DepartureAtUtc = new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc), BusNumber = "CM-1",
            SeatCapacity = 40, CreatedAtUtc = fx.Clock.UtcNow, CreatedByUserId = seller.Id, OfficeId = office.Id, BusId = bus.Id
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        var emp = new Employee { FullName = "موظف المبيعات", Salary = 3000m, Allowances = 0m, IsActive = true, OfficeId = office.Id, UserId = seller.Id };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();

        // مبيعات: 3 تذاكر صادرة (100 + 200 + 300) وتذكرة ملغاة 500
        var baseDate = new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);
        foreach (var (price, status, i) in new[] { (100m, TicketStatus.Issued, 0), (200m, TicketStatus.Issued, 1), (300m, TicketStatus.Issued, 2), (500m, TicketStatus.Cancelled, 3) })
        {
            db.Tickets.Add(new Ticket
            {
                TicketNumber = $"T-CM-{i}", TripId = trip.Id, SeatNumber = i + 1, PassengerName = "راكب",
                Price = price, Status = status, IssuedAtUtc = baseDate.AddDays(i), IssuedByUserId = seller.Id, OfficeId = office.Id
            });
        }
        await db.SaveChangesAsync();

        var settings = new SettingsService(db);
        var sheet = new PayrollSheetService(db, settings, fx.Clock);

        var before = await sheet.BuildAsync("2026-12", null);
        Assert.Equal(0m, before.Rows.Single(r => r.EmployeeId == emp.Id).Commission);

        await settings.SetAsync(SettingsService.HrSalesCommissionPercent, "10");
        var after = await sheet.BuildAsync("2026-12", null);
        var row = after.Rows.Single(r => r.EmployeeId == emp.Id);
        Assert.Equal(60m, row.Commission);                       // 10٪ من 600 (بدون الملغاة)
        Assert.Equal(decimal.Round(row.Basic + row.Allowances + 60m - row.Deduction - row.Insurance - row.Advances, 2), row.Net);
    }
}
