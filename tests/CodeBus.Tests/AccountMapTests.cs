using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// خريطة الحسابات (البند ٦): ما تعرضه الشاشة يجب أن يطابق ما يُرحَّل فعلًا.
/// كل صف يحمل مثال حركة حقيقية، والاختبار يمرّرها على كود الترحيل ويقارن الطرفين.
/// </summary>
public class AccountMapTests
{
    [Fact(DisplayName = "خريطة الحسابات: كل صف مطابق لما يُرحَّل فعلًا في كود الترحيل")]
    public void Every_row_matches_the_real_posting()
    {
        var failures = new List<string>();
        foreach (var row in AccountMapCatalog.All)
        {
            var (dr, cr, _) = TreasuryPostingService.Map(row.Sample, 37);
            var expectedDr = row.Debit.StartsWith("خزينة المكتب", StringComparison.Ordinal) ? AccountingService.OfficeCashCode(37) : row.Debit.Split(' ')[0];
            var expectedCr = row.Credit.StartsWith("خزينة المكتب", StringComparison.Ordinal) ? AccountingService.OfficeCashCode(37) : row.Credit.Split(' ')[0];
            if (dr != expectedDr || cr != expectedCr)
                failures.Add($"{row.Kind}: المعروض {row.Debit}/{row.Credit} — المرحَّل {dr}/{cr}");
        }
        Assert.True(failures.Count == 0, string.Join(" | ", failures));
    }

    [Fact(DisplayName = "خريطة الحسابات: كل حساب مذكور في الخريطة موجود في دليل الحسابات")]
    public void Every_account_exists_in_the_chart()
    {
        var known = CodeBus.Core.Services.AccountService.Seed.Select(a => a.Code).Concat(AccountingService.Accounts.Select(a => a.Code)).ToHashSet();
        foreach (var row in AccountMapCatalog.All)
        {
            foreach (var side in new[] { row.Debit, row.Credit })
            {
                if (side.StartsWith("خزينة المكتب", StringComparison.Ordinal)) continue;
                var code = side.Split(' ')[0];
                Assert.True(known.Contains(code), $"حساب غير معروف في الخريطة: {code} ({row.Kind})");
            }
        }
    }
}
