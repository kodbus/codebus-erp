using System;
using System.IO;
using System.Linq;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قاعدة المالك الثابتة: زر واتساب يرسل المستند PDF وحده بلا أي نص.
/// هذه الاختبارات تحرس ألا يعود أي زر إلى إرسال نص عبر wa.me?text=
/// </summary>
public class WhatsAppPdfOnlyTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CodeBus.Web", "Views")))
            dir = dir.Parent;
        if (dir is null) throw new InvalidOperationException("لم يُعثر على جذر المشروع");
        return dir.FullName;
    }

    private static string View(string relative) =>
        File.ReadAllText(Path.Combine(RepoRoot(), "src", "CodeBus.Web", "Views", relative));

    [Theory]
    [InlineData("Invoices/Index.cshtml")]
    [InlineData("Tickets/View.cshtml")]
    public void No_whatsapp_button_sends_text(string view)
    {
        var text = View(view);
        // لا يوجد أي رابط واتساب يحمل ?text= (نص في المحادثة) — الملف فقط.
        Assert.DoesNotContain("wa.me/@waPhone?text=", text);
        Assert.DoesNotContain("?text=' + encodeURIComponent", text);
        Assert.DoesNotContain("'https://wa.me/' + ph + '?text=", text);
    }

    [Fact]
    public void Invoice_screen_has_pdf_whatsapp_and_separate_text_copy()
    {
        var text = View("Invoices/Index.cshtml");
        Assert.Contains("data-inv-wa=", text);
        Assert.Contains("/Invoices/Pdf/", text);
        Assert.Contains("data-inv-copy=", text);
    }

    [Fact]
    public void Ticket_screen_sends_pdf_only_and_keeps_text_as_separate_copy()
    {
        var text = View("Tickets/View.cshtml");
        Assert.Contains("sendPdfOnly(", text);
        Assert.Contains("waCopyText", text);
    }

    [Fact]
    public void Invoices_controller_exposes_pdf_action()
    {
        var path = Path.Combine(RepoRoot(), "src", "CodeBus.Web", "Controllers", "InvoicesController.cs");
        var code = File.ReadAllText(path);
        Assert.Contains("public async Task<IActionResult> Pdf(int id", code);
        Assert.Contains("application/pdf", code);
    }
}
