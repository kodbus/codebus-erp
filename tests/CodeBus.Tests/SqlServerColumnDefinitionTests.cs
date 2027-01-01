using CodeBus.Core.Data;
using Xunit;

namespace CodeBus.Tests;

/// <summary>شبكة الأمان العامة: تعريف العمود الذي يُضاف تلقائيًا على SQL Server.</summary>
public class SqlServerColumnDefinitionTests
{
    [Theory(DisplayName = "أنواع النموذج تُترجم إلى تعريف عمود صالح على SQL Server")]
    [InlineData(typeof(string), false, "nvarchar(max) NOT NULL DEFAULT N''")]
    [InlineData(typeof(string), true, "nvarchar(max) NULL")]
    [InlineData(typeof(int), false, "int NOT NULL DEFAULT 0")]
    [InlineData(typeof(int?), true, "int NULL")]
    [InlineData(typeof(long), false, "bigint NOT NULL DEFAULT 0")]
    [InlineData(typeof(bool), false, "bit NOT NULL DEFAULT 0")]
    [InlineData(typeof(decimal), false, "decimal(18,2) NOT NULL DEFAULT 0")]
    [InlineData(typeof(double), false, "float NOT NULL DEFAULT 0")]
    [InlineData(typeof(DateTime), true, "datetime2 NULL")]
    [InlineData(typeof(DateTime), false, "datetime2 NULL")]
    [InlineData(typeof(Guid), true, "uniqueidentifier NULL")]
    [InlineData(typeof(byte[]), false, "varbinary(max) NOT NULL DEFAULT 0x")]
    public void Maps(Type type, bool nullable, string expected)
        => Assert.Equal(expected, DatabaseInitializer.SqlServerColumnDefinition(type, nullable));

    [Fact(DisplayName = "كل تعريف ينتهي بـNULL أو بقيمة افتراضية — لا عمود غير قابل للعدم بلا افتراضي")]
    public void Always_Safe_For_Existing_Rows()
    {
        foreach (var t in new[] { typeof(string), typeof(int), typeof(decimal), typeof(bool), typeof(DateTime) })
        {
            var def = DatabaseInitializer.SqlServerColumnDefinition(t, false);
            Assert.True(def.Contains("DEFAULT", StringComparison.OrdinalIgnoreCase) || def.EndsWith("NULL", StringComparison.OrdinalIgnoreCase),
                $"{t.Name}: {def}");
        }
    }
}
