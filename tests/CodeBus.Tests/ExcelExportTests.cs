using System.IO.Compression;
using System.Text;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر المالك ٢٥ ديسمبر: تصدير Excel لكل تقرير — ملف .xlsx حقيقي بلا مكتبات خارجية،
/// بعربية سليمة واتجاه من اليمين لليسار وأرقام حقيقية.
/// </summary>
public class ExcelExportTests
{
    private static string Read(ZipArchive zip, string path)
    {
        var e = zip.GetEntry(path);
        Assert.NotNull(e);
        using var r = new StreamReader(e!.Open(), Encoding.UTF8);
        return r.ReadToEnd();
    }

    [Fact(DisplayName = "ملف Excel: حزمة صحيحة فيها الورقة والترويسة والعربية والأرقام")]
    public void Build_Produces_Valid_Xlsx()
    {
        var bytes = Excel.Build("التذاكر",
            new[] { "رقم التذكرة", "الراكب", "السعر" },
            new[]
            {
                new[] { "T-1", "محمود الكودي", "370.00" },
                new[] { "T-2", "سالم <علي> & شركاه", "0" }
            });

        Assert.True(bytes.Length > 500);
        using var ms = new MemoryStream(bytes);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);

        Assert.NotNull(zip.GetEntry("[Content_Types].xml"));
        Assert.NotNull(zip.GetEntry("xl/workbook.xml"));
        Assert.NotNull(zip.GetEntry("xl/worksheets/sheet1.xml"));

        var sheet = Read(zip, "xl/worksheets/sheet1.xml");
        Assert.Contains("رقم التذكرة", sheet);
        Assert.Contains("محمود الكودي", sheet);
        Assert.Contains("T-2", sheet);
        Assert.Contains("rightToLeft=\"1\"", sheet);
        // الأرقام خلايا رقمية لا نصية
        Assert.Contains("<v>370.00</v>", sheet);
        // الهروب من محارف XML
        Assert.Contains("&lt;علي&gt; &amp; شركاه", sheet);
        // اسم الورقة
        Assert.Contains("التذاكر", Read(zip, "xl/workbook.xml"));
    }

    [Fact(DisplayName = "لا صفوف: الترويسة وحدها تبقى ملفًا صالحًا")]
    public void Build_With_No_Rows_Still_Valid()
    {
        var bytes = Excel.Build("فارغ", new[] { "أ", "ب" }, Array.Empty<string[]>());
        using var ms = new MemoryStream(bytes);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        var sheet = Read(zip, "xl/worksheets/sheet1.xml");
        Assert.Contains(">أ<", sheet);
        Assert.DoesNotContain("<row r=\"2\"", sheet);
    }
}
