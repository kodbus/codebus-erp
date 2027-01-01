using System.Text.RegularExpressions;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل تنسيق قوالب PDF: يمنع أن يلتصق البيان العربي بقيمته في أي قالب.
/// سبب وجوده: خرجت تذكرة ٨٠ مم بنص «رقم التذكرةT-20261221-...» لأن الصف كان يضع القيمة والبيان في عمودين متقابلين بلا فاصل.
/// </summary>
public class PdfLayoutTests
{
    private static DirectoryInfo PdfSourceDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "CodeBus.Web", "Pdf");
            if (Directory.Exists(candidate)) return new DirectoryInfo(candidate);
            dir = dir.Parent;
        }
        throw new InvalidOperationException("لم يُعثر على مجلد قوالب PDF (src/CodeBus.Web/Pdf) — لا يمكن تشغيل قفل التنسيق.");
    }

    [Fact(DisplayName = "قفل PDF: لا قالب يجمع بيانًا عربيًا وقيمته داخل نص واحد")]
    public void NoTemplate_GluesLabelToValue()
    {
        var files = PdfSourceDir().GetFiles("*.cs", SearchOption.AllDirectories);
        Assert.NotEmpty(files);

        // بصمة العيب: حرف عربي ملتصق مباشرة بفتح متغيّر داخل نفس السلسلة، بلا مسافة ولا فاصل.
        var glued = new Regex(@"[؀-ۿ]\{", RegexOptions.Compiled);
        foreach (var file in files)
        {
            var text = File.ReadAllText(file.FullName);
            Assert.False(glued.IsMatch(text), $"القالب {file.Name} يجمع البيان والقيمة في نص واحد بلا فاصل.");
        }
    }

    [Fact(DisplayName = "قفل PDF: صف البيان/القيمة يضع البيان يمينًا والقيمة يسارًا مع عمود ثابت يمنع الالتصاق")]
    public void RowHelper_KeepsLabelAndValueApart()
    {
        var main = PdfSourceDir().GetFiles("CodeBusPdf.cs", SearchOption.AllDirectories).Single();
        var source = File.ReadAllText(main.FullName);

        var start = source.IndexOf("void Row(ColumnDescriptor", StringComparison.Ordinal);
        Assert.True(start > 0, "لم يُعثر على صف البيان/القيمة المشترك في CodeBusPdf.cs.");
        var end = source.IndexOf("\n    }", start, StringComparison.Ordinal);
        Assert.True(end > start, "تعذّر تحديد نهاية صف البيان/القيمة.");
        var body = source[start..end];

        Assert.Contains("ConstantItem", body);                 // عمود البيان ثابت العرض
        Assert.Contains("AlignRight", body);                   // البيان ملتصق بالطرف الأيمن
        Assert.Contains("AlignLeft", body);                    // القيمة ملتصقة بالطرف الأيسر
        Assert.Contains("PaddingLeft", body);                  // حشوة تفصل بينهما
    }
}
