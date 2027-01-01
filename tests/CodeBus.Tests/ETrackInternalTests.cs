using System.Net;
using System.Text;
using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// مزوّد القراءة الثاني (واجهة موقع eTrack الداخلية): توكن عبر LoginService، قراءة GET فقط،
/// وتدهور تلقائي من الـAPI الرسمي إليه عند الرفض — بلا أي طلب كتابة.
/// </summary>
public class ETrackInternalTests
{
    private sealed class FakeBox : ISecretBox
    {
        public string Protect(string plain) => "enc:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));
        public string? Unprotect(string c) => c.StartsWith("enc:") ? Encoding.UTF8.GetString(Convert.FromBase64String(c[4..])) : null;
    }

    private sealed class Stub : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string> _respond;
        public string? SetCookie { get; set; }
        public List<string> Urls { get; } = new();
        public List<HttpRequestMessage> Requests { get; } = new();
        public List<string> Methods { get; } = new();
        public Stub(Func<HttpRequestMessage, string> respond) => _respond = respond;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Urls.Add(req.RequestUri!.ToString());
            Requests.Add(req);
            Methods.Add(req.Method.Method);
            var msg = new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(_respond(req), Encoding.UTF8, "application/json") };
            if (SetCookie is not null && req.RequestUri!.ToString().Contains("LoginService"))
                msg.Headers.TryAddWithoutValidation("Set-Cookie", SetCookie);
            return Task.FromResult(msg);
        }
    }

    // ردود بالشكل الذي سجّله وكيل المتصفح من الموقع نفسه.
    private const string LoginJson = "{\"errorcode\":0,\"token\":\"T" + "0123456789" + "\"}";
    private const string MonitorJson = "{\"records\":[[\"167663\",1766000000000,\"\",\"\",31.2,30.01,55,10,\"1\",\"9.5\",\"\",\"\",1,\"\",\"\",\"\",\"12.1\",\"70%\"]]}";
    private const string RunstatJson = "{\"records\":[{\"device_id\":\"167663\",\"mileage\":412.6}]}";

    private static Stub InternalStub() => new(req =>
    {
        var u = req.RequestUri!.ToString();
        if (u.Contains("LoginService")) return LoginJson;
        if (u.Contains("SystemService")) return "{\"errorcode\":0}";
        if (u.Contains("LocationService")) return MonitorJson;
        if (u.Contains("StatService")) return RunstatJson;
        return "{\"errorcode\":0}";
    });

    [Fact(DisplayName = "الدخول يرسل md5 فقط — لا نصّ صريح — ويعيد التوكن")]
    public async Task Login_Sends_Md5_Only()
    {
        var stub = InternalStub();
        var c = new ETrackInternalClient(new HttpClient(stub), "https://etrack.vip");
        var r = await c.LoginAsync("kodbus", "Abc@34590");
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal("T0123456789", r.Value);
        var login = stub.Urls.First(u => u.Contains("LoginService"));
        Assert.Contains("passwd=" + ETrackInternalClient.Md5Hex("Abc@34590"), login);
        Assert.DoesNotContain("Abc@34590", login);
        Assert.Contains("logintype=webcustomer", login);
    }

    [Fact(DisplayName = "monitor يُقرأ بالمصفوفات المرقّمة: deviceid · الوقت · الموقع · السرعة · البطارية")]
    public async Task Monitor_Parses_Array_Indices()
    {
        var c = new ETrackInternalClient(new HttpClient(InternalStub()), "https://etrack.vip");
        var r = await c.MonitorAsync("TOK", "93988");
        Assert.True(r.Succeeded, r.Error);
        var p = Assert.Single(r.Value!);
        Assert.Equal("167663", p.DeviceId);
        Assert.Equal(30.01, p.Latitude);
        Assert.Equal(31.2, p.Longitude);
        Assert.Equal(55, p.SpeedKmh);
        Assert.Equal("70%", p.BatteryText);
        Assert.NotNull(p.GpsTimeUtc);
    }

    [Fact(DisplayName = "لا طلب كتابة في مزوّد الواجهة الداخلية: كل الطلبات GET وبلا أوامر أجهزة")]
    public async Task Only_Read_Requests()
    {
        var stub = InternalStub();
        var c = new ETrackInternalClient(new HttpClient(stub), "https://etrack.vip");
        await c.LoginAsync("kodbus", "x");
        await c.MonitorAsync("T", "93988");
        await c.CustomerRunstatAsync("T", "93988", DateTime.UtcNow.AddDays(-1), DateTime.UtcNow);
        Assert.DoesNotContain("POST", stub.Methods.Where((m, i) => i > 0));      // بعد الدخول كله GET
        foreach (var u in stub.Urls)
        {
            Assert.DoesNotContain("sendcmd", u, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("geofence", u, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("command", u, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SET_MILEAGE", u, StringComparison.OrdinalIgnoreCase);
        }
        var src = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "src", "CodeBus.Core", "Services", "ETrackInternalClient.cs")));
        Assert.DoesNotContain("CommandService", src);
        Assert.DoesNotContain("method=sendcmd", src, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PostAsync(\"" + "https", src);
    }

    [Fact(DisplayName = "الرسمي مرفوض (10007) ← يُقرأ من الداخلي ويُحدَّث الجهاز، والتوكن يُحفظ مشفّرًا")]
    public async Task Falls_Back_To_Internal_When_Official_Refused()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        await using var _fx = fx; await using var _db = db;
        var settings = new SettingsService(db); await settings.EnsureTableAsync();
        var es = new ETrackSettingsService(settings, new FakeBox());
        await es.SaveAsync(true, "kodbus", "93988", 5, 10000);
        await es.SetPasswordAsync("Abc@34590");

        var official = new ETrackClient(new HttpClient(new Stub(_ => "{\"code\":10007,\"message\":\"no permission\"}")), "https://etrack.vip");
        var internalStub = InternalStub();
        var inner = new ETrackInternalClient(new HttpClient(internalStub), "https://etrack.vip");
        var svc = new ETrackService(db, fx.Clock, es, official, inner);

        var owner = new AppUser { UserName = "ownI", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner); await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownI", Role.Owner, "اختبار");
        await svc.LinkAsync(actor, "869731051235182", "باص 736", "736", "167663");

        var r = await svc.SyncAsync();
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(1, r.Value);

        var d = await db.TrackingDevices.AsNoTracking().FirstAsync();
        Assert.Equal(30.01, d.Latitude);
        Assert.Equal(55, d.SpeedKmh);
        Assert.Equal(70, d.Battery);
        Assert.Equal(412600, d.TodayMileageM);
        Assert.True(internalStub.Urls.Any(u => u.Contains("LocationService")));

        var storedToken = await new SettingsService(db).GetAsync(ETrackSettingsService.KeyInternalToken, "");
        Assert.StartsWith("enc:", storedToken);              // مشفّر
        Assert.DoesNotContain("T0123456789", storedToken);
    }

    [Fact(DisplayName = "فشل الاثنين: تُعرض الحالتان بنصّهما وتُطبَّق التهدئة")]
    public async Task Both_Fail_Reports_Both_And_Pauses()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        await using var _fx = fx; await using var _db = db;
        var settings = new SettingsService(db); await settings.EnsureTableAsync();
        var es = new ETrackSettingsService(settings, new FakeBox());
        await es.SaveAsync(true, "kodbus", "93988", 5, 10000);
        await es.SetPasswordAsync("Abc@34590");

        var official = new ETrackClient(new HttpClient(new Stub(_ => "{\"code\":10007,\"message\":\"no permission\"}")), "https://etrack.vip");
        var inner = new ETrackInternalClient(new HttpClient(new Stub(_ => "{\"errorcode\":5,\"errormsg\":\"bad token\"}")), "https://etrack.vip");
        var svc = new ETrackService(db, fx.Clock, es, official, inner);
        var owner = new AppUser { UserName = "ownF", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner); await db.SaveChangesAsync();
        await svc.LinkAsync(new Actor(owner.Id, "ownF", Role.Owner, "اختبار"), "869731051235182", "باص 736", "736", "167663");

        var r = await svc.SyncAsync();
        Assert.False(r.Succeeded);
        Assert.Equal("both_failed", r.Code);
        Assert.Contains("الرسمي", r.Error);
        Assert.Contains("الداخلي", r.Error);
        Assert.True((await es.GetAsync()).Paused);
    }

    [Fact(DisplayName = "التوكن يُقرأ ولو كان اسم الحقل مختلفًا: مفتاح معروف أو سلسلة ٧٢ حرفًا")]
    public async Task Token_Found_Regardless_Of_Field_Name()
    {
        var t72 = new string('a', 72);
        var stub = new Stub(req => req.RequestUri!.ToString().Contains("LoginService")
            ? "{\"errorcode\":0,\"result\":{\"sess\":\"" + t72 + "\"}}"
            : "{\"errorcode\":0}");
        var c = new ETrackInternalClient(new HttpClient(stub), "https://etrack.vip");
        var r = await c.LoginAsync("kodbus", "x");
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(t72, r.Value);
    }

    [Fact(DisplayName = "التوكن يصل كوكيًا في Set-Cookie اسمه token — لا في جسم الرد")]
    public async Task Token_Comes_From_Cookie()
    {
        var t = new string('b', 72);
        var stub = new Stub(req => req.RequestUri!.ToString().Contains("LoginService")
            ? "{\"errorcode\":0,\"customerid\":\"93988\",\"name\":\"kodbus\"}"   // بلا أي حقل توكن
            : "{\"errorcode\":0}") { SetCookie = $"token={t}; Path=/; Expires=Wed, 01 Jan 2031 00:00:00 GMT" };
        var c = new ETrackInternalClient(new HttpClient(stub), "https://etrack.vip");
        var r = await c.LoginAsync("kodbus", "x");
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(t, r.Value);
    }

    [Fact(DisplayName = "الدخول POST بجسم فارغ وترويسات AJAX — وهي التي تجعل الردّ يضبط كوكي token")]
    public async Task Login_Uses_Post_And_Ajax_Headers()
    {
        var t = new string('C', 60);
        var stub = new Stub(req => req.RequestUri!.ToString().Contains("LoginService")
            ? "{\"errorcode\":0,\"customerid\":\"93988\"}" : "{\"errorcode\":0}")
        { SetCookie = $"token={t}; Path=/; Domain=etrack.vip" };
        var c = new ETrackInternalClient(new HttpClient(stub), "https://etrack.vip");
        var r = await c.LoginAsync("kodbus", "x");
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(t, r.Value);

        var login = stub.Requests.First(q => q.RequestUri!.ToString().Contains("LoginService"));
        Assert.Equal(HttpMethod.Post, login.Method);
        Assert.NotNull(login.Content);
        Assert.Equal("application/json", login.Content!.Headers.ContentType!.MediaType);
        Assert.Contains("XMLHttpRequest", login.Headers.GetValues("X-Requested-With"));
        Assert.Contains("text/javascript", string.Join(",", login.Headers.GetValues("Accept")));
        Assert.Contains("tzOffset=7200", login.RequestUri!.ToString());
        Assert.Contains("logintype=webcustomer", login.RequestUri!.ToString());
    }

    [Fact(DisplayName = "التوكن الجاهز يُستخدم بدل الدخول كله، ويُخزَّن مشفّرًا")]
    public async Task Manual_Token_Skips_Login()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        await using var _fx = fx; await using var _db = db;
        var settings = new SettingsService(db); await settings.EnsureTableAsync();
        var es = new ETrackSettingsService(settings, new FakeBox());
        await es.SaveAsync(true, "kodbus", "93988", 5, 10000);
        await es.SetManualTokenAsync("C011manualTOKENvalue");

        var stub = InternalStub();
        var inner = new ETrackInternalClient(new HttpClient(stub), "https://etrack.vip");
        var official = new ETrackClient(new HttpClient(new Stub(_ => "{\"code\":10007,\"message\":\"no permission\"}")), "https://etrack.vip");
        var svc = new ETrackService(db, fx.Clock, es, official, inner);

        var owner = new AppUser { UserName = "ownM", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner); await db.SaveChangesAsync();
        await svc.LinkAsync(new Actor(owner.Id, "ownM", Role.Owner, "اختبار"), "869731051235182", "باص 736", "736", "167663");

        var r = await svc.SyncAsync();
        Assert.True(r.Succeeded, r.Error);
        Assert.DoesNotContain(stub.Urls, u => u.Contains("LoginService"));      // لا دخول إطلاقًا

        var stored = await settings.GetAsync(ETrackSettingsService.KeyManualToken, "");
        Assert.StartsWith("enc:", stored);
        Assert.DoesNotContain("C011manualTOKENvalue", stored);
        Assert.True((await es.GetAsync()).HasManualToken);
    }

    [Fact(DisplayName = "monitor بالمفاتيح الرقمية وخريطة key (لا بأسماء حقول) — كما يعيد المزوّد فعلًا")]
    public async Task Monitor_Parses_Numeric_Keys_With_Key_Map()
    {
        var json = "{\"records\":[{\"0\":167663,\"1\":1766000000000,\"4\":31.278169,\"5\":30.115612,\"6\":47,\"7\":84,\"11\":1,\"17\":\"70%\",\"key\":{\"deviceid\":0,\"gpstime\":1,\"lng\":4,\"lat\":5,\"speed\":6,\"course\":7,\"accstatus\":11,\"battery\":17}}]}";
        var stub = new Stub(req => req.RequestUri!.ToString().Contains("LocationService") ? json : "{\"errorcode\":0}");
        var c = new ETrackInternalClient(new HttpClient(stub), "https://etrack.vip");
        var r = await c.MonitorAsync("T", "93988");
        Assert.True(r.Succeeded, r.Error);
        var p = Assert.Single(r.Value!);
        Assert.Equal("167663", p.DeviceId);
        Assert.Equal(30.115612, p.Latitude);
        Assert.Equal(31.278169, p.Longitude);
        Assert.Equal(47, p.SpeedKmh);
        Assert.Equal("70%", p.BatteryText);
        Assert.NotNull(p.GpsTimeUtc);
    }

    [Fact(DisplayName = "customerRunstat يعيد مسافة اليوم لكل جهاز، والحالة تُشتق من السرعة والمحرك وحداثة الإشارة")]
    public async Task Runstat_And_Derived_Status()
    {
        var stub = new Stub(req => req.RequestUri!.ToString().Contains("StatService")
            ? "{\"records\":[{\"device_id\":167663,\"mileage\":412.6,\"stay\":0,\"overspeed\":0}]}"
            : "{\"errorcode\":0}");
        var c = new ETrackInternalClient(new HttpClient(stub), "https://etrack.vip");
        var r = await c.CustomerRunstatAsync("T", "93988", DateTime.UtcNow.AddDays(-1), DateTime.UtcNow);
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(412.6, r.Value!["167663"], 3);

        var now = new DateTime(2026, 12, 27, 18, 0, 0, DateTimeKind.Utc);
        Assert.Equal("متحرك", ETrackService.DeriveStatus(47, 1, now.AddMinutes(-1), now));
        Assert.Equal("واقف والمحرك شغّال", ETrackService.DeriveStatus(0, 1, now.AddMinutes(-1), now));
        Assert.Equal("واقف", ETrackService.DeriveStatus(0, 0, now.AddMinutes(-1), now));
        Assert.Equal("منقطع", ETrackService.DeriveStatus(0, 1, now.AddMinutes(-45), now));
        Assert.Equal("منقطع", ETrackService.DeriveStatus(60, 1, null, now));
    }

    [Fact(DisplayName = "«المسافة منذ بدء التتبع» = ما عدّه المزوّد + عدّاد البداية الذي يكتبه المالك، والفارغ لا يُحسب")]
    public async Task Since_Tracking_Distance_Adds_Start_Odometer()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        await using var _fx = fx; await using var _db = db;
        var settings = new SettingsService(db); await settings.EnsureTableAsync();
        var es = new ETrackSettingsService(settings, new FakeBox());
        await es.SaveAsync(true, "kodbus", "93988", 5, 10000);
        await es.SetManualTokenAsync("C011token");

        var stub = new Stub(req =>
        {
            var u = req.RequestUri!.ToString();
            if (u.Contains("LocationService"))
                return "{\"records\":[{\"0\":167663,\"1\":" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + ",\"4\":31.2,\"5\":30.1,\"6\":0,\"11\":1,\"17\":\"70%\",\"key\":{\"deviceid\":0,\"gpstime\":1,\"lng\":4,\"lat\":5,\"speed\":6,\"accstatus\":11,\"battery\":17}}]}";
            if (u.Contains("StatService")) return "{\"records\":[{\"device_id\":167663,\"mileage\":120.5}]}";
            return "{\"errorcode\":0}";
        });
        var inner = new ETrackInternalClient(new HttpClient(stub), "https://etrack.vip");
        var official = new ETrackClient(new HttpClient(new Stub(_ => "{\"code\":10007}")), "https://etrack.vip");
        var svc = new ETrackService(db, fx.Clock, es, official, inner);
        var owner = new AppUser { UserName = "ownS", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner); await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownS", Role.Owner, "اختبار");

        await svc.LinkAsync(actor, "869731051235182", "باص 736", "736", "167663", 154200);
        Assert.True((await svc.SyncAsync()).Succeeded);

        var d = await db.TrackingDevices.AsNoTracking().FirstAsync();
        Assert.Equal(154200, d.StartOdometerKm);
        Assert.Equal((long)Math.Round((120.5 + 154200) * 1000), d.MileageM);   // المجموع لا التقدير
    }
}
