using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>البند ٥٤: مستند موظف بتاريخ صلاحية، وتنبيه على القريب من الانتهاء، ولا حذف.</summary>
public class EmployeeDocTests
{
    [Fact(DisplayName = "المستندات: تُسجَّل بتاريخ انتهاء، ويُنبَّه على القريب منها، وتُوقف بلا حذف")]
    public async Task Docs_Save_Expiry_Toggle()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        db.Employees.Add(new Employee { FullName = "محمد سعد", Job = "كاشير", Salary = 5000m, IsActive = true, CreatedAtUtc = now });
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        var docs = new EmployeeDocService(db, fx.Clock, audit);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var empId = db.Employees.Select(e => e.Id).First();

        var today = Fmt.ToCairo(now).Date;
        var soon = today.AddDays(10).ToString("yyyy-MM-dd");
        var past = today.AddDays(-5).ToString("yyyy-MM-dd");
        var issued = today.AddYears(-1).ToString("yyyy-MM-dd");

        var ok = await docs.SaveAsync(actor, 0, empId, "عقد عمل", "عقد عمل ٢٠٢٦", "C-1", issued, soon, null);
        Assert.True(ok.Succeeded, ok.Error);
        var soonDoc = await docs.SaveAsync(actor, 0, empId, "شهادة صحية", "شهادة صحية", null, issued, past, null);
        Assert.True(soonDoc.Succeeded, soonDoc.Error);

        var list = await docs.ListAsync(empId, false);
        Assert.Equal(2, list.Count);
        Assert.True(list.Single(d => d.Title == "عقد عمل ٢٠٢٦").Expiring);
        Assert.True(list.Single(d => d.Title == "شهادة صحية").Expired);

        Assert.False((await docs.SaveAsync(actor, 0, empId, "عقد عمل", "x", null, soon, issued, null)).Succeeded);   // انتهاء قبل إصدار
        Assert.False((await docs.SaveAsync(actor, 0, 9999, "عقد عمل", "عقد", null, null, null, null)).Succeeded);   // موظف غير موجود

        Assert.True((await docs.ToggleAsync(actor, ok.Value!.Id)).Succeeded);
        Assert.Single(await docs.ListAsync(empId, false));                 // الموقوف لا يظهر افتراضيًا
        Assert.Equal(2, (await docs.ListAsync(empId, true)).Count);        // ويبقى في السجل
    }
}
