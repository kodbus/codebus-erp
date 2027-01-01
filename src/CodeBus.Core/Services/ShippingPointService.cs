using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// البند ٧٩ — نقاط استلام وتسليم الشحن في المدن (مش المكتب بس).
/// كل نقطة: اسم، مدينة/محطة، عنوان، تليفون، مواعيد عمل، مسؤول، ومكتب تتبعه.
/// النقطة المعطَّلة تبقى في السجل ولا تظهر في قوائم الاختيار.
/// </summary>
public sealed class ShippingPointService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public ShippingPointService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    /// <summary>إنشاء الجدول إن لم يكن موجودًا (سكول سيرفر وسكوليت معًا) — بلا لمس أي جدول قائم.</summary>
    public async Task EnsureTableAsync(CancellationToken ct = default)
    {
        if (_db.Database.IsSqlServer())
        {
            await _db.Database.ExecuteSqlRawAsync(
                "IF OBJECT_ID(N'[dbo].[ShippingPoints]', N'U') IS NULL CREATE TABLE [dbo].[ShippingPoints] (" +
                "[Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_ShippingPoints] PRIMARY KEY, " +
                "[Name] NVARCHAR(200) NOT NULL DEFAULT N'', [StationId] INT NULL, [Address] NVARCHAR(300) NULL, " +
                "[Phone] NVARCHAR(40) NULL, [Hours] NVARCHAR(120) NULL, [ContactName] NVARCHAR(120) NULL, " +
                "[OfficeId] INT NULL, [IsActive] BIT NOT NULL DEFAULT 1, [CreatedAtUtc] DATETIME2 NOT NULL);", ct);
            return;
        }
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ShippingPoints (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL DEFAULT '',
  StationId INTEGER NULL, Address TEXT NULL, Phone TEXT NULL, Hours TEXT NULL,
  ContactName TEXT NULL, OfficeId INTEGER NULL, IsActive INTEGER NOT NULL DEFAULT 1,
  CreatedAtUtc TEXT NOT NULL);", ct);
    }

    public async Task<IReadOnlyList<ShippingPoint>> ListAsync(Actor actor, int? stationId = null,
        bool includeInactive = false, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var q = _db.ShippingPoints.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices && actor.OfficeId is int oid)
            q = q.Where(p => p.OfficeId == null || p.OfficeId == oid);
        if (stationId is int st) q = q.Where(p => p.StationId == st);
        if (!includeInactive) q = q.Where(p => p.IsActive);
        return await q.OrderBy(p => p.Name).ToListAsync(ct);
    }

    public async Task<OperationResult<ShippingPoint>> SaveAsync(Actor actor, int? id, string? name,
        int? stationId, string? address, string? phone, string? hours, string? contactName,
        CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageOffices))
            return OperationResult<ShippingPoint>.Fail("إدارة نقاط الشحن من صلاحية المالك أو المدير.", "forbidden");
        var n = (name ?? string.Empty).Trim();
        if (n.Length < 3) return OperationResult<ShippingPoint>.Fail("اسم النقطة مطلوب (٣ أحرف على الأقل).", "invalid_name");

        ShippingPoint? point = null;
        if (id is > 0)
        {
            point = await _db.ShippingPoints.FirstOrDefaultAsync(p => p.Id == id.Value, ct);
            if (point is null) return OperationResult<ShippingPoint>.Fail("النقطة غير موجودة.", "not_found");
            if (!actor.SeesAllOffices && point.OfficeId is int po && !actor.CanAccessOffice(po))
                return OperationResult<ShippingPoint>.Fail("هذه النقطة تتبع مكتبًا آخر.", "forbidden");
        }

        var isNew = point is null;
        point ??= new ShippingPoint { CreatedAtUtc = _clock.UtcNow, OfficeId = actor.OfficeId, IsActive = true };
        point.Name = n;
        point.StationId = stationId;
        point.Address = string.IsNullOrWhiteSpace(address) ? null : address!.Trim();
        point.Phone = string.IsNullOrWhiteSpace(phone) ? null : phone!.Trim();
        point.Hours = string.IsNullOrWhiteSpace(hours) ? null : hours!.Trim();
        point.ContactName = string.IsNullOrWhiteSpace(contactName) ? null : contactName!.Trim();
        if (isNew) _db.ShippingPoints.Add(point);
        _audit.Log(actor, isNew ? "إضافة نقطة شحن" : "تعديل نقطة شحن", "ShippingPoint",
            point.Id.ToString(), $"{point.Name} — {(point.Phone ?? "بلا تليفون")}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<ShippingPoint>.Ok(point);
    }

    /// <summary>تعطيل/تشغيل نقطة: لا حذف — السجل يبقى والشحنات القديمة تحمل اسمها.</summary>
    public async Task<OperationResult> SetActiveAsync(Actor actor, int id, bool active, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageOffices))
            return OperationResult.Fail("إدارة نقاط الشحن من صلاحية المالك أو المدير.", "forbidden");
        var point = await _db.ShippingPoints.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (point is null) return OperationResult.Fail("النقطة غير موجودة.", "not_found");
        if (!actor.SeesAllOffices && point.OfficeId is int po && !actor.CanAccessOffice(po))
            return OperationResult.Fail("هذه النقطة تتبع مكتبًا آخر.", "forbidden");
        point.IsActive = active;
        _audit.Log(actor, active ? "تشغيل نقطة شحن" : "تعطيل نقطة شحن", "ShippingPoint", point.Id.ToString(), point.Name);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }
}
