using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>اختبارات قفل: المحطات الوسيطة ومحطات الصعود والنزول على الرحلة.</summary>
public class TripStationsTests
{
    [Fact]
    public void Intermediate_Keeps_Order_And_Skips_Blank()
    {
        var json = TripService.BuildIntermediate(new[] { "طهطا", "", "المراغة" }, new[] { "10:30", "11:00", "" });
        Assert.Equal("طهطا|10:30;المراغة", json);
        var back = TripService.IntermediateOf(json);
        Assert.Equal(2, back.Count);
        Assert.Equal("طهطا", back[0].Name);
        Assert.Equal("10:30", back[0].Time);
        Assert.Equal("المراغة", back[1].Name);
        Assert.Equal(string.Empty, back[1].Time);
    }

    [Fact]
    public void Intermediate_Empty_Is_Null()
    {
        Assert.Null(TripService.BuildIntermediate(null, null));
        Assert.Null(TripService.BuildIntermediate(new[] { " ", "" }, new[] { "09:00", "" }));
        Assert.Empty(TripService.IntermediateOf(null));
    }

    [Fact]
    public void Station_Ids_Are_Sorted_Unique_And_RoundTrip()
    {
        var json = TripService.BuildStationIds(new[] { 7, 3, 7, 0, -2, 3 });
        Assert.Equal("3,7", json);
        Assert.Equal(new[] { 3, 7 }, TripService.StationIdsOf(json));
    }

    [Fact]
    public void Station_Ids_Empty_Is_Null_And_Empty_List()
    {
        Assert.Null(TripService.BuildStationIds(null));
        Assert.Null(TripService.BuildStationIds(Array.Empty<int>()));
        Assert.Empty(TripService.StationIdsOf(""));
        Assert.Empty(TripService.StationIdsOf(null));
    }
}
