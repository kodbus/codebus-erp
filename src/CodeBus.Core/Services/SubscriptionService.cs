using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الاشتراكات: باقات بمدة ورصيد رحلات. البيع يُقيّد مبلغًا واحدًا في الخزينة،
/// والإلغاء يردّ قيمة الرحلات المتبقية بحركة «خارج» بوسم «استرداد اشتراك»، بلا حذف أي سجل.
/// </summary>
public class SubscriptionService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public SubscriptionService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db;
        _clock = clock;
        _audit = audit;
    }

    public async Task<IReadOnlyList<SubscriptionPackage>> ListPackagesAsync(Actor actor, CancellationToken ct = default)
    {
        var q = _db.SubscriptionPackages.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices) q = q.Where(p => p.OfficeId == actor.OfficeId);
        // SQLite لا يدعم الترتيب على decimal، فيُرتَّب بالمدة ثم الاسم.
        return await q.OrderBy(p => p.Months).ThenBy(p => p.Name).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Subscription>> ListAsync(Actor actor, CancellationToken ct = default)
    {
        var q = _db.Subscriptions.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices) q = q.Where(s => s.OfficeId == actor.OfficeId);
        // موظف الحجز يرى اشتراكاته هو فقط؛ المالك والمدير والمحاسب يرون الكل.
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Accountant)) q = q.Where(s => s.UserId == actor.UserId);
        return await q.OrderByDescending(s => s.StartDate).ThenByDescending(s => s.Id).ToListAsync(ct);
    }

    /// <summary>الحالة المحسوبة كما في النسخة القديمة: ساري / ينتهي قريبًا / منتهٍ / مستنفد / ملغى / ملغى ومسترد.</summary>
    public string StatusOf(Subscription s)
    {
        if (s.Status == "refunded") return "refunded";
        if (s.Status == "cancelled") return "cancelled";
        var today = Fmt.ToCairo(_clock.UtcNow).Date;
        var end = s.EndDate.Date;
        if (end < today) return "expired";
        if (s.TripsLeft <= 0) return "used";
        if ((end - today).Days <= 7) return "soon";
        return "active";
    }

    public static string StatusLabel(string status) => status switch
    {
        "active" => "ساري",
        "soon" => "ينتهي قريبًا",
        "expired" => "منتهٍ",
        "used" => "مستنفد",
        "cancelled" => "ملغى",
        "refunded" => "ملغى ومسترد",
        _ => "—"
    };

    public static string StatusClass(string status) => status switch
    {
        "active" => "ok",
        "soon" => "wr",
        _ => "bad"
    };

    /// <summary>المبلغ المردود: سعر الاشتراك ÷ عدد الرحلات × الرحلات المتبقية، ولا يُردّ لاشتراك منتهٍ.</summary>
    public (int Left, decimal Amount, bool Expired) RefundPreview(Subscription s)
    {
        var expired = s.EndDate.Date < Fmt.ToCairo(_clock.UtcNow).Date;
        var left = s.TripsLeft;
        if (expired || left <= 0 || s.Trips <= 0 || s.Price <= 0) return (left, 0m, expired);
        var amount = decimal.Round(s.Price / s.Trips * left, 0, MidpointRounding.AwayFromZero);
        return (left, amount, false);
    }

    public async Task<OperationResult<SubscriptionPackage>> SavePackageAsync(Actor actor, int id, PackageRequest request, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<SubscriptionPackage>.Fail("الباقات للمدير والمحاسب فقط.", "forbidden");

        var name = (request.Name ?? string.Empty).Trim();
        if (name.Length < 2) return OperationResult<SubscriptionPackage>.Fail("اسم الباقة مطلوب.", "invalid_name");
        if (request.Months is < 1 or > 24) return OperationResult<SubscriptionPackage>.Fail("المدة بالأشهر بين ١ و ٢٤.", "invalid_months");
        if (request.Price <= 0) return OperationResult<SubscriptionPackage>.Fail("سعر الباقة مطلوب.", "invalid_price");
        if (request.Trips <= 0) return OperationResult<SubscriptionPackage>.Fail("عدد الرحلات مطلوب.", "invalid_trips");

        var officeId = actor.SeesAllOffices ? (await _db.Offices.OrderBy(o => o.Id).Select(o => o.Id).FirstAsync(ct)) : actor.OfficeId ?? 0;
        if (officeId == 0) return OperationResult<SubscriptionPackage>.Fail("حسابك غير مرتبط بمكتب. راجع المالك.", "no_office");

        SubscriptionPackage row;
        if (id > 0)
        {
            var found = await _db.SubscriptionPackages.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (found is null) return OperationResult<SubscriptionPackage>.Fail("الباقة غير موجودة.", "not_found");
            if (!actor.CanAccessOffice(found.OfficeId)) return OperationResult<SubscriptionPackage>.Fail("هذه الباقة تتبع مكتبًا آخر.", "forbidden");
            row = found;
        }
        else
        {
            row = new SubscriptionPackage { OfficeId = officeId, CreatedAtUtc = _clock.UtcNow, UserId = actor.UserId };
            _db.SubscriptionPackages.Add(row);
        }

        row.Name = name;
        row.Months = request.Months;
        row.Price = decimal.Round(request.Price, 2);
        row.Trips = request.Trips;
        row.IsActive = request.Active;

        _audit.Log(actor, id > 0 ? "تعديل باقة" : "إضافة باقة", "SubscriptionPackage", row.Id.ToString(), name);
        await _db.SaveChangesAsync(ct);
        return OperationResult<SubscriptionPackage>.Ok(row);
    }

    public async Task<OperationResult<Subscription>> SellAsync(Actor actor, SellSubscriptionRequest request, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.BookTicket))
            return OperationResult<Subscription>.Fail("بيع الاشتراك من صلاحية الحجز أو أعلى.", "forbidden");

        var name = (request.CustomerName ?? string.Empty).Trim();
        var phone = (request.Phone ?? string.Empty).Trim();
        if (name.Length < 2) return OperationResult<Subscription>.Fail("اكتب اسم العميل.", "invalid_name");
        if (new string(phone.Where(char.IsDigit).ToArray()).Length < 8) return OperationResult<Subscription>.Fail("رقم الهاتف غير صحيح.", "invalid_phone");
        if (request.Trips <= 0) return OperationResult<Subscription>.Fail("أدخل عدد الرحلات.", "invalid_trips");
        if (request.Price <= 0) return OperationResult<Subscription>.Fail("أدخل سعر الاشتراك.", "invalid_price");

        var package = await _db.SubscriptionPackages.FirstOrDefaultAsync(p => p.Id == request.PackageId, ct);
        if (package is null) return OperationResult<Subscription>.Fail("اختر باقة أولًا.", "package_required");
        if (!package.IsActive) return OperationResult<Subscription>.Fail("هذه الباقة موقوفة.", "package_inactive");

        var officeId = actor.SeesAllOffices ? package.OfficeId : actor.OfficeId ?? 0;
        if (officeId == 0) return OperationResult<Subscription>.Fail("حسابك غير مرتبط بمكتب. راجع المالك.", "no_office");

        var startText = (request.StartDate ?? string.Empty).Trim();
        DateTime start;
        if (startText.Length == 0) start = Fmt.ToCairo(_clock.UtcNow).Date;
        else if (!DateTime.TryParseExact(startText, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                     System.Globalization.DateTimeStyles.None, out start))
            return OperationResult<Subscription>.Fail("تاريخ البداية غير صحيح.", "invalid_date");

        var price = decimal.Round(request.Price, 2);
        var now = _clock.UtcNow;

        var sub = new Subscription
        {
            OfficeId = officeId,
            CustomerName = name,
            Phone = phone,
            PackageId = package.Id,
            PackageName = package.Name,
            Months = package.Months,
            Price = price,
            Trips = request.Trips,
            Used = 0,
            StartDate = DateTime.SpecifyKind(start, DateTimeKind.Utc),
            EndDate = DateTime.SpecifyKind(start.AddMonths(package.Months), DateTimeKind.Utc),
            Status = "active",
            Terms = string.IsNullOrWhiteSpace(request.Terms) ? null : request.Terms!.Trim(),
            PaymentMethod = string.IsNullOrWhiteSpace(request.PaymentMethod) ? "نقدي" : request.PaymentMethod!.Trim(),
            CreatedAtUtc = now,
            UserId = actor.UserId
        };
        _db.Subscriptions.Add(sub);
        await _db.SaveChangesAsync(ct);

        var movement = new TreasuryTransaction
        {
            OccurredAtUtc = now,
            Direction = LedgerDirection.In,
            Amount = price,
            Category = "اشتراك",
            Description = $"{name} · {package.Name} · من {Fmt.Date(sub.StartDate)} إلى {Fmt.Date(sub.EndDate)}",
            UserId = actor.UserId,
            ReferenceNumber = $"S-{sub.Id}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
            OfficeId = officeId
        };
        _db.TreasuryTransactions.Add(movement);
        await _db.SaveChangesAsync(ct);

        sub.TreasuryTransactionId = movement.Id;
        _audit.Log(actor, "بيع اشتراك", "Subscription", sub.Id.ToString(),
            $"{name} · {package.Name} · {Fmt.Money(price)} · {request.Trips} رحلة · من {Fmt.Date(sub.StartDate)} إلى {Fmt.Date(sub.EndDate)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Subscription>.Ok(sub);
    }

    /// <summary>إلغاء اشتراك: مع ردّ الباقي (حركة خزينة خارج) أو بلا ردّ. لا حذف ولا تكرار.</summary>
    public async Task<OperationResult<Subscription>> CancelAsync(Actor actor, int id, bool refund, string? reason, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<Subscription>.Fail("الإلغاء والردّ للمدير والمحاسب.", "forbidden");

        var sub = await _db.Subscriptions.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (sub is null) return OperationResult<Subscription>.Fail("الاشتراك غير موجود.", "not_found");
        if (!actor.CanAccessOffice(sub.OfficeId)) return OperationResult<Subscription>.Fail("هذا الاشتراك يتبع مكتبًا آخر.", "forbidden");
        if (sub.Status is "cancelled" or "refunded") return OperationResult<Subscription>.Fail("الاشتراك ملغى بالفعل.", "already_cancelled");

        var preview = RefundPreview(sub);
        var amount = refund ? preview.Amount : 0m;
        var now = _clock.UtcNow;

        if (amount > 0)
        {
            var outMove = new TreasuryTransaction
            {
                OccurredAtUtc = now,
                Direction = LedgerDirection.Out,
                Amount = amount,
                Category = "استرداد اشتراك",
                Description = $"{sub.CustomerName} · {sub.PackageName} · {preview.Left} رحلة متبقية",
                UserId = actor.UserId,
                ReferenceNumber = $"R-{sub.Id}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
                OfficeId = sub.OfficeId
            };
            _db.TreasuryTransactions.Add(outMove);
        }

        sub.Status = refund && amount > 0 ? "refunded" : "cancelled";
        sub.CancelledAtUtc = now;
        sub.RefundAmount = amount;

        _audit.Log(actor, sub.Status == "refunded" ? "إلغاء اشتراك وردّ" : "إلغاء اشتراك بلا ردّ", "Subscription", sub.Id.ToString(),
            $"{sub.CustomerName} · {Fmt.Money(sub.Price)} · مستخدم {sub.Used} · متبقٍ {preview.Left} · مردود {Fmt.Money(amount)}"
            + (string.IsNullOrWhiteSpace(reason) ? "" : " · السبب: " + reason!.Trim()));
        await _db.SaveChangesAsync(ct);
        return OperationResult<Subscription>.Ok(sub);
    }
}
