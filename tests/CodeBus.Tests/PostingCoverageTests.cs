using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>تغطية الترحيل (البند ١): كل مستند له قيد، والتقرير يكشف الناقص بلا أن يعدّل شيئًا.</summary>
public class PostingCoverageTests
{
    [Fact(DisplayName = "تغطية الترحيل: حركة خزينة بلا قيد وتذكرة صيانة بتكلفة بلا قيد تُكتشفان")]
    public async Task Finds_documents_without_entries()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        // مكتب حقيقي: القاعدة ترفض حركة خزينة على مكتب غير موجود (أمر main ٢٥ ديسمبر).
        var office = new Office { Code = "CV-1", Name = "مكتب تغطية", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        db.TreasuryTransactions.Add(new TreasuryTransaction
        {
            OccurredAtUtc = new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc),
            Direction = LedgerDirection.In, Amount = 100m, Method = "cash", Category = "بيع تذكرة",
            Description = "حركة بلا قيد", UserId = 1, OfficeId = office.Id
        });
        db.MaintenanceTickets.Add(new MaintenanceTicket
        {
            Number = "MT-TEST-COV1", BusId = 1, OfficeId = 1, FaultType = "فرامل",
            LaborCost = 50m, PartsCost = 100m, Status = MaintenanceTicketStatus.Open,
            OpenedAtUtc = new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc), CreatedByUserId = 1
        });
        await db.SaveChangesAsync();

        // الترحيل التلقائي يرحّل الحركة عند الحفظ، فنحذف قيودها لنصنع حالة «مستند بلا قيد».
        await db.Database.ExecuteSqlRawAsync("DELETE FROM JournalLines");
        await db.Database.ExecuteSqlRawAsync("DELETE FROM JournalEntries");

        var cov = await PostingCoverageService.AuditAsync(db);

        Assert.Equal(1, cov.TreasuryChecked);
        Assert.Equal(1, cov.TreasuryMissing);
        Assert.Equal(1, cov.MaintenanceChecked);
        Assert.Equal(1, cov.MaintenanceMissing);
        Assert.False(cov.Clean);
        Assert.Equal(2, cov.TotalMissing);
        Assert.Contains(cov.Gaps, g => g.Kind == "حركات خزينة");
        Assert.Contains(cov.Gaps, g => g.Kind == "تذاكر صيانة");
    }

    [Fact(DisplayName = "تغطية الترحيل: بلا مستندات ناقصة تكون التغطية نظيفة")]
    public async Task Clean_when_nothing_missing()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var cov = await PostingCoverageService.AuditAsync(db);
        Assert.True(cov.Clean);
        Assert.Equal(0, cov.TotalMissing);
        Assert.Empty(cov.Gaps);
    }
}
