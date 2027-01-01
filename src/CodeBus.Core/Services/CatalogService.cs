using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// سجلات الإعداد: البنوك · طرق الدفع · فئات العملاء · قوائم الأسعار.
/// إضافة وتعديل وتعطيل فقط — لا حذف. ولا تُغيّر أي رقم في التذاكر أو القيود.
/// </summary>
public sealed class CatalogService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public CatalogService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public static readonly (string Code, string Name)[] BaseKinds =
    {
        ("cash", "نقدي"), ("wallet", "محفظة إلكترونية"), ("insta", "إنستاباي"), ("card", "بطاقة"), ("sub", "اشتراك")
    };

    private static OperationResult Check(Actor actor, string name)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageOffices))
            return OperationResult.Fail("إعدادات النظام من صلاحية المالك فقط.", "forbidden");
        if ((name ?? "").Trim().Length < 2) return OperationResult.Fail("الاسم مطلوب (حرفان على الأقل).", "invalid_name");
        return OperationResult.Ok();
    }

    // ===== البنوك =====
    public async Task<IReadOnlyList<BankAccount>> BanksAsync(CancellationToken ct = default)
        => await _db.BankAccounts.AsNoTracking().OrderBy(b => b.Name).ToListAsync(ct);

    public async Task<OperationResult<BankAccount>> SaveBankAsync(Actor actor, int id, string name, string? accountNumber, string? accountCode, string? notes, CancellationToken ct = default)
    {
        var check = Check(actor, name);
        if (!check.Succeeded) return OperationResult<BankAccount>.Fail(check.Error!, check.Code!);
        var clean = name.Trim();
        if (await _db.BankAccounts.AnyAsync(b => b.Name == clean && b.Id != id, ct))
            return OperationResult<BankAccount>.Fail("يوجد بنك بنفس الاسم.", "duplicate");
        if (!string.IsNullOrWhiteSpace(accountCode) && !await _db.Accounts.AnyAsync(a => a.Code == accountCode!.Trim(), ct))
            return OperationResult<BankAccount>.Fail("كود الحساب غير موجود في دليل الحسابات.", "account_not_found");
        var bank = id > 0 ? await _db.BankAccounts.FirstOrDefaultAsync(b => b.Id == id, ct) : null;
        if (id > 0 && bank is null) return OperationResult<BankAccount>.Fail("البنك غير موجود.", "not_found");
        if (bank is null) { bank = new BankAccount { CreatedAtUtc = _clock.UtcNow }; _db.BankAccounts.Add(bank); }
        bank.Name = clean;
        bank.AccountNumber = string.IsNullOrWhiteSpace(accountNumber) ? null : accountNumber!.Trim();
        bank.AccountCode = string.IsNullOrWhiteSpace(accountCode) ? null : accountCode!.Trim();
        bank.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes!.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, id > 0 ? "تعديل بنك" : "إضافة بنك", "BankAccount", bank.Id.ToString(), bank.Name);
        await _db.SaveChangesAsync(ct);
        return OperationResult<BankAccount>.Ok(bank);
    }

    public async Task<OperationResult> ToggleBankAsync(Actor actor, int id, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageOffices)) return OperationResult.Fail("إعدادات النظام من صلاحية المالك فقط.", "forbidden");
        var bank = await _db.BankAccounts.FirstOrDefaultAsync(b => b.Id == id, ct);
        if (bank is null) return OperationResult.Fail("البنك غير موجود.", "not_found");
        bank.IsActive = !bank.IsActive;
        _audit.Log(actor, bank.IsActive ? "تنشيط بنك" : "تعطيل بنك", "BankAccount", bank.Id.ToString(), bank.Name);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    // ===== طرق الدفع =====
    public async Task<IReadOnlyList<PaymentMethodSetting>> PaymentMethodsAsync(CancellationToken ct = default)
        => await _db.PaymentMethods.AsNoTracking().OrderBy(p => p.Sort).ThenBy(p => p.Name).ToListAsync(ct);

    public async Task<OperationResult<PaymentMethodSetting>> SavePaymentMethodAsync(Actor actor, int id, string name, string baseKind, CancellationToken ct = default)
    {
        var check = Check(actor, name);
        if (!check.Succeeded) return OperationResult<PaymentMethodSetting>.Fail(check.Error!, check.Code!);
        if (!BaseKinds.Any(k => k.Code == baseKind)) return OperationResult<PaymentMethodSetting>.Fail("اختر أصل الطريقة (نقدي/محفظة/إنستاباي/بطاقة/اشتراك).", "invalid_kind");
        var clean = name.Trim();
        if (await _db.PaymentMethods.AnyAsync(p => p.Name == clean && p.Id != id, ct))
            return OperationResult<PaymentMethodSetting>.Fail("توجد طريقة بنفس الاسم.", "duplicate");
        var method = id > 0 ? await _db.PaymentMethods.FirstOrDefaultAsync(p => p.Id == id, ct) : null;
        if (id > 0 && method is null) return OperationResult<PaymentMethodSetting>.Fail("الطريقة غير موجودة.", "not_found");
        if (method is null)
        {
            var maxSort = await _db.PaymentMethods.AnyAsync(ct) ? await _db.PaymentMethods.MaxAsync(p => p.Sort, ct) : 0;
            method = new PaymentMethodSetting { CreatedAtUtc = _clock.UtcNow, Sort = maxSort + 1 };
            _db.PaymentMethods.Add(method);
        }
        method.Name = clean;
        method.BaseKind = baseKind;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, id > 0 ? "تعديل طريقة دفع" : "إضافة طريقة دفع", "PaymentMethod", method.Id.ToString(), method.Name);
        await _db.SaveChangesAsync(ct);
        return OperationResult<PaymentMethodSetting>.Ok(method);
    }

    public async Task<OperationResult> TogglePaymentMethodAsync(Actor actor, int id, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageOffices)) return OperationResult.Fail("إعدادات النظام من صلاحية المالك فقط.", "forbidden");
        var method = await _db.PaymentMethods.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (method is null) return OperationResult.Fail("الطريقة غير موجودة.", "not_found");
        method.IsActive = !method.IsActive;
        _audit.Log(actor, method.IsActive ? "تنشيط طريقة دفع" : "تعطيل طريقة دفع", "PaymentMethod", method.Id.ToString(), method.Name);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    // ===== فئات العملاء =====
    public async Task<IReadOnlyList<CustomerCategory>> CategoriesAsync(CancellationToken ct = default)
        => await _db.CustomerCategories.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);

    public async Task<OperationResult<CustomerCategory>> SaveCategoryAsync(Actor actor, int id, string name, decimal discountPercent, CancellationToken ct = default)
    {
        var check = Check(actor, name);
        if (!check.Succeeded) return OperationResult<CustomerCategory>.Fail(check.Error!, check.Code!);
        if (discountPercent < 0 || discountPercent > 100) return OperationResult<CustomerCategory>.Fail("نسبة الخصم بين ٠ و١٠٠.", "invalid_percent");
        var clean = name.Trim();
        if (await _db.CustomerCategories.AnyAsync(c => c.Name == clean && c.Id != id, ct))
            return OperationResult<CustomerCategory>.Fail("توجد فئة بنفس الاسم.", "duplicate");
        var cat = id > 0 ? await _db.CustomerCategories.FirstOrDefaultAsync(c => c.Id == id, ct) : null;
        if (id > 0 && cat is null) return OperationResult<CustomerCategory>.Fail("الفئة غير موجودة.", "not_found");
        if (cat is null) { cat = new CustomerCategory { CreatedAtUtc = _clock.UtcNow }; _db.CustomerCategories.Add(cat); }
        cat.Name = clean;
        cat.DiscountPercent = decimal.Round(discountPercent, 2);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, id > 0 ? "تعديل فئة عملاء" : "إضافة فئة عملاء", "CustomerCategory", cat.Id.ToString(), cat.Name);
        await _db.SaveChangesAsync(ct);
        return OperationResult<CustomerCategory>.Ok(cat);
    }

    public async Task<OperationResult> ToggleCategoryAsync(Actor actor, int id, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageOffices)) return OperationResult.Fail("إعدادات النظام من صلاحية المالك فقط.", "forbidden");
        var cat = await _db.CustomerCategories.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (cat is null) return OperationResult.Fail("الفئة غير موجودة.", "not_found");
        cat.IsActive = !cat.IsActive;
        _audit.Log(actor, cat.IsActive ? "تنشيط فئة عملاء" : "تعطيل فئة عملاء", "CustomerCategory", cat.Id.ToString(), cat.Name);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    // ===== قوائم الأسعار =====
    public async Task<IReadOnlyList<PriceList>> PriceListsAsync(CancellationToken ct = default)
        => await _db.PriceLists.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);

    public async Task<OperationResult<PriceList>> SavePriceListAsync(Actor actor, int id, string name, int? categoryId, int? customerId, decimal discountPercent, CancellationToken ct = default)
    {
        var check = Check(actor, name);
        if (!check.Succeeded) return OperationResult<PriceList>.Fail(check.Error!, check.Code!);
        if (discountPercent < 0 || discountPercent > 100) return OperationResult<PriceList>.Fail("نسبة الخصم بين ٠ و١٠٠.", "invalid_percent");
        if (categoryId is int cid && cid > 0 && !await _db.CustomerCategories.AnyAsync(c => c.Id == cid, ct))
            return OperationResult<PriceList>.Fail("الفئة غير موجودة.", "category_not_found");
        if (customerId is int cuid && cuid > 0 && !await _db.Customers.AnyAsync(c => c.Id == cuid, ct))
            return OperationResult<PriceList>.Fail("العميل غير موجود.", "customer_not_found");
        var clean = name.Trim();
        if (await _db.PriceLists.AnyAsync(p => p.Name == clean && p.Id != id, ct))
            return OperationResult<PriceList>.Fail("توجد قائمة بنفس الاسم.", "duplicate");
        var list = id > 0 ? await _db.PriceLists.FirstOrDefaultAsync(p => p.Id == id, ct) : null;
        if (id > 0 && list is null) return OperationResult<PriceList>.Fail("القائمة غير موجودة.", "not_found");
        if (list is null) { list = new PriceList { CreatedAtUtc = _clock.UtcNow }; _db.PriceLists.Add(list); }
        list.Name = clean;
        list.CustomerCategoryId = categoryId is > 0 ? categoryId : null;
        list.CustomerId = customerId is > 0 ? customerId : null;
        list.DiscountPercent = decimal.Round(discountPercent, 2);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, id > 0 ? "تعديل قائمة أسعار" : "إضافة قائمة أسعار", "PriceList", list.Id.ToString(), list.Name);
        await _db.SaveChangesAsync(ct);
        return OperationResult<PriceList>.Ok(list);
    }

    public async Task<OperationResult> TogglePriceListAsync(Actor actor, int id, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageOffices)) return OperationResult.Fail("إعدادات النظام من صلاحية المالك فقط.", "forbidden");
        var list = await _db.PriceLists.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (list is null) return OperationResult.Fail("القائمة غير موجودة.", "not_found");
        list.IsActive = !list.IsActive;
        _audit.Log(actor, list.IsActive ? "تنشيط قائمة أسعار" : "تعطيل قائمة أسعار", "PriceList", list.Id.ToString(), list.Name);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }
}
