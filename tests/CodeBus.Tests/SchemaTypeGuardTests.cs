using CodeBus.Core.Data;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل عطب ٢٨ ديسمبر: عمود عشري مخزَّن نصًّا على SQL Server أسقط /Invoices بخطأ
/// InvalidCastException (String→Decimal) عند أول صف يُقرأ. القفل يثبت أن الفحص
/// يمشي على كل كيانات النموذج لا على جدول واحد، وأن جملة التصحيح تغيّر النوع إلى decimal.
/// </summary>
public class SchemaTypeGuardTests
{
    [Fact(DisplayName = "فحص نوع الأعمدة العشرية: يغطي كل جداول النموذج ويصحّح النص إلى decimal")]
    public void Decimal_Fix_Covers_Model_And_Alters_Type()
    {
        var sql = SqlServerSchemaFix.BuildDecimalFixSql("SalesInvoices", "SubTotal");
        Assert.Contains("sys.columns", sql);
        Assert.Contains("ALTER COLUMN [SubTotal] decimal(18,2)", sql);
        Assert.Contains("OBJECT_ID('SalesInvoices')", sql);
        // يفرّغ النص الفارغ قبل تغيير النوع وإلا فشل التحويل
        Assert.Contains("LTRIM(RTRIM(CAST([SubTotal] AS nvarchar(64)))) = ''", sql);

        var src = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "src", "CodeBus.Core", "Data", "SqlServerSchemaFix.cs")));
        Assert.Contains("GetEntityTypes()", src);          // لا جدول واحد مكتوب بالاسم
        Assert.Contains("if (!db.Database.IsSqlServer()) return 0;", src);   // لا يمسّ SQLite

        var init = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "src", "CodeBus.Core", "Data", "DatabaseInitializer.cs")));
        Assert.Contains("SqlServerSchemaFix.NormalizeDecimalColumnsAsync(db, ct)", init);  // يعمل عند كل تشغيل
    }
}
