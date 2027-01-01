using System.Net;
using System.Text;
using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل ربط eTrack (أمر المالك ٢٧ ديسمبر): التوقيع كما في دليل الـAPI، كلمة المرور مشفّرة ولا تُعرض،
/// الربط بيد المالك، المزامنة تقرأ المواقع وتخزّنها، وخطأ الصلاحية 10007 يوقف بلا إعادة محاولة.
/// </summary>
public class ETrackTests
{
    private sealed class FakeBox : ISecretBox
    {
        public string Protect(string plain) => "enc:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));
        public string? Unprotect(string cipher)
        {
            if (!cipher.StartsWith("enc:", StringComparison.Ordinal)) return null;
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(cipher[4..])); } catch { return null; }
        }
    }

    private sealed class Stub : HttpMessageHandler
    {
        private readonly Func<string, string> _respond;
        public List<string> Urls { get; } = new();
        public Stub(Func<string, string> respond) => _respond = respond;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Urls.Add(request.RequestUri!.ToString());
            var body = _respond(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    [Fact(DisplayName = "التوقيع مطابق لمثال الدليل: md5(md5(password)+time)")]
    public void Sign_Matches_Doc_Example()
        => Assert.Equal("3844afd2c3bf68f0f3f4aa0a9ee8ee6c", ETrackClient.Sign("Abc@34590", 1556243443));

    [Fact(DisplayName = "التوكن يُقرأ من authorization، والمواقع من track بكل حقولها")]
    public async Task Authorize_And_Track_Parse()
    {
        var stub = new Stub(path => path.Contains("authorization")
            ? "{\"record\":{\"access_token\":\"TOK123\",\"expires_in\":7200},\"code\":0}"
            : "{\"record\":[{\"imei\":\"358899123456789\",\"latitude\":22.583197,\"longitude\":113.909813,\"speed\":41,\"course\":195,\"accstatus\":1,\"battery\":100,\"datastatus\":2,\"mileage\":51654,\"todaymileage\":15654,\"fuel\":\"2.6\",\"gpstime\":1419906052}],\"code\":0}");
        var client = new ETrackClient(new HttpClient(stub), "https://api.etrack.vip");

        var auth = await client.AuthorizeAsync("kodbus", "Abc@34590");
        Assert.True(auth.Succeeded, auth.Error);
        Assert.Equal("TOK123", auth.Value);
        Assert.Contains("signature=", stub.Urls[0]);

        var track = await client.TrackAsync("TOK123", new[] { "358899123456789" });
        Assert.True(track.Succeeded, track.Error);
        var p = Assert.Single(track.Value!);
        Assert.Equal(41, p.SpeedKmh);
        Assert.Equal(51654, p.MileageM);
        Assert.Equal(100, p.Battery);
        Assert.Equal(2, p.DataStatus);
    }

    [Fact(DisplayName = "خطأ 10007 يُعلَن خطأ صلاحية — لا إعادة محاولة صامتة")]
    public async Task Permission_Error_Is_Flagged()
    {
        var stub = new Stub(_ => "{\"code\":10007,\"message\":\"no permission\"}");
        var client = new ETrackClient(new HttpClient(stub), "https://api.etrack.vip");
        var r = await client.AuthorizeAsync("kodbus", "x");
        Assert.False(r.Succeeded);
        Assert.True(r.IsPermissionError);
    }

    private static async Task<(TestDb fx, CodeBusDbContext db, ETrackService svc, ETrackSettingsService settings, Actor owner, Actor clerk)> SetupAsync(Stub stub)
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        var settings = new SettingsService(db);
        await settings.EnsureTableAsync();
        var box = new FakeBox();
        var es = new ETrackSettingsService(settings, box);
        var ownerUser = new AppUser { UserName = "ownET", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var clerkUser = new AppUser { UserName = "clkET", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.AddRange(ownerUser, clerkUser);
        await db.SaveChangesAsync();
        var client = new ETrackClient(new HttpClient(stub), "https://api.etrack.vip");
        return (fx, db, new ETrackService(db, fx.Clock, es, client), es,
            new Actor(ownerUser.Id, "ownET", Role.Owner, "اختبار"),
            new Actor(clerkUser.Id, "clkET", Role.BookingClerk, "اختبار"));
    }

    [Fact(DisplayName = "كلمة المرور تُحفظ مشفّرة ولا تُقرأ من الشاشة، والإعداد يعلن «محفوظة» فقط")]
    public async Task Password_Is_Encrypted_And_Never_Exposed()
    {
        var (fx, db, _svc, settings, owner, _c) = await SetupAsync(new Stub(_ => "{\"code\":0}"));
        await using var _fx = fx; await using var _db = db;

        await settings.SaveAsync(true, "kodbus", "93988", 5, 10000);
        await settings.SetPasswordAsync("Abc@34590");

        var stored = await new SettingsService(db).GetAsync(ETrackSettingsService.KeyPassword, "");
        Assert.DoesNotContain("Abc@34590", stored);            // لا نصّ صريح في القاعدة
        Assert.StartsWith("enc:", stored);

        var cfg = await settings.GetAsync();
        Assert.True(cfg.Enabled);
        Assert.True(cfg.HasPassword);
        Assert.Equal("kodbus", cfg.Account);
        Assert.Equal("93988", cfg.CustomerId);
        Assert.Equal(5, cfg.PollMinutes);
    }

    [Fact(DisplayName = "الربط بيد المالك وحده، والموظف يُرفض")]
    public async Task Link_Is_Owner_Only()
    {
        var (fx, db, svc, _s, owner, clerk) = await SetupAsync(new Stub(_ => "{\"code\":0}"));
        await using var _fx = fx; await using var _db = db;

        Assert.False((await svc.LinkAsync(clerk, "358899123456789", "باص 2729", "2729")).Succeeded);
        var ok = await svc.LinkAsync(owner, "358899123456789", "باص 2729", "2729");
        Assert.True(ok.Succeeded, ok.Error);
        Assert.Equal("باص 2729", ok.Value!.Label);
        Assert.False((await svc.LinkAsync(owner, "abc", "باص", null)).Succeeded);   // IMEI غير رقمي
    }

    [Fact(DisplayName = "المزامنة تخزّن آخر موقع ومسافة الجهاز لكل جهاز مربوط")]
    public async Task Sync_Stores_Position_And_Mileage()
    {
        var stub = new Stub(path => path.Contains("authorization")
            ? "{\"record\":{\"access_token\":\"TOK\",\"expires_in\":7200},\"code\":0}"
            : "{\"record\":[{\"imei\":\"358899123456789\",\"latitude\":30.01,\"longitude\":31.2,\"speed\":55,\"course\":10,\"accstatus\":1,\"battery\":88,\"datastatus\":2,\"mileage\":120000,\"todaymileage\":40000,\"fuel\":\"9.5\",\"gpstime\":1766000000}],\"code\":0}");
        var (fx, db, svc, settings, owner, _c) = await SetupAsync(stub);
        await using var _fx = fx; await using var _db = db;

        await settings.SaveAsync(true, "kodbus", "93988", 5, 10000);
        await settings.SetPasswordAsync("Abc@34590");
        await svc.LinkAsync(owner, "358899123456789", "باص 2729", "2729");

        var r = await svc.SyncAsync();
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(1, r.Value);

        var d = await db.TrackingDevices.AsNoTracking().FirstAsync();
        Assert.Equal(30.01, d.Latitude);
        Assert.Equal(55, d.SpeedKmh);
        Assert.Equal(120.0, d.MileageKm);
        Assert.Equal(88, d.Battery);
        Assert.True(d.IsOnline);
        Assert.Null(d.LastError);

        var cfg = await settings.GetAsync();
        Assert.NotNull(cfg.LastSyncUtc);
    }

    [Fact(DisplayName = "المزامنة تتوقف بخطأ الصلاحية 10007 وتُعلنه")]
    public async Task Sync_Stops_On_Permission_Error()
    {
        var stub = new Stub(_ => "{\"code\":10007,\"message\":\"no permission\"}");
        var (fx, db, svc, settings, owner, _c) = await SetupAsync(stub);
        await using var _fx = fx; await using var _db = db;

        await settings.SaveAsync(true, "kodbus", "93988", 5, 10000);
        await settings.SetPasswordAsync("Abc@34590");
        await svc.LinkAsync(owner, "358899123456789", "باص 2729", "2729");

        var r = await svc.SyncAsync();
        Assert.False(r.Succeeded);
        Assert.Equal("permission", r.Code);
        Assert.Contains("10007", (await settings.GetAsync()).LastError);
    }

    private static string Read(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web");
        foreach (var p in parts) path = Path.Combine(path, p);
        return File.ReadAllText(Path.GetFullPath(path));
    }

    [Fact(DisplayName = "شاشة التتبّع لا تُظهر كلمة المرور ولا تُعيدها في أي حقل")]
    public void View_Never_Prints_The_Password()
    {
        var view = Read("Views", "ETrack", "Index.cshtml");
        var i = view.IndexOf("id=\"password\"", StringComparison.Ordinal);
        Assert.True(i > 0);
        var tag = view[view.LastIndexOf("<input", i, StringComparison.Ordinal)..view.IndexOf('>', i)];
        Assert.DoesNotContain("value=", tag);          // لا قيمة تُطبع في الحقل
        Assert.Contains("type=\"password\"", tag);
        Assert.Contains("محفوظة", view);                // تقول «محفوظة» فقط
    }

    [Fact(DisplayName = "رابط «تتبّع الحافلات» في القائمة للمالك وحده")]
    public void Menu_Link_Is_Owner_Only()
    {
        var layout = Read("Views", "Shared", "_Layout.cshtml");
        var i = layout.IndexOf("تتبّع الحافلات", StringComparison.Ordinal);
        Assert.True(i > 0);
        var before = layout[Math.Max(0, i - 1500)..i];
        Assert.Contains("Role.Owner", before);
    }

    [Fact(DisplayName = "الربط معطّل افتراضيًا، والشاشة تقول صراحةً إنه متوقف حتى تُكتب كلمة المرور")]
    public async Task Disabled_By_Default_And_Screen_Says_So()
    {
        var (fx, db, _svc, settings, _o, _c) = await SetupAsync(new Stub(_ => "{\"code\":0}"));
        await using var _fx = fx; await using var _db = db;
        var cfg = await settings.GetAsync();
        Assert.False(cfg.Enabled);
        Assert.False(cfg.HasPassword);

        var view = Read("Views", "ETrack", "Index.cshtml");
        Assert.Contains("الربط متوقف حتى تكتب كلمة مرور eTrack", view);
    }

    [Fact(DisplayName = "رابط المسار بالصيغة المتحقَّقة من الموقع: customerid + deviceid، وللمالك وحده في الشاشة")]
    public void Route_Links_Use_Verified_Format()
    {
        var view = Read("Views", "ETrack", "Index.cshtml");
        Assert.Contains("https://etrack.vip/V2/index.jsp?customerid=", view);
        Assert.Contains("#/tracking?deviceid=", view);
        Assert.Contains("#/playback?deviceid=", view);
        var ctl = Read("Controllers", "ETrackController.cs");
        Assert.Contains("Role.Owner", ctl);            // الشاشة مغلقة على المالك
        Assert.Contains("Denied", ctl);
    }

    [Fact(DisplayName = "عتبة الزيت: تنبيه فقط بلا تذكرة، ولا يتكرر قبل ١٠٠٠ كم، ومسافة الصيانة تُحسب من العدّاد المسجّل")]
    public async Task Oil_Threshold_Raises_Alert_Only()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        await using var _fx = fx; await using var _db = db;
        var settings = new SettingsService(db); await settings.EnsureTableAsync();
        var es = new ETrackSettingsService(settings, new FakeBox());
        var alerts = new AlertService(db, fx.Clock, settings);
        var oil = new TrackingOilAlertService(db, fx.Clock, settings, alerts, es);

        var office = new Office { Code = "OIL", Name = "مكتب", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var bus = new Bus { Number = "2729", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id };
        db.Buses.Add(bus); await db.SaveChangesAsync();

        // آخر صيانة زيت عند ١٠٠٠٠٠ كم، والجهاز الآن ١٢٠٠٠٠ كم ← ٢٠٠٠٠ كم منذ الصيانة
        db.BusMaintenances.Add(new BusMaintenance { BusId = bus.Id, OfficeId = office.Id, Date = fx.Clock.UtcNow.AddDays(-30), Type = "زيت وفلاتر", Cost = 1000m, OdometerKm = 100000, CreatedAtUtc = fx.Clock.UtcNow });
        db.TrackingDevices.Add(new TrackingDevice { Imei = "358899123456789", Label = "باص 2729", BusNumber = "2729", VehicleId = bus.Id, IsActive = true, LinkedAtUtc = fx.Clock.UtcNow, MileageM = 120000_000 });
        await db.SaveChangesAsync();

        await es.SaveAsync(true, "kodbus", "93988", 5, 10000);
        Assert.Equal(1, await oil.CheckAsync());                     // تنبيه واحد
        var a = Assert.Single(db.OwnerAlerts.ToList());
        Assert.Equal("oil", a.Kind);
        Assert.Contains("GPS", a.Detail);
        Assert.Empty(db.BusMaintenances.Where(m => m.Type == "زيت" && m.Date > fx.Clock.UtcNow.AddDays(-1)));  // لا تذكرة ولا صيانة أُنشئت
        Assert.Equal(0, await oil.CheckAsync());                     // لا تكرار قبل ١٠٠٠ كم

        var dev = db.TrackingDevices.First();
        dev.MileageM = 121500_000;                                   // +١٥٠٠ كم
        await db.SaveChangesAsync();
        Assert.Equal(1, await oil.CheckAsync());
    }

    [Fact(DisplayName = "بعد 10007 يهدأ الربط ٦ ساعات فلا يقرع eTrack كل ٥ دقائق")]
    public async Task Permission_Error_Pauses_Sync()
    {
        var stub = new Stub(_ => "{\"code\":10007,\"message\":\"no permission\"}");
        var (fx, db, svc, settings, owner, _c) = await SetupAsync(stub);
        await using var _fx = fx; await using var _db = db;
        await settings.SaveAsync(true, "kodbus", "93988", 5, 10000);
        await settings.SetPasswordAsync("Abc@34590");
        await svc.LinkAsync(owner, "358899123456789", "باص 2729", "2729");

        Assert.Equal("permission", (await svc.SyncAsync()).Code);
        Assert.True((await settings.GetAsync()).Paused);
        Assert.Equal("paused", (await svc.SyncAsync()).Code);      // لا محاولة ثانية
        Assert.Single(stub.Urls);                                   // اتصل مرة واحدة فقط
    }
}
