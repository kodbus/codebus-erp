using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل ربط لوحات بتروآب (أمر المالك ٢٨ ديسمبر): الملف قد يصل برقم المركبة وحده («734»)
/// والحافلة لوحتها فيها حروف («GFH-734») أو بلا لوحة ورقمها هو المعرّف — كلها تُربط.
/// </summary>
public class PetroPlateMatchTests
{
    private static Dictionary<string, Bus> Index(params Bus[] buses)
        => PetroAppImportService.PlateIndex(buses);

    [Fact(DisplayName = "قاعدة المالك ٣٠ ديسمبر: لوحة بتروآب الناقصة رقمًا تُربط بالبادئة إن كانت وحيدة، وتُترك للمالك إن تشابهت")]
    public void Short_Plate_Matches_Unique_Prefix_Only()
    {
        var a = new Bus { Id = 11, Number = "2729", PlateNumber = "RNA-2729" };
        var b = new Bus { Id = 12, Number = "2616", PlateNumber = "RNA-2616" };
        var idx = Index(a, b);
        Assert.Equal(11, PetroAppImportService.FindBus(idx, "RNA-272")!.Id);
        Assert.Equal(12, PetroAppImportService.FindBus(idx, "RNA-261")!.Id);
        // لوحة بادئتها عند حافلتين ⇒ لا تخمين: لا ربط، ويُسأل المالك.
        var c = new Bus { Id = 13, Number = "2720", PlateNumber = "RNA-2720" };
        Assert.Null(PetroAppImportService.FindBus(Index(a, c), "RNA-272"));
        // التطابق التام لا تُغلبه البادئة.
        var d = new Bus { Id = 14, Number = "272", PlateNumber = "RNA-272" };
        Assert.Equal(14, PetroAppImportService.FindBus(Index(a, d), "RNA-272")!.Id);
    }

    [Fact(DisplayName = "رقم المركبة وحده يربط الحافلة ذات اللوحة الحروفية، والحافلة بلا لوحة تربط برقمها")]
    public void Numeric_Plate_Matches_Bus_With_Lettered_Plate_And_Number_Only_Bus()
    {
        var a = new Bus { Id = 1, Number = "734", PlateNumber = "GFH-734" };
        var b = new Bus { Id = 2, Number = "481", PlateNumber = null };
        var c = new Bus { Id = 3, Number = "2729", PlateNumber = "أ ن ر 2729" };
        var idx = Index(a, b, c);
        Assert.Equal(1, PetroAppImportService.FindBus(idx, "734")!.Id);
        Assert.Equal(2, PetroAppImportService.FindBus(idx, "481")!.Id);
        Assert.Equal(3, PetroAppImportService.FindBus(idx, "2729")!.Id);
        // التطابق التام يبقى أولًا
        Assert.Equal(1, PetroAppImportService.FindBus(idx, "GFH-734")!.Id);
        // لوحة غريبة لا تُربط بأحد
        Assert.Null(PetroAppImportService.FindBus(idx, "9999"));
    }

    [Fact(DisplayName = "لوحة بأرقام عربية تُطبَّع إلى أرقام إنجليزية قبل المطابقة")]
    public void Arabic_Indic_Digits_Are_Normalized()
    {
        Assert.Equal("734", PetroAppImportService.NormalizePlate("٧٣٤"));
        var a = new Bus { Id = 5, Number = "734", PlateNumber = "GFH-734" };
        Assert.Equal(5, PetroAppImportService.FindBus(Index(a), "٧٣٤")!.Id);
    }

    [Theory(DisplayName = "نص مكان الصورة ليس لوحة: «There is no image» يُرفض، و«GFH-734» و«734» يُقبلان")]
    [InlineData("There is no image", false)]
    [InlineData("there is no image", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("GFH-734", true)]
    [InlineData("734", true)]
    [InlineData("\u0667\u0663\u0664", true)]
    public void Placeholder_Text_Is_Not_A_Plate(string? plate, bool real)
    {
        Assert.Equal(real, PetroAppImportService.PlateIsReal(plate));
        if (real) Assert.False(string.IsNullOrWhiteSpace(PetroAppImportService.PlateOrNull(plate)));
        else Assert.Null(PetroAppImportService.PlateOrNull(plate));
    }
}
