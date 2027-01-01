using CodeBus.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// تغطية الترحيل (البند ١ في قائمة الفجوات: «ترحيل تلقائي لقيد متوازن من كل مستند»):
/// يفحص كل مستند يجب أن يكون له قيد، ويقول كم مستندًا بلا قيد وبأي نوع.
/// فحص فقط — لا يُرحّل ولا يعدّل شيئًا؛ الترحيل يتم من زر «ترحيل الناقص» في اليومية أو عند إنشاء المستند.
/// </summary>
public static class PostingCoverageService
{
    public sealed record Gap(string Kind, int Count, string Note);

    public sealed record Coverage(
        int TreasuryChecked, int TreasuryMissing,
        int MaintenanceChecked, int MaintenanceMissing,
        IReadOnlyList<Gap> Gaps,
        int TreasurySkipped = 0, IReadOnlyList<int>? SkippedIds = null)
    {
        public int TotalMissing => TreasuryMissing + MaintenanceMissing;
        public bool Clean => TotalMissing == 0;
        /// <summary>حركات بلا قيد لكنها مسجَّلة في جدول التجاوزات: مطابقة لقيد مستورد، لا تُرحَّل.</summary>
        public int TotalSkipped => TreasurySkipped;
        public IReadOnlyList<int> Skipped => SkippedIds ?? Array.Empty<int>();
    }

    public static async Task<Coverage> AuditAsync(CodeBusDbContext db, CancellationToken ct = default)
    {
        // ١) حركات الخزينة: لكل حركة قيد مصدره treasury ومعرّفه رقم الحركة.
        var movementIds = await db.TreasuryTransactions.AsNoTracking().Select(t => t.Id).ToListAsync(ct);
        var postedIds = await db.JournalEntries.AsNoTracking()
            .Where(e => e.SourceType == TreasuryPostingService.SourceType)
            .Select(e => e.SourceId)
            .ToListAsync(ct);
        var posted = postedIds.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // جدول التجاوزات: حركات طابقها المالك بقيد مستورد (لا تُرحَّل). تُقرأ هنا أيضًا حتى تقول الشاشتان الرقم نفسه.
        var skippedIds = new List<int>();
        try
        {
            skippedIds = await db.Database.SqlQueryRaw<int>("SELECT TransactionId AS Value FROM TreasuryPostingSkips").ToListAsync(ct);
        }
        catch { /* الجدول قد لا يكون موجودًا بعد على قاعدة قديمة — الفحص يبقى صحيحًا بلا استثناءه. */ }
        var skippedSet = skippedIds.ToHashSet();
        var missingIds = movementIds.Where(id => !posted.Contains(id.ToString()) && !skippedSet.Contains(id)).ToList();
        var treasuryMissing = missingIds.Count;
        var skippedCount = movementIds.Count(id => !posted.Contains(id.ToString()) && skippedSet.Contains(id));

        // ٢) تذاكر الصيانة: كل تذكرة عليها تكلفة (قطع أو عمل أو مستندات) يجب أن يكون لها قيد.
        var maint = await db.MaintenanceTickets.AsNoTracking()
            .Select(t => new { t.Id, t.LaborCost, t.PartsCost, t.DocsCost, t.JournalEntryId })
            .ToListAsync(ct);
        var maintChecked = maint.Count(t => t.LaborCost + t.PartsCost + t.DocsCost > 0);
        var maintMissing = maint.Count(t => t.LaborCost + t.PartsCost + t.DocsCost > 0 && t.JournalEntryId == null);

        var gaps = new List<Gap>();
        if (treasuryMissing > 0)
            gaps.Add(new Gap("حركات خزينة", treasuryMissing, "تُرحَّل من «ترحيل الناقص الآن» في قيود اليومية."));
        if (maintMissing > 0)
            gaps.Add(new Gap("تذاكر صيانة", maintMissing, "التذكرة بلا قيد: تُرحَّل من فاتورة/مصروف الصيانة المرتبط بها."));

        if (skippedCount > 0)
            gaps.Add(new Gap("مطابقة لقيد مستورد", skippedCount,
                "مسجَّلة في جدول التجاوزات — مطابقتها بقيد مستورد ولا تُرحَّل."));

        return new Coverage(movementIds.Count, treasuryMissing, maintChecked, maintMissing, gaps, skippedCount, skippedIds);
    }
}
