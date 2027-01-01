using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// طريقة الدفع على التذكرة (طلب المالك ٢٤ ديسمبر): تُعرض الطريقة كما سُجّلت،
/// والتذكرة متعددة الطرق تُعرض بتوزيعها، وبلا تسجيل تُعرض «غير مسجّلة» بلا اختراع قيمة.
/// </summary>
public class PaySplitTests
{
    [Fact(DisplayName = "نقدي فقط")]
    public void Cash_Only() => Assert.Equal("400.00 ج.م نقدي", Fmt.PaySplit(400m, 0m, 0m, 0m));

    [Fact(DisplayName = "محفظة فقط")]
    public void Wallet_Only() => Assert.Equal("370.00 ج.م محفظة", Fmt.PaySplit(0m, 370m, 0m, 0m));

    [Fact(DisplayName = "إنستاباي فقط")]
    public void Insta_Only() => Assert.Equal("250.00 ج.م إنستاباي", Fmt.PaySplit(0m, 0m, 250m, 0m));

    [Fact(DisplayName = "توزيع: 200 نقدي + 170 محفظة")]
    public void Split_Cash_And_Wallet() => Assert.Equal("200.00 ج.م نقدي + 170.00 ج.م محفظة", Fmt.PaySplit(200m, 170m, 0m, 0m));

    [Fact(DisplayName = "ثلاث طرق معًا")]
    public void Three_Methods() => Assert.Equal("100.00 ج.م نقدي + 100.00 ج.م محفظة + 100.00 ج.م إنستاباي", Fmt.PaySplit(100m, 100m, 100m, 0m));

    [Fact(DisplayName = "بلا أي طريقة مسجّلة: «غير مسجّلة» ولا نخترع قيمة")]
    public void Nothing_Recorded() => Assert.Equal("غير مسجّلة", Fmt.PaySplit(0m, 0m, 0m, 0m));
}
