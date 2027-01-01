using CodeBus.Core.Data;
using Xunit;

namespace CodeBus.Tests;

/// <summary>ترجمة DDL من SQLite إلى SQL Server: تُختبر كنص، بلا قاعدة، على نفس أوامر الخدمات الحقيقية.</summary>
public class SqliteToSqlServerDdlTests
{
    [Fact(DisplayName = "جدول الورديات: AUTOINCREMENT يصير IDENTITY والتنسيق صالح لـSQL Server")]
    public void Translates_shifts_table()
    {
        var sqlite = "CREATE TABLE IF NOT EXISTS Shifts (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, OfficeId INTEGER NOT NULL, UserId INTEGER NOT NULL, OpenedAtUtc TEXT NOT NULL, OpeningFloat TEXT NOT NULL, ClosedAtUtc TEXT NULL, IsOpen INTEGER NOT NULL DEFAULT 1, ClosedBy TEXT NULL);";
        var sql = SqliteToSqlServerDdl.Translate(sqlite);
        Assert.Contains("IF OBJECT_ID(N'[dbo].[Shifts]', N'U') IS NULL", sql);
        Assert.Contains("[Id] INT NOT NULL IDENTITY(1,1) PRIMARY KEY", sql);
        Assert.Contains("[OpenedAtUtc] NVARCHAR(MAX) NOT NULL", sql);
        Assert.DoesNotContain("AUTOINCREMENT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("INTEGER", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TEXT", sql);
        Assert.DoesNotContain("IF NOT EXISTS", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact(DisplayName = "أسماء الأعمدة المقتبسة تصير [..] والمفتاح النصي يبقى مفتاحًا")]
    public void Translates_quoted_identifiers_and_text_key()
    {
        var sqlite = "CREATE TABLE IF NOT EXISTS \"AppSettings\" (\"Key\" TEXT NOT NULL PRIMARY KEY, \"Value\" TEXT NOT NULL);";
        var sql = SqliteToSqlServerDdl.Translate(sqlite);
        Assert.Contains("[Key] NVARCHAR(450) NOT NULL PRIMARY KEY", sql);
        Assert.Contains("[Value] NVARCHAR(MAX) NOT NULL", sql);
        Assert.Contains("[dbo].[AppSettings]", sql);
    }

    [Fact(DisplayName = "المُعترِض على SQL Server: يترجم إنشاء الجدول، ويتخطى PRAGMA وALTER بصيغة SQLite، ويترك أوامر EF كما هي")]
    public void Interceptor_rewrites_sqlite_specific_statements()
    {
        Assert.Contains("IDENTITY(1,1)", SqliteDdlOnSqlServerInterceptor.Rewrite("CREATE TABLE IF NOT EXISTS X (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT);"));
        Assert.Equal("SELECT 1;", SqliteDdlOnSqlServerInterceptor.Rewrite("PRAGMA journal_mode=WAL;"));
        var alter = SqliteDdlOnSqlServerInterceptor.Rewrite("ALTER TABLE \"Users\" ADD COLUMN \"Email\" TEXT NULL;");
        Assert.Contains("IF COL_LENGTH('dbo.Users', 'Email') IS NULL", alter);
        Assert.Contains("ALTER TABLE [Users] ADD [Email] NVARCHAR(MAX) NULL", alter);
        var ef = "SELECT [t].[Id] FROM [Tickets] AS [t] WHERE [t].[Id] = @__id_0";
        Assert.Equal(ef, SqliteDdlOnSqlServerInterceptor.Rewrite(ef));
        var insert = "INSERT INTO \"Accounts\" (\"Code\") VALUES ('2030')";
        Assert.Equal(insert, SqliteDdlOnSqlServerInterceptor.Rewrite(insert));
    }

    [Fact(DisplayName = "عمود باسم كلمة محجوزة (Percent) يُقتبس، وفهرس IF NOT EXISTS يُترجم، والمفتاح النصي يقصر إلى 450")]
    public void Translates_reserved_words_and_indexes()
    {
        var table = SqliteToSqlServerDdl.Translate("CREATE TABLE IF NOT EXISTS Seasons (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,\n  Name TEXT NOT NULL DEFAULT '',\n  Percent REAL NOT NULL DEFAULT 0);");
        Assert.Contains("[Percent] FLOAT NOT NULL DEFAULT 0", table);

        var idx = SqliteToSqlServerDdl.TranslateIndex("CREATE INDEX IF NOT EXISTS IX_ShiftPlans_Emp_Date ON ShiftPlans (EmployeeId, Date);");
        Assert.Contains("IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ShiftPlans_Emp_Date')", idx);
        Assert.Contains("CREATE INDEX [IX_ShiftPlans_Emp_Date] ON [ShiftPlans] ([EmployeeId], [Date]);", idx);

        var uq = SqliteToSqlServerDdl.TranslateIndex("CREATE UNIQUE INDEX IF NOT EXISTS UX_X ON Tickets (TripId, SeatNumber) WHERE Status = 1;");
        Assert.Contains("CREATE UNIQUE INDEX [UX_X] ON [Tickets] ([TripId], [SeatNumber]) WHERE Status = 1;", uq);
        Assert.True(SqliteToSqlServerDdl.IsCreateIndex("CREATE INDEX IF NOT EXISTS X ON Y (Z);"));
    }

    [Fact(DisplayName = "أمر ليس إنشاء جدول يمرّ كما هو بلا ترجمة")]
    public void Leaves_other_statements_untouched()
    {
        var sql = "ALTER TABLE \"Trips\" ADD COLUMN \"DepartedAtUtc\" TEXT NULL;";
        Assert.Equal(sql, SqliteToSqlServerDdl.Translate(sql));
        Assert.False(SqliteToSqlServerDdl.IsCreateTable(sql));
    }
}
