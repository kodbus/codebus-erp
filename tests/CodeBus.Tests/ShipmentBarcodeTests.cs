using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// شحن «رقم ٣» (طلب المالك ٢٦ ديسمبر): الباركود على بوليصة الشحن، مسح التحميل بالوقت ومن حمّل والرحلة،
/// مسح التسليم بالوقت واسم/رقم المستلم ومن سلّم، تنبيه الطرود المحمّلة التي انطلقت رحلتها ولم تُسلَّم،
/// ولا حذف: الإلغاء/الرجوع بحالة وسبب.
/// </summary>
public class ShipmentBarcodeTests
{
    private sealed class Fixture : IAsyncDisposable
    {
        public TestDb Fx { get; }
        public CodeBusDbContext Db { get; }
        public ShipmentService Svc { get; }
        public ShipmentTrackingService Track { get; }
        public Actor Owner { get; }
        public Station From { get; }
        public Station To { get; }
        public int OfficeId { get; }

        private Fixture(TestDb fx, CodeBusDbContext db, ShipmentService svc, ShipmentTrackingService track,
            Actor owner, Station from, Station to, int officeId)
        {
            Fx = fx; Db = db; Svc = svc; Track = track; Owner = owner; From = from; To = to; OfficeId = officeId;
        }

        public static async Task<Fixture> CreateAsync(DateTime? now = null)
        {
            var fx = new TestDb(now ?? new DateTime(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc));
            var db = await fx.CreateAsync();
            var office = new Office { Code = "SB", Name = "مكتب الباركود", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
            db.Offices.Add(office);
            await db.SaveChangesAsync();
            var owner = new AppUser
            {
                UserName = "bcOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner,
                IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id
            };
            db.Users.Add(owner);
            var from = new Station { Name = "طهطا", IsActive = true };
            var to = new Station { Name = "رمسيس", IsActive = true };
            db.Stations.AddRange(from, to);
            await db.SaveChangesAsync();
            var actor = new Actor(owner.Id, "bcOwner", Role.Owner, "اختبار", office.Id);
            var audit = new AuditService(db, fx.Clock);
            return new Fixture(fx, db, new ShipmentService(db, fx.Clock, audit),
                new ShipmentTrackingService(db, fx.Clock, audit), actor, from, to, office.Id);
        }

        public async Task<Shipment> NewShipmentAsync(string receiver = "مستلم الشحنة")
        {
            var r = await Svc.AddAsync(Owner, "مرسل الشحنة", "01000000111", receiver, "01000000222",
                2, 150m, false, From.Id, To.Id, null, default);
            Assert.True(r.Succeeded, r.Error);
            return r.Value!;
        }

        public async Task<Trip> NewTripAsync(DateTime departureUtc)
        {
            var trip = new Trip
            {
                Code = "T" + Guid.NewGuid().ToString("N")[..6], LineName = "طهطا - رمسيس",
                OriginCity = "طهطا", DestinationCity = "رمسيس", DepartureAtUtc = departureUtc,
                BusNumber = "ب 1234", Status = TripStatus.Scheduled, OfficeId = OfficeId
            };
            Db.Trips.Add(trip);
            await Db.SaveChangesAsync();
            return trip;
        }

        public ValueTask DisposeAsync() => Fx.DisposeAsync();
    }

    [Fact(DisplayName = "مسح التحميل يسجّل الوقت ومن حمّل ورقم الرحلة في الشحنة وفي سجل التغيير")]
    public async Task Load_scan_records_time_actor_and_trip()
    {
        await using var f = await Fixture.CreateAsync();
        var s = await f.NewShipmentAsync();
        var trip = await f.NewTripAsync(new DateTime(2026, 12, 26, 9, 30, 0, DateTimeKind.Utc));

        var r = await f.Track.LoadByScanAsync(s.Code, "موظف الشحن - سامي", trip.Id);
        Assert.True(r.Ok, r.Message);

        var after = await f.Db.Shipments.AsNoTracking().FirstAsync(x => x.Id == s.Id);
        Assert.Equal("loaded", after.StatusCode);
        Assert.Equal(f.Fx.Clock.UtcNow, after.LoadedAtUtc);
        Assert.Equal("موظف الشحن - سامي", after.LoadedBy);
        Assert.Equal(trip.Id, after.LoadTripId);

        var audit = await f.Db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == "Shipment" && a.EntityId == s.Code && a.Action == "تحميل شحنة")
            .ToListAsync();
        Assert.Single(audit);
        Assert.Contains("سامي", audit[0].Details);
        Assert.Contains(trip.Id.ToString(), audit[0].Details);
    }

    [Fact(DisplayName = "مسح التحميل لا يُنزل حالة مسلَّمة ولا يكرّر تحميل محمّلة")]
    public async Task Load_scan_never_downgrades_status()
    {
        await using var f = await Fixture.CreateAsync();
        var s = await f.NewShipmentAsync();
        Assert.True((await f.Track.LoadByScanAsync(s.Code, "أ")).Ok);

        var again = await f.Track.LoadByScanAsync(s.Code, "ب");
        Assert.False(again.Ok);
        Assert.Contains("محمّلة بالفعل", again.Message);

        Assert.True((await f.Track.DeliverAsync(s.Id, "ج")).Ok);
        var afterDelivered = await f.Track.LoadByScanAsync(s.Code, "د");
        Assert.False(afterDelivered.Ok);
        Assert.Contains("مسلَّمة بالفعل", afterDelivered.Message);

        var after = await f.Db.Shipments.AsNoTracking().FirstAsync(x => x.Id == s.Id);
        Assert.Equal("delivered", after.StatusCode);
        Assert.Equal("أ", after.LoadedBy);
    }

    [Fact(DisplayName = "مسح التسليم يسجّل الوقت ومن سلّم واسم ورقم المستلم")]
    public async Task Deliver_scan_records_receiver_name_and_phone()
    {
        await using var f = await Fixture.CreateAsync();
        var s = await f.NewShipmentAsync();

        var r = await f.Track.DeliverAsync(s.Id, "موظف التوصيل - هاني", "أحمد المستلم", "01098765432");
        Assert.True(r.Ok, r.Message);

        var after = await f.Db.Shipments.AsNoTracking().FirstAsync(x => x.Id == s.Id);
        Assert.Equal("delivered", after.StatusCode);
        Assert.Equal(f.Fx.Clock.UtcNow, after.DeliveredAtUtc);
        Assert.Equal("موظف التوصيل - هاني", after.DeliveredBy);
        Assert.Equal("أحمد المستلم", after.ReceivedByName);
        Assert.Equal("01098765432", after.ReceivedByPhone);

        var audit = await f.Db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == "Shipment" && a.EntityId == s.Code && a.Action == "تسليم شحنة")
            .ToListAsync();
        Assert.Single(audit);
        Assert.Contains("أحمد المستلم", audit[0].Details);
    }

    [Fact(DisplayName = "لا حذف: الرجوع عن التسليم يعيدها «محمّلة» ويحفظ السبب، والرجوع عن التحميل يعيدها «مسجّلة»")]
    public async Task Undo_restores_previous_state_with_reason_and_keeps_record()
    {
        await using var f = await Fixture.CreateAsync();
        var s = await f.NewShipmentAsync();
        var trip = await f.NewTripAsync(new DateTime(2026, 12, 26, 9, 30, 0, DateTimeKind.Utc));
        Assert.True((await f.Track.LoadByScanAsync(s.Code, "أ", trip.Id)).Ok);
        Assert.True((await f.Track.DeliverAsync(s.Id, "ب", "المستلم", "01098765432")).Ok);

        var noReason = await f.Track.UndoAsync(s.Id, "  ", "المالك");
        Assert.False(noReason.Ok);

        var undoDeliver = await f.Track.UndoAsync(s.Id, "المستلم رفض الاستلام", "المالك");
        Assert.True(undoDeliver.Ok, undoDeliver.Message);
        var mid = await f.Db.Shipments.AsNoTracking().FirstAsync(x => x.Id == s.Id);
        Assert.Equal("loaded", mid.StatusCode);
        Assert.Null(mid.DeliveredAtUtc);
        Assert.Equal(trip.Id, mid.LoadTripId);
        Assert.Contains("المستلم رفض الاستلام", mid.StatusUndoneReason);

        var undoLoad = await f.Track.UndoAsync(s.Id, "حُمّلت على الرحلة الخطأ", "المالك");
        Assert.True(undoLoad.Ok, undoLoad.Message);
        var back = await f.Db.Shipments.AsNoTracking().FirstAsync(x => x.Id == s.Id);
        Assert.Equal("registered", back.StatusCode);
        Assert.Null(back.LoadedAtUtc);
        Assert.Null(back.LoadTripId);
        // البوليصة باقية كما هي — لم يُحذف صف
        Assert.Equal(s.Code, back.Code);
        Assert.Equal(1, await f.Db.Shipments.CountAsync());

        var nothingLeft = await f.Track.UndoAsync(s.Id, "محاولة أخرى", "المالك");
        Assert.False(nothingLeft.Ok);
    }

    [Fact(DisplayName = "تنبيه الطرود المحمّلة: يظهر فقط ما انطلقت رحلته ولم يُسلَّم")]
    public async Task Late_loaded_alert_only_after_trip_departure_and_only_when_not_delivered()
    {
        var now = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
        await using var f = await Fixture.CreateAsync(now);

        var departed = await f.NewTripAsync(now.AddMinutes(-30));
        var future = await f.NewTripAsync(now.AddHours(3));

        var late = await f.NewShipmentAsync("متأخر");
        var onTime = await f.NewShipmentAsync("لم تنطلق");
        var delivered = await f.NewShipmentAsync("مسلَّم");
        var noTrip = await f.NewShipmentAsync("بلا رحلة");

        Assert.True((await f.Track.LoadByScanAsync(late.Code, "أ", departed.Id)).Ok);
        Assert.True((await f.Track.LoadByScanAsync(onTime.Code, "أ", future.Id)).Ok);
        Assert.True((await f.Track.LoadByScanAsync(delivered.Code, "أ", departed.Id)).Ok);
        Assert.True((await f.Track.DeliverAsync(delivered.Id, "ب", "المستلم", "01098765432")).Ok);
        Assert.True((await f.Track.LoadByScanAsync(noTrip.Code, "أ")).Ok);

        var alert = await f.Track.LateLoadedAsync();
        Assert.Single(alert);
        Assert.Equal(late.Id, alert[0].Id);
    }
}
