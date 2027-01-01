using CodeBus.Core.Data;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل: أي عمود تاريخ في النموذج يجب أن يُصحَّح على SQL Server إن كان نصًّا —
/// وإلا سقطت الشاشة التي تقرأه بـInvalidCastException (String→DateTime).
/// </summary>
public class SchemaDateGuardTests
{
    [Fact(DisplayName = "أعمدة التاريخ في النموذج كلها مفحوصة للتصحيح، وSQL التصحيح يذكر العمود والجدول")]
    public async Task DateColumns_Are_Covered()
    {
        await using var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var db = await fx.CreateAsync();
        var cols = SqlServerSchemaFix.DateColumns(db.Model).ToList();
        Assert.NotEmpty(cols);
        // الأعمدة التي أسقطت الشاشات فعليًا اليوم يجب أن تكون داخلة في التصحيح
        Assert.Contains(cols, c => c.Table == "MaintenanceTickets" && c.Column == "HiddenAtUtc");
        Assert.Contains(cols, c => c.Table == "MaintenanceTickets" && c.Column == "OpenedAtUtc");

        var sql = SqlServerSchemaFix.BuildDateFixSql("MaintenanceTickets", "HiddenAtUtc");
        Assert.Contains("ALTER TABLE [MaintenanceTickets] ALTER COLUMN [HiddenAtUtc] datetime2 NULL", sql);
        Assert.Contains("TRY_CONVERT(datetime2", sql);
    }
}
