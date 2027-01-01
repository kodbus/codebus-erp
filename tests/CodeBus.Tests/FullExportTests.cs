using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>تصدير كل البيانات (البند ٧٧): ورقة لكل جدول، بترويسة عربية وبعدد سطور مطابق.</summary>
public class FullExportTests
{
    [Fact(DisplayName = "التصدير الكامل يخرج كل الجداول الأساسية بترويساتها وعدد سطورها")]
    public async Task Exports_every_core_table()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        db.Buses.Add(new Bus { Number = "2616", BusType = "VIP", SeatCapacity = 50, OfficeId = 1, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow });
        await db.SaveChangesAsync();

        var sheets = await new FullExportService(db).BuildAllAsync();
        Assert.NotEmpty(sheets);
        foreach (var name in new[] { "tickets.csv", "trips.csv", "treasury.csv", "journal.csv", "expenses.csv", "buses.csv", "drivers.csv", "customers.csv", "maintenance.csv" })
            Assert.Contains(sheets, s => s.FileName == name);

        var buses = sheets.Single(s => s.FileName == "buses.csv");
        Assert.Equal(1, buses.Rows);
        Assert.Contains("الحافلة", buses.Csv);
        Assert.Contains("2616", buses.Csv);
        Assert.StartsWith("\uFEFF", buses.Csv); // BOM ليفتح بالعربي في Excel
        Assert.Contains("رقم التذكرة", sheets.Single(s => s.FileName == "tickets.csv").Csv);
    }
}
