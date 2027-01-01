using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// قطع الغيار: مخزن بكميات، وحركات إدخال/إخراج تُحدّث الكمية في نفس اللحظة.
/// لا إخراج أكبر من المتاح، ولا كمية صفر أو سالبة.
/// </summary>
public sealed class PartService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public PartService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS Parts (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, ExternalId TEXT NULL, Name TEXT NOT NULL, Code TEXT NULL,
  Quantity INTEGER NOT NULL DEFAULT 0, MinQuantity INTEGER NOT NULL DEFAULT 0, UnitPrice TEXT NOT NULL DEFAULT '0',
  OfficeId INTEGER NULL, IsActive INTEGER NOT NULL DEFAULT 1);", ct);
        // أمر المالك ٢٥ ديسمبر: مدة ضمان القطعة بالأشهر — تُضاف لقاعدة قائمة بلا فقدان بيانات.
        try { await _db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Parts\" ADD COLUMN \"WarrantyMonths\" INTEGER NOT NULL DEFAULT 0;", ct); } catch { }
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS PartMoves (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, PartId INTEGER NOT NULL, Quantity INTEGER NOT NULL,
  Type TEXT NOT NULL DEFAULT 'in', Note TEXT NULL, AtUtc TEXT NOT NULL, UserId INTEGER NOT NULL DEFAULT 0);", ct);
    }

    public async Task<IReadOnlyList<Part>> ListAsync(int? officeId = null, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var q = _db.Parts.AsNoTracking().AsQueryable();
        if (officeId is not null) q = q.Where(p => p.OfficeId == officeId);
        return await q.OrderBy(p => p.Name).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<PartMove>> MovesAsync(int take = 100, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        return await _db.PartMoves.AsNoTracking().OrderByDescending(m => m.Id).Take(take).ToListAsync(ct);
    }

    public async Task<OperationResult<Part>> AddAsync(
        Actor actor, string name, string? code, int quantity, decimal unitPrice, int minQuantity = 0,
        int? officeId = null, string? trackingType = null, string? expiryDate = null, string? batchNumber = null,
        string? barcode = null, CancellationToken ct = default,
        string? unit = null, string? category = null, string? brand = null, int warrantyMonths = 0)
    {
        await EnsureTablesAsync(ct);
        if (warrantyMonths < 0) warrantyMonths = 0;
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<Part>.Fail("إدارة قطع الغيار من صلاحية المالك أو المدير.", "forbidden");
        var n = (name ?? string.Empty).Trim();
        if (n.Length < 2) return OperationResult<Part>.Fail("اسم القطعة مطلوب.", "invalid_name");
        if (quantity < 0) return OperationResult<Part>.Fail("الكمية لا تكون سالبة.", "invalid_quantity");
        if (unitPrice < 0) return OperationResult<Part>.Fail("السعر لا يكون سالبًا.", "invalid_price");
        if (await _db.Parts.AnyAsync(p => p.Name == n && p.OfficeId == officeId, ct))
            return OperationResult<Part>.Fail("القطعة مسجَّلة بالفعل.", "duplicate");

        // البند ٤٥: تتبع الصنف — الصلاحية تلزمها تاريخ، والدفعة يلزمها رقم.
        var track = new[] { "serial", "expiry", "batch" }.Contains(trackingType) ? trackingType! : "none";
        var exp = (expiryDate ?? string.Empty).Trim();
        if (exp.Length > 0 && !DateTime.TryParseExact(exp, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _))
            return OperationResult<Part>.Fail("تاريخ الصلاحية يجب أن يكون بصيغة yyyy-MM-dd.", "invalid_expiry");
        if ((track == "expiry" || track == "batch") && exp.Length == 0)
            return OperationResult<Part>.Fail("اخترت تتبعًا بالصلاحية، فتاريخ الانتهاء مطلوب.", "expiry_required");
        var batch = (batchNumber ?? string.Empty).Trim();
        if (track == "batch" && batch.Length == 0)
            return OperationResult<Part>.Fail("اخترت تتبعًا بالدفعة، فرقم الدفعة مطلوب.", "batch_required");

        var part = new Part
        {
            Name = n, Code = string.IsNullOrWhiteSpace(code) ? null : code!.Trim(),
            Quantity = quantity, MinQuantity = minQuantity,
            UnitPrice = decimal.Round(unitPrice, 2), OfficeId = officeId ?? actor.OfficeId, IsActive = true,
            TrackingType = track,
            ExpiryDate = exp.Length > 0 ? exp : null,
            BatchNumber = batch.Length > 0 ? batch : null,
            Barcode = string.IsNullOrWhiteSpace(barcode) ? null : barcode!.Trim(),
            Unit = string.IsNullOrWhiteSpace(unit) ? null : unit!.Trim(),
            Category = string.IsNullOrWhiteSpace(category) ? null : category!.Trim(),
            Brand = string.IsNullOrWhiteSpace(brand) ? null : brand!.Trim(),
            WarrantyMonths = warrantyMonths
        };
        _db.Parts.Add(part);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إضافة قطعة", "Part", part.Id.ToString(), $"{n} — كمية {quantity}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Part>.Ok(part);
    }

    /// <summary>ضبط مدة ضمان القطعة بالأشهر (أمر المالك ٢٥ ديسمبر) — لا يمسّ الكمية ولا السعر.</summary>
    public async Task<OperationResult<Part>> SetWarrantyAsync(Actor actor, int partId, int months, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<Part>.Fail("إدارة قطع الغيار من صلاحية المالك أو المدير.", "forbidden");
        if (months < 0 || months > 120)
            return OperationResult<Part>.Fail("مدة الضمان بالأشهر بين صفر و١٢٠.", "invalid_months");
        var part = await _db.Parts.FirstOrDefaultAsync(p => p.Id == partId, ct);
        if (part is null) return OperationResult<Part>.Fail("القطعة غير موجودة.", "not_found");
        var before = part.WarrantyMonths;
        part.WarrantyMonths = months;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تعديل ضمان قطعة", "Part", part.Id.ToString(),
            $"{part.Name} — الضمان {before} شهرًا ⇒ {months} شهرًا");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Part>.Ok(part);
    }

    /// <summary>حركة مخزن: إدخال يزيد، إخراج ينقص، ولا إخراج أكبر من المتاح.</summary>
    /// <summary>
    /// تحويل بين المخازن (البند ٤٣): حركة جديدة بين مخزن مكتب وآخر — خروج من الأول ودخول للثاني.
    /// لا يُرحَّل أي رصيد قائم ولا تُعاد توزيع أي كمية: الإجمالي قبل التحويل = الإجمالي بعده.
    /// </summary>
    public async Task<OperationResult<string>> TransferAsync(
        Actor actor, int partId, int toOfficeId, int quantity, string? note, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<string>.Fail("تحويل المخزون من صلاحية المالك أو المدير.", "forbidden");
        if (quantity <= 0) return OperationResult<string>.Fail("الكمية يجب أن تكون أكبر من صفر.", "invalid_quantity");

        var part = await _db.Parts.FirstOrDefaultAsync(p => p.Id == partId, ct);
        if (part is null) return OperationResult<string>.Fail("الصنف غير موجود.", "not_found");
        if (part.OfficeId == toOfficeId) return OperationResult<string>.Fail("المخزن المصدر والمخزن الهدف واحد.", "same_office");
        if (part.Quantity < quantity)
            return OperationResult<string>.Fail($"المتاح {part.Quantity} فقط، لا يمكن تحويل {quantity}.", "insufficient");

        var target = await _db.Parts.FirstOrDefaultAsync(p => p.Name == part.Name && p.OfficeId == toOfficeId, ct);
        if (target is null)
        {
            target = new Part
            {
                Name = part.Name, Code = part.Code, Quantity = 0, MinQuantity = part.MinQuantity,
                UnitPrice = part.UnitPrice, OfficeId = toOfficeId, IsActive = true,
                TrackingType = part.TrackingType, Unit = part.Unit, Category = part.Category, Brand = part.Brand
            };
            _db.Parts.Add(target);
            await _db.SaveChangesAsync(ct);
        }

        part.Quantity -= quantity;
        target.Quantity += quantity;
        _db.PartMoves.Add(new PartMove { PartId = part.Id, Quantity = quantity, Type = "out", Note = "تحويل إلى مخزن مكتب " + toOfficeId + (string.IsNullOrWhiteSpace(note) ? "" : " — " + note), UserId = actor.UserId, AtUtc = _clock.UtcNow });
        _db.PartMoves.Add(new PartMove { PartId = target.Id, Quantity = quantity, Type = "in", Note = "تحويل من مخزن مكتب " + (part.OfficeId ?? 0) + (string.IsNullOrWhiteSpace(note) ? "" : " — " + note), UserId = actor.UserId, AtUtc = _clock.UtcNow });
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تحويل مخزون", "Part", part.Id.ToString(), $"نقل {quantity} من «{part.Name}» إلى مخزن مكتب {toOfficeId}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<string>.Ok($"نُقل {quantity} من «{part.Name}» إلى المخزن الهدف. المتاح في المصدر {part.Quantity}، وفي الهدف {target.Quantity}.");
    }

    public async Task<OperationResult<Part>> MoveAsync(
        Actor actor, int partId, int quantity, string? type, string? note, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<Part>.Fail("حركة المخزن من صلاحية المالك أو المدير.", "forbidden");
        if (quantity <= 0) return OperationResult<Part>.Fail("الكمية يجب أن تكون أكبر من صفر.", "invalid_quantity");

        var part = await _db.Parts.FirstOrDefaultAsync(p => p.Id == partId, ct);
        if (part is null) return OperationResult<Part>.Fail("القطعة غير موجودة.", "not_found");

        var t = (type ?? "in").Trim() == "out" ? "out" : "in";
        if (t == "out" && part.Quantity < quantity)
            return OperationResult<Part>.Fail($"المتاح {part.Quantity} فقط، لا يمكن إخراج {quantity}.", "insufficient");

        part.Quantity += t == "in" ? quantity : -quantity;
        _db.PartMoves.Add(new PartMove
        {
            PartId = part.Id, Quantity = quantity, Type = t,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            AtUtc = _clock.UtcNow, UserId = actor.UserId
        });
        await _db.SaveChangesAsync(ct);

        _audit.Log(actor, t == "in" ? "إدخال قطعة" : "إخراج قطعة", "Part", part.Id.ToString(),
            $"{part.Name} — {quantity} — المتاح {part.Quantity}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Part>.Ok(part);
    }

    /// <summary>البند ٤٦: البحث عن صنف بباركوده أو بكوده — يربط ملصق الميزان بصنف حقيقي في المخزن.</summary>
    public async Task<Part?> FindByBarcodeAsync(string? code, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var c = (code ?? string.Empty).Trim();
        if (c.Length < 2) return null;
        return await _db.Parts.AsNoTracking().FirstOrDefaultAsync(p => p.Barcode == c || p.Code == c, ct);
    }

    /// <summary>
    /// جرد وتسوية (البند ٤٣): يُسجَّل الجرد الفعلي، والفرق عن الدفتري يُقيَّد حركة «تسوية» بسببها.
    /// لا حذف ولا تصفير صامت: كل فرق يبقى له سطر حركة وسبب.
    /// </summary>
    public async Task<OperationResult<Part>> AdjustAsync(
        Actor actor, int partId, int countedQuantity, string? reason, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageFleet))
            return OperationResult<Part>.Fail("الجرد والتسويات من صلاحية المالك أو المدير.", "forbidden");
        if (countedQuantity < 0) return OperationResult<Part>.Fail("الكمية المجرودة لا تكون سالبة.", "invalid_quantity");
        var why = (reason ?? string.Empty).Trim();
        if (why.Length < 2) return OperationResult<Part>.Fail("سبب التسوية مطلوب.", "reason_required");

        var part = await _db.Parts.FirstOrDefaultAsync(p => p.Id == partId, ct);
        if (part is null) return OperationResult<Part>.Fail("القطعة غير موجودة.", "not_found");

        var diff = countedQuantity - part.Quantity;
        if (diff == 0) return OperationResult<Part>.Fail("الكمية مطابقة للدفتر، لا تسوية.", "no_difference");

        part.Quantity = countedQuantity;
        _db.PartMoves.Add(new PartMove
        {
            PartId = part.Id,
            Quantity = Math.Abs(diff),
            Type = "adjust",
            Note = $"تسوية جرد ({(diff > 0 ? "+" : "−")}{Math.Abs(diff)}) — {why}",
            AtUtc = _clock.UtcNow,
            UserId = actor.UserId
        });
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تسوية جرد", "Part", part.Id.ToString(),
            $"{part.Name} — فرق {(diff > 0 ? "+" : "−")}{Math.Abs(diff)} — المتاح {part.Quantity} — {why}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Part>.Ok(part);
    }
}
