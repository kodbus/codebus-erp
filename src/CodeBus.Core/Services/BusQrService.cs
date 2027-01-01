using QRCoder;

namespace CodeBus.Core.Services;

/// <summary>
/// الدفعة د: QR على الحافلة — رمز لكل حافلة يفتح كارت الحافلة نفسه على الجوال،
/// يُطبع ويُلصق على الزجاج فيصل الميكانيكي أو السائق إلى ملفها بمسح واحد.
/// الترميز محلي بلا خدمة خارجية وبلا إنترنت وقت الطباعة.
/// </summary>
public static class BusQrService
{
    /// <summary>الرابط الذي يفتحه المسح: كارت الحافلة على نفس الموقع.</summary>
    public static string UrlFor(string baseUrl, int busId)
        => $"{baseUrl.TrimEnd('/')}/Fleet/BusCard/{busId}";

    /// <summary>صورة PNG لرمز QR (بلا مكتبة رسم — QRCoder يكتب PNG مباشرة).</summary>
    public static byte[] Png(string text, int pixelsPerModule = 8)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(string.IsNullOrWhiteSpace(text) ? "-" : text, QRCodeGenerator.ECCLevel.Q);
        return new PngByteQRCode(data).GetGraphic(Math.Clamp(pixelsPerModule, 2, 20));
    }
}
