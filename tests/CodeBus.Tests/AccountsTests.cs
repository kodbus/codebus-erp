using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBus.Tests;

/// <summary>اختبارات قفل: دليل الحسابات — الدليل الجاهز ٣١ حسابًا (٢٩ القديمة + المحفظة ١٠٣٠ + التأمينات ٢٠٢٠)، ومنع تكرار الكود، ومنع حذف حساب مستخدم في قيود.</summary>
public class AccountsTests
{
    private static Actor Owner(CodeBusDbContext db)
    {
        var u = db.Users.First(x => x.Role == Role.Owner);
        return new Actor(u.Id, u.UserName, Role.Owner, "اختبار", null);
    }

    [Fact(DisplayName = "الدليل الجاهز: ٣١ حسابًا (٢٩ القديمة + المحفظة ١٠٣٠ + التأمينات المستحقة ٢٠٢٠) بنفس أكواد القديمة وأسمائها")]
    public async Task Seed_Adds_TwentyNine_Accounts()
    {
        using var app = new WebApp();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
        var svc = scope.ServiceProvider.GetRequiredService<AccountService>();

        var result = await svc.SeedAsync(Owner(db));
        Assert.True(result.Succeeded, result.Error);

        var list = await svc.ListAsync();
        // ٢٩ حسابًا من القديمة + المحفظة ١٠٣٠ + التأمينات ٢٠٢٠ + الإهلاك ٥١٠٠ + ضريبة القيمة المضافة ٢٠٣٠
        // + أرصدة محافظ الركاب ٢٠٦٠ + مستحق لمكاتب أخرى ٢٠٧٠ (أُضيفا مع المحفظة وتقاسم المكاتب) = ٣٥
        Assert.Equal(35, list.Count);
        Assert.Contains(list, a => a.Code == "2030" && a.Name == "ضريبة القيمة المضافة المستحقة" && a.Type == "liab" && a.Nature == "cr");
        Assert.Contains(list, a => a.Code == "5100" && a.Name == "مصروف إهلاك");
        Assert.Contains(list, a => a.Code == "1030" && a.Name == "محفظة إلكترونية");
        Assert.Equal("1010", list[0].Code);
        Assert.Equal("نقدية", list[0].Name);
        Assert.Equal("asset", list[0].Type);
        Assert.Equal("dr", list[0].Nature);
        Assert.Contains(list, a => a.Code == "2010" && a.Name == "موردون (دائنون)" && a.Nature == "cr");
        Assert.Contains(list, a => a.Code == "5070" && a.Name == "مردودات" && a.Type == "exp");
    }

    [Fact(DisplayName = "الدليل الجاهز آمن التكرار: الثانية تضيف صفرًا، ولا تتكرر الأكواد، ولا يُمحى تعديل المالك")]
    public async Task Seed_Twice_Is_Safe()
    {
        using var app = new WebApp();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
        var svc = scope.ServiceProvider.GetRequiredService<AccountService>();
        var actor = Owner(db);

        var first = await svc.SeedAsync(actor);
        Assert.True(first.Succeeded, first.Error);
        Assert.True(first.Value > 0);

        // المالك عدّل اسم حساب موجود: البذر الثاني لا يمسّه
        var cash = await db.Accounts.FirstAsync(a => a.Code == "1010");
        cash.Name = "خزينة المكتب الرئيسي (تعديل المالك)";
        await db.SaveChangesAsync();

        var second = await svc.SeedAsync(actor);
        Assert.True(second.Succeeded, second.Error);
        Assert.Equal(0, second.Value);

        var codes = await db.Accounts.Select(a => a.Code).ToListAsync();
        Assert.Equal(codes.Count, codes.Distinct().Count());
        var again = await db.Accounts.AsNoTracking().FirstAsync(a => a.Code == "1010");
        Assert.Equal("خزينة المكتب الرئيسي (تعديل المالك)", again.Name);
    }

    [Fact(DisplayName = "لا يُحفظ كودان متطابقان، والحساب المستخدم في قيد لا يُحذف")]
    public async Task Duplicate_Code_And_Used_Account_Are_Blocked()
    {
        using var app = new WebApp();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
        var svc = scope.ServiceProvider.GetRequiredService<AccountService>();
        var actor = Owner(db);

        var first = await svc.SaveAsync(actor, null, "1010", "خزينة", "asset", "dr");
        Assert.True(first.Succeeded, first.Error);
        var dup = await svc.SaveAsync(actor, null, "1010", "أخرى", "asset", "dr");
        Assert.False(dup.Succeeded);
        Assert.Equal("duplicate_code", dup.Code);

        db.JournalEntries.Add(new JournalEntry
        {
            EntryDate = "2026-12-21", CreatedAtUtc = DateTime.UtcNow, Memo = "قيد", SourceType = "manual",
            CreatedBy = "اختبار", Reference = "",
            Lines = new List<JournalLine> { new() { AccountCode = "1010", Debit = 100, Credit = 0, Memo = "" } }
        });
        await db.SaveChangesAsync();

        var del = await svc.DeleteAsync(actor, first.Value.Id);
        Assert.False(del.Succeeded);
        Assert.Equal("in_use", del.Code);
    }
}
