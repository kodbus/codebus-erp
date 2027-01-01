using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل قاعدة البيانات (أمر المالك ٢٩ ديسمبر): لا حذف لمستندات المال والتشغيل من أي شاشة،
/// ويُفتح فقط للمسارين المأمور بهما (تصفير رحلات ملغاة · حذف بوليصة «بلا أثر»).
/// </summary>
public class DeleteLockTests
{
    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-dellock-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        db.Companies.Add(new Company { Code = "MAIN", Name = "الشركة", IsBase = true, CreatedAtUtc = DateTime.UtcNow });
        db.SaveChanges();
        return db;
    }

    [Fact(DisplayName = "قفل الحذف: المكتب لا يُحذف من أي شاشة، والرسالة عربية واضحة")]
    public async Task Office_Delete_Is_Blocked()
    {
        await using var db = Db();
        var office = new Office { Code = "A", Name = "مكتب", IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();

        db.Offices.Remove(office);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        Assert.Contains("لا حذف", ex.Message);
        Assert.Equal(1, await db.Offices.CountAsync());
    }

    [Fact(DisplayName = "قفل الحذف: يُفتح للمسار المأمور وحده ثم يعود مقفولًا")]
    public async Task Delete_Allowed_Only_When_Explicitly_Opened()
    {
        await using var db = Db();
        var office = new Office { Code = "B", Name = "مكتب ٢", IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();

        db.AllowHardDelete = true;
        db.Offices.Remove(office);
        await db.SaveChangesAsync();
        Assert.Equal(0, await db.Offices.CountAsync());

        db.AllowHardDelete = false;
        var again = new Office { Code = "C", Name = "مكتب ٣", IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Offices.Add(again);
        await db.SaveChangesAsync();
        db.Offices.Remove(again);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }
}
