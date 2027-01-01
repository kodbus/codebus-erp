using CodeBus.Core.Data;
using Xunit;

namespace CodeBus.Tests;

/// <summary>ضمانة `SqlDialect` نفسها: الفرع الواحد الذي تعتمد عليه كل استعلامات ADO المباشرة.</summary>
public class SqlDialectTests
{
    [Fact(DisplayName = "LIMIT 1 تتحول إلى SELECT TOP (1) على SQL Server")]
    public void LimitOne_To_TopOne()
    {
        var sql = SqlDialect.Apply("SELECT Id FROM Shifts WHERE UserId=@u ORDER BY Id DESC LIMIT 1", true);
        Assert.Equal("SELECT TOP 1 Id FROM Shifts WHERE UserId=@u ORDER BY Id DESC", sql);
    }

    [Fact(DisplayName = "LIMIT @n تتحول إلى TOP (@n) على SQL Server")]
    public void LimitParameter_To_TopParameter()
    {
        var sql = SqlDialect.Apply("SELECT Id FROM TicketArchive ORDER BY Id DESC LIMIT @n", true);
        Assert.Equal("SELECT TOP (@n) Id FROM TicketArchive ORDER BY Id DESC", sql);
    }

    [Fact(DisplayName = "النص على SQLite يبقى كما هو حرفيًا")]
    public void Sqlite_Untouched()
    {
        const string sql = "SELECT Id FROM Shifts ORDER BY Id DESC LIMIT 1";
        Assert.Equal(sql, SqlDialect.Apply(sql, false));
    }

    [Fact(DisplayName = "نص بلا LIMIT لا يتغيّر، وDISTINCT يبقى بعد TOP")]
    public void NoLimit_And_Distinct()
    {
        const string plain = "SELECT Id FROM Shifts WHERE IsOpen = 1";
        Assert.Equal(plain, SqlDialect.Apply(plain, true));
        Assert.Equal("SELECT DISTINCT TOP 5 Id FROM Shifts", SqlDialect.Apply("SELECT DISTINCT Id FROM Shifts LIMIT 5", true));
    }
}
