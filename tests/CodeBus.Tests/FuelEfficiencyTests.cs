using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

public class FuelEfficiencyTests
{
    private static FuelLog L(int id, int bus, int day, decimal litres, int? km) => new()
    {
        Id = id, BusId = bus, Date = new DateTime(2026, 12, day), Litres = litres, OdometerKm = km
    };

    [Fact]
    public void Computes_litres_per_100km_from_odometer()
    {
        // ١٠٠٠ كم بين أول تعبئة وآخرها، واللترات بعد الأولى = ٢٠٠+٢٠٠ = ٤٠٠ ⇒ ٤٠ لتر/١٠٠كم.
        var logs = new[] { L(1, 7, 1, 300, 10000), L(2, 7, 5, 200, 10500), L(3, 7, 9, 200, 11000) };
        var rows = FuelEfficiency.Compute(logs, id => "حافلة " + id);
        var r = Assert.Single(rows);
        Assert.Equal("حافلة 7", r.Bus);
        Assert.Equal(1000, r.Km);
        Assert.Equal(400m, r.Litres);
        Assert.Equal(40.0m, r.Per100);
        Assert.False(r.Alert);
    }

    [Fact]
    public void Flags_last_fill_above_twenty_percent_of_average()
    {
        // المعدل ٤٠ لتر/١٠٠كم، وآخر تعبئة ٣٠٠ لتر على ٥٠٠ كم = ٦٠ ⇒ تجاوز ٢٠٪ ⇒ تنبيه.
        var logs = new[] { L(1, 3, 1, 300, 5000), L(2, 3, 5, 200, 5500), L(3, 3, 9, 200, 6000), L(4, 3, 12, 300, 6500) };
        var r = Assert.Single(FuelEfficiency.Compute(logs, id => "ب"));
        Assert.Equal(46.7m, r.Per100);   // (200+200+300)/1500*100 = 46.7
        Assert.True(r.LastPer100.HasValue);
        Assert.True(r.Alert);
    }

    [Fact]
    public void Skips_bus_with_one_fill_or_missing_odometer()
    {
        var logs = new[] { L(1, 9, 1, 300, null), L(2, 9, 3, 200, 1000), L(3, 11, 1, 100, 2000) };
        Assert.Empty(FuelEfficiency.Compute(logs, id => "x"));
    }
}
