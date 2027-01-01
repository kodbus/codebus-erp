using System.Security.Cryptography;
using System.Text;
using CodeBus.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// رقم التحقق القصير (أمر المالك ٢٧ ديسمبر، الفكرة ٦): لكل تذكرة وبوليصة وفاتورة رقم من ٦ خانات
/// يُطبع على المستند، ويُتحقق منه في شاشة واحدة: «صحيح» أو «غير صحيح» مع السبب.
/// الرقم مشتق من رقم المستند ونوعه، فلا يحتاج عمودًا جديدًا ولا يُحفظ في القاعدة،
/// ويتغيّر تغيّرًا كاملًا لو تغيّر رقم المستند.
/// </summary>
public static class VerificationService
{
    // بلا 0/O/1/I: يُقرأ من الورق بلا لبس.
    private const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string Salt = "codebus-verify-v1";

    public static readonly string[] Kinds = { "ticket", "shipment", "invoice" };

    public static string KindLabel(string kind) => kind switch
    {
        "ticket" => "تذكرة",
        "shipment" => "بوليصة شحن",
        "invoice" => "فاتورة",
        _ => "مستند"
    };

    /// <summary>الرقم القصير (٦ خانات) لمستند بنوعه ورقمه.</summary>
    public static string Code(string kind, string number)
    {
        var raw = Encoding.UTF8.GetBytes($"{Salt}|{kind}|{(number ?? string.Empty).Trim().ToUpperInvariant()}");
        var hash = SHA256.HashData(raw);
        var sb = new StringBuilder(6);
        for (var i = 0; i < 6; i++) sb.Append(Alphabet[hash[i] % Alphabet.Length]);
        return sb.ToString();
    }

    public static string Normalize(string? code)
    {
        var text = (code ?? string.Empty).ToUpperInvariant();
        var sb = new StringBuilder(6);
        foreach (var ch in text)
        {
            if (ch is ' ' or '-' or '\t') continue;
            // تصحيح الأخطاء الشائعة في القراءة من الورق.
            // O و I ليستا في الأبجدية أصلًا؛ تُسقطان لأنهما تُقرآن خطأً مكان 0 و1.
            // (L حرف صحيح في الأبجدية ولا يُسقط.)
            var c = ch;
            if (c is '0' or '1') continue;   // ليستا في الأبجدية أصلًا
            sb.Append(c);
        }
        return sb.ToString();
    }

    public sealed record Result(bool Ok, string Kind, string Number, string Reason, string? Date, string? Status);

    /// <summary>يتحقق من رقم مستند ورقمه القصير. يعيد «صحيح» أو «غير صحيح» مع السبب.</summary>
    public static async Task<Result> VerifyAsync(CodeBusDbContext db, string? number, string? code, CancellationToken ct = default)
    {
        var num = (number ?? string.Empty).Trim();
        var typed = Normalize(code);
        if (num.Length == 0) return new Result(false, "", "", "اكتب رقم المستند أولًا.", null, null);
        if (typed.Length == 0) return new Result(false, "", "", "اكتب رقم التحقق المطبوع على المستند.", null, null);

        var kind = num.StartsWith("SHP-", StringComparison.OrdinalIgnoreCase) ? "shipment"
                 : num.StartsWith("INV-", StringComparison.OrdinalIgnoreCase) ? "invoice"
                 : "ticket";

        string? date = null, status = null;
        var exists = false;

        if (kind == "shipment")
        {
            var s = await db.Shipments.AsNoTracking().FirstOrDefaultAsync(x => x.Code == num, ct);
            if (s is not null)
            {
                exists = true;
                date = s.AtUtc.ToString("yyyy-MM-dd");
                status = s.VoidedAtUtc is not null ? "مبطلَة" : (s.IsPaid ? "مدفوعة" : "غير مدفوعة");
            }
        }
        else if (kind == "invoice")
        {
            var inv = await db.SalesInvoices.AsNoTracking().FirstOrDefaultAsync(x => x.Number == num, ct);
            if (inv is not null)
            {
                exists = true;
                date = inv.IssuedAtUtc.ToString("yyyy-MM-dd");
                status = "صادرة";
            }
        }
        else
        {
            var t = await db.Tickets.AsNoTracking().FirstOrDefaultAsync(x => x.TicketNumber == num, ct);
            if (t is not null)
            {
                exists = true;
                date = t.IssuedAtUtc.ToString("yyyy-MM-dd");
                status = t.Status == CodeBus.Core.Domain.TicketStatus.Issued ? "سارية" : "ملغاة";
            }
        }

        if (!exists)
            return new Result(false, kind, num, $"لا يوجد {KindLabel(kind)} بهذا الرقم في النظام.", null, null);

        var expected = Code(kind, num);
        if (!string.Equals(expected, typed, StringComparison.Ordinal))
            return new Result(false, kind, num, "رقم التحقق لا يطابق رقم المستند — قد يكون الرقم مقروءًا خطأ أو المستند غير أصلي.", date, status);

        return new Result(true, kind, num, "المستند صحيح: رقمه ورقم تحققه متطابقان.", date, status);
    }
}
