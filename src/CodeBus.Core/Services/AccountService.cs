using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// دليل الحسابات كما في القديمة (`views/accounts.js` و`ACCT_SEED` في app.html سطر 5924):
/// نفس الأكواد والأسماء والأنواع والطبائع، ونفس منع الحذف للحساب المستخدم في قيود.
/// </summary>
public class AccountService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public AccountService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db;
        _clock = clock;
    }

    /// <summary>الدليل الجاهز: ٢٩ حسابًا بنفس ترتيب القديمة وأكوادها.</summary>
    public static readonly (string Code, string Name, string Type, string Nature)[] Seed =
    {
        ("1010", "نقدية", "asset", "dr"),
        ("1011", "خزينة مكتب البداري", "asset", "dr"),
        ("1012", "خزينة مكتب طهطا", "asset", "dr"),
        ("1013", "خزينة مكتب جهينة", "asset", "dr"),
        ("1014", "خزينة مكتب سوهاج", "asset", "dr"),
        ("1015", "خزينة مكتب طما", "asset", "dr"),
        ("1016", "خزينة مكتب المراغة", "asset", "dr"),
        ("1017", "خزينة مكتب ساحل سليم", "asset", "dr"),
        ("1018", "خزينة مكتب ابوتيج", "asset", "dr"),
        ("1019", "خزينة مكتب شطورة", "asset", "dr"),
        ("1021", "خزينة مكتب كردوس", "asset", "dr"),
        ("1022", "خزينة مكتب صدفا", "asset", "dr"),
        ("1020", "بنك", "asset", "dr"),
        ("1030", "محفظة إلكترونية", "asset", "dr"),
        ("1100", "ذمم مدينة (عملاء)", "asset", "dr"),
        ("1130", "مخزون قطع الغيار", "asset", "dr"),
        ("1200", "الحافلات", "asset", "dr"),
        ("1290", "مجمع إهلاك الحافلات", "asset", "cr"),
        ("2010", "موردون (دائنون)", "liab", "cr"),
        ("2020", "تأمينات اجتماعية مستحقة", "liab", "cr"),
        ("2030", "ضريبة القيمة المضافة المستحقة", "liab", "cr"),
        ("2060", "أرصدة محافظ الركاب", "liab", "cr"),
        ("2070", "مستحق لمكاتب أخرى", "liab", "cr"),
        ("3010", "رأس المال", "equity", "cr"),
        ("3020", "أرباح مرحّلة", "equity", "cr"),
        ("4010", "إيراد تذاكر", "rev", "cr"),
        ("4020", "إيراد شحن", "rev", "cr"),
        ("5010", "وقود", "exp", "dr"),
        ("5020", "صيانة مركبات", "exp", "dr"),
        ("5030", "قطع غيار", "exp", "dr"),
        ("5040", "إيجار", "exp", "dr"),
        ("5050", "مصروفات مرتبات", "exp", "dr"),
        ("5060", "مصروفات إدارية", "exp", "dr"),
        ("5070", "مردودات", "exp", "dr"),
        ("5100", "مصروف إهلاك", "exp", "dr")
    };

    public static string TypeName(string type) => type switch
    {
        "asset" => "أصول",
        "liab" => "خصوم",
        "equity" => "حقوق ملكية",
        "rev" => "إيرادات",
        "exp" => "مصروفات",
        _ => type
    };

    public static string NatureName(string nature) => nature == "cr" ? "دائن" : "مدين";

    public Task<List<Account>> ListAsync(CancellationToken ct = default)
        => _db.Accounts.AsNoTracking().OrderBy(a => a.Code).ToListAsync(ct);

    public async Task<OperationResult<int>> SeedAsync(Actor actor, CancellationToken ct = default)
    {
        // إضافة الدليل الجاهز آمنة التكرار (أمر المالك ٢٥ ديسمبر): تضيف **الناقص فقط**،
        // ولا تمسّ حسابًا موجودًا عدّله المالك، وتقول له كم أضافت. الزر يظل ظاهرًا دائمًا.
        var existing = await _db.Accounts.AsNoTracking().Select(a => a.Code).ToListAsync(ct);
        var missing = Seed.Where(r => !existing.Contains(r.Code)).ToList();
        if (missing.Count == 0)
            return OperationResult<int>.Ok(0);

        var now = _clock.UtcNow;
        foreach (var row in missing)
        {
            _db.Accounts.Add(new Account
            {
                Code = row.Code, Name = row.Name, Type = row.Type, Nature = row.Nature,
                IsActive = true, CreatedAtUtc = now
            });
        }
        await _db.SaveChangesAsync(ct);
        return OperationResult<int>.Ok(missing.Count);
    }

    public async Task<OperationResult<Account>> SaveAsync(Actor actor, int? id, string code, string name, string type, string nature, CancellationToken ct = default)
    {
        code = (code ?? string.Empty).Trim();
        name = (name ?? string.Empty).Trim();
        if (code.Length == 0) return OperationResult<Account>.Fail("اكتب كود الحساب.", "code_required");
        if (name.Length == 0) return OperationResult<Account>.Fail("اكتب اسم الحساب.", "name_required");
        if (await _db.Accounts.AnyAsync(a => a.Code == code && a.Id != (id ?? 0), ct))
            return OperationResult<Account>.Fail("هذا الكود مستخدم في حساب آخر.", "duplicate_code");

        Account? account;
        if (id is > 0)
        {
            account = await _db.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct);
            if (account is null) return OperationResult<Account>.Fail("الحساب غير موجود.", "not_found");
        }
        else
        {
            account = new Account { CreatedAtUtc = _clock.UtcNow };
            _db.Accounts.Add(account);
        }
        account.Code = code;
        account.Name = name;
        account.Type = type is "asset" or "liab" or "equity" or "rev" or "exp" ? type : "asset";
        account.Nature = nature == "cr" ? "cr" : "dr";
        await _db.SaveChangesAsync(ct);
        return OperationResult<Account>.Ok(account);
    }

    public async Task<OperationResult> DeleteAsync(Actor actor, int id, CancellationToken ct = default)
    {
        var account = await _db.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null) return OperationResult.Fail("الحساب غير موجود.", "not_found");
        if (await _db.JournalLines.AnyAsync(l => l.AccountCode == account.Code, ct))
            return OperationResult.Fail("الحساب مستخدم في قيود — لا يُحذف.", "in_use");
        _db.Accounts.Remove(account);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }
}
