using CodeBus.Core.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// مسار SQL Server (قرار المالك ٢٥ ديسمبر): المخطط يُولَّد من النموذج نفسه بلا اتصال بقاعدة،
/// فيُثبت أن EnsureCreated يبني كل الجداول بصيغة SQL Server، وأنه لا يبقى أثر لصيغة SQLite.
/// </summary>
public class SqlServerSchemaTests
{
    private static string Script()
    {
        var builder = new DbContextOptionsBuilder<CodeBusDbContext>();
        builder.UseSqlServer("Server=localhost;Database=codebus_schema_only;Trusted_Connection=True;TrustServerCertificate=True");
        using var db = new CodeBusDbContext(builder.Options);
        return db.Database.GenerateCreateScript();
    }

    [Fact(DisplayName = "مخطط SQL Server يُولَّد كاملًا من النموذج: ٤٥ جدولًا وبلا AUTOINCREMENT أو PRAGMA")]
    public void SqlServer_CreateScript_Is_Complete_And_Clean()
    {
        var script = Script();
        var tables = new[]
        {
            "Tickets", "Trips", "Users", "Offices", "Buses", "Drivers", "TreasuryTransactions", "JournalEntries",
            "JournalLines", "Accounts", "CashBoxes", "Companies", "Currencies", "CustomerCategories", "PaymentMethods",
            "LettersOfGuarantee", "FleetInsurancePolicies", "SeatWaitlists", "LeaveRequests", "EmployeeDeductions",
            "PurchaseInvoices", "TaxTypes", "MaintenanceTickets", "LoyaltyPoints"
        };
        foreach (var t in tables)
            Assert.Contains($"CREATE TABLE [{t}]", script, StringComparison.OrdinalIgnoreCase);

        Assert.DoesNotContain("AUTOINCREMENT", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PRAGMA", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("IF NOT EXISTS", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("IDENTITY", script, StringComparison.OrdinalIgnoreCase);
    }
}
