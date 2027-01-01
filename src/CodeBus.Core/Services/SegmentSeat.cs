namespace CodeBus.Core.Services;

/// <summary>
/// أجزاء الخط (أمر المالك ٣٠ ديسمبر): قاعدة واحدة تحدد هل يتقاطع جزءان من الخط أم لا.
/// الترتيب من <c>Station.Order</c>. أي جزء ناقص الطرفين أو محطته بلا ترتيب يُعامَل كالخط كله،
/// فيبقى السلوك القديم (الكرسي مقفول للرحلة كلها) ولا يمكن أن يبيع البرنامج المقعد مرتين.
/// </summary>
public static class SegmentSeat
{
    /// <summary>هل يتقاطع الجزءان؟ (نصف مفتوح: من المحطة إلى ما قبل محطة النزول).</summary>
    public static bool Overlaps(int? aFrom, int? aTo, int? bFrom, int? bTo, IReadOnlyDictionary<int, int> order)
    {
        // جزء بلا محطتين = الخط كله ⇒ يتقاطع مع أي شيء.
        if (aFrom is null || aTo is null || bFrom is null || bTo is null) return true;
        if (!order.TryGetValue(aFrom.Value, out var a1) || !order.TryGetValue(aTo.Value, out var a2)) return true;
        if (!order.TryGetValue(bFrom.Value, out var b1) || !order.TryGetValue(bTo.Value, out var b2)) return true;
        // محطة بلا ترتيب (صفر أو أقل) لا يُبنى عليها حساب.
        if (a1 <= 0 || a2 <= 0 || b1 <= 0 || b2 <= 0) return true;
        // الاتجاه لا يهم: الصعود قد يكون في اتجاه القاهرة أو الصعيد، فيُرتَّب الطرفان قبل المقارنة.
        if (a1 > a2) (a1, a2) = (a2, a1);
        if (b1 > b2) (b1, b2) = (b2, b1);
        // تقاطع نصف مفتوح: [a1,a2) مع [b1,b2).
        return a1 < b2 && b1 < a2;
    }
}
