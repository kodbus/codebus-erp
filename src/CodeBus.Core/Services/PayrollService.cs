using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// المرتبات: تشغيل شهري (راتب − خصومات الحضور − السلف = الصافي)، ثم اعتماد وترحيل
/// يُنشئ لكل موظف حركة خزينة «خارج» وقيد يومية (5050 مصروفات مرتبات / 1010 نقدية).
/// </summary>
public sealed class PayrollService
{
    public const string SalaryAccount = "5050";

    /// <summary>حساب التأمينات الاجتماعية المستحقة (خصم) — تُرحَّل عليه حصة الموظف وحصة الشركة معًا.</summary>
    public const string InsuranceAccount = "2020";

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly AccountingService _accounting;

    public PayrollService(CodeBusDbContext db, IAppClock clock, AuditService audit, AccountingService accounting)
    {
        _db = db; _clock = clock; _audit = audit; _accounting = accounting;
    }

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS PayrollRuns (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  Period TEXT NOT NULL,
  OfficeId INTEGER NULL,
  Status TEXT NOT NULL DEFAULT 'draft',
  CreatedAtUtc TEXT NOT NULL,
  CreatedBy TEXT NOT NULL DEFAULT '',
  ApprovedAtUtc TEXT NULL,
  ApprovedBy TEXT NULL,
  TotalNet TEXT NOT NULL DEFAULT '0');", ct);

        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS PayrollItems (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  RunId INTEGER NOT NULL,
  EmployeeId INTEGER NOT NULL,
  EmployeeName TEXT NOT NULL DEFAULT '',
  BaseSalary TEXT NOT NULL DEFAULT '0',
  Deductions TEXT NOT NULL DEFAULT '0',
  Advances TEXT NOT NULL DEFAULT '0',
  Net TEXT NOT NULL DEFAULT '0',
  LateMinutes INTEGER NOT NULL DEFAULT 0,
  Insurance TEXT NOT NULL DEFAULT '0',
  CompanyInsurance TEXT NOT NULL DEFAULT '0',
  InsuranceJournalEntryId INTEGER NULL,
  TreasuryTransactionId INTEGER NULL,
  JournalEntryId INTEGER NULL);", ct);

        // أعمدة النسب التفصيلية على الجداول القائمة (تُضاف مرة واحدة).
        foreach (var sql in new[]
                 {
                     "ALTER TABLE PayrollItems ADD COLUMN LateMinutes INTEGER NOT NULL DEFAULT 0;",
                     "ALTER TABLE PayrollItems ADD COLUMN Insurance TEXT NOT NULL DEFAULT '0';",
                     "ALTER TABLE PayrollItems ADD COLUMN CompanyInsurance TEXT NOT NULL DEFAULT '0';",
                     "ALTER TABLE PayrollItems ADD COLUMN InsuranceJournalEntryId INTEGER NULL;",
                     "ALTER TABLE PayrollItems ADD COLUMN Commission TEXT NOT NULL DEFAULT '0';",
                     "ALTER TABLE PayrollItems ADD COLUMN Bonuses TEXT NOT NULL DEFAULT '0';"
                 })
        {
            try { await _db.Database.ExecuteSqlRawAsync(sql, ct); } catch { /* موجودة بالفعل */ }
        }

        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS EmployeeAdvances (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  EmployeeId INTEGER NOT NULL,
  Amount TEXT NOT NULL DEFAULT '0',
  GivenAtUtc TEXT NOT NULL,
  Note TEXT NULL,
  DeductedInItemId INTEGER NULL,
  CreatedByUserId INTEGER NOT NULL DEFAULT 0);", ct);
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS EmployeeDeductions (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  EmployeeId INTEGER NOT NULL,
  Amount TEXT NOT NULL DEFAULT '0',
  Reason TEXT NOT NULL DEFAULT '',
  Period TEXT NULL,
  AtUtc TEXT NOT NULL,
  CreatedByUserId INTEGER NOT NULL DEFAULT 0,
  AppliedInItemId INTEGER NULL,
  Kind TEXT NOT NULL DEFAULT 'deduction');", ct);

        // أمر المالك ٢٥ ديسمبر: السلفة بأقساط ورصيد متبقٍّ — أعمدة تُضاف لقاعدة قائمة بلا فقدان بيانات.
        foreach (var col in new[] { ("Installments", "INTEGER NOT NULL DEFAULT 1"),
                                    ("MonthlyAmount", "TEXT NOT NULL DEFAULT '0'"),
                                    ("Remaining", "TEXT NOT NULL DEFAULT '0'"),
                                    ("StartPeriod", "TEXT NULL") })
        {
            try { await _db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"EmployeeAdvances\" ADD COLUMN \"{col.Item1}\" {col.Item2};", ct); } catch { }
        }
        // ترحيل القواعد القديمة مرة واحدة: السلفة التي لم تُخصم بعد رصيدها = مبلغها (وإلا ظهرت بصفر).
        try
        {
            await _db.Database.ExecuteSqlRawAsync(
                "UPDATE \"EmployeeAdvances\" SET \"Remaining\" = \"Amount\" WHERE \"Remaining\" = '0' AND \"DeductedInItemId\" IS NULL;", ct);
        }
        catch { }
    }

    /// <summary>الرصيد المتبقي لكل سلفة (للقواعد القديمة التي لا تحمل رصيدًا: المبلغ كاملًا).</summary>
    public static decimal RemainingOf(EmployeeAdvance a) => a.Remaining;

    /// <summary>تسجيل خصم/جزاء على موظف — يُخصم مرة واحدة في الكشف المحدد أو في أول كشف بعده.</summary>
    public async Task<OperationResult<EmployeeDeduction>> AddDeductionAsync(Actor actor, int employeeId, decimal amount,
        string? reason, string? period = null, string? kind = "deduction", CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<EmployeeDeduction>.Fail("تسجيل الخصومات من صلاحية المالك أو المحاسب.", "forbidden");
        if (amount <= 0) return OperationResult<EmployeeDeduction>.Fail("مبلغ الخصم يجب أن يكون أكبر من صفر.", "invalid_amount");
        var text = (reason ?? string.Empty).Trim();
        if (text.Length < 3) return OperationResult<EmployeeDeduction>.Fail("اكتب سبب الخصم.", "reason_required");
        var emp = await _db.Employees.FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (emp is null) return OperationResult<EmployeeDeduction>.Fail("الموظف غير موجود.", "employee_not_found");
        var p = (period ?? string.Empty).Trim();
        if (p.Length > 0 && (p.Length != 7 || p[4] != '-' || !int.TryParse(p.AsSpan(0, 4), out _) || !int.TryParse(p.AsSpan(5, 2), out _)))
            return OperationResult<EmployeeDeduction>.Fail("شهر الخصم بصيغة yyyy-MM.", "invalid_period");

        var d = new EmployeeDeduction
        {
            EmployeeId = employeeId, Amount = decimal.Round(amount, 2), Reason = text,
            Period = p.Length > 0 ? p : null, AtUtc = _clock.UtcNow, CreatedByUserId = actor.UserId,
            Kind = kind == "penalty" ? "penalty" : "deduction"
        };
        _db.EmployeeDeductions.Add(d);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, d.Kind == "penalty" ? "جزاء موظف" : "خصم على موظف", "EmployeeDeduction", d.Id.ToString(),
            $"{emp.FullName} — {Fmt.Money(d.Amount)} — {text} — الشهر {(d.Period ?? "الأول بعد التسجيل")}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<EmployeeDeduction>.Ok(d);
    }

    /// <summary>الخصومات المستحقة على الموظف في هذا الشهر (غير المطبَّقة بعد).</summary>
    public async Task<decimal> AutoDeductionsAsync(int employeeId, string period, CancellationToken ct = default)
    {
        var list = await _db.EmployeeDeductions.AsNoTracking()
            .Where(d => d.EmployeeId == employeeId && d.AppliedInItemId == null).ToListAsync(ct);
        return decimal.Round(list
            .Where(d => string.IsNullOrWhiteSpace(d.Period) || string.CompareOrdinal(d.Period, period) <= 0)
            .Sum(d => d.Amount), 2);
    }

    /// <summary>تثبيت الخصومات على سطر الكشف عند الاعتماد: تُعلَّم مطبَّقة فلا تُخصم مرتين.</summary>
    private async Task ApplyDeductionsAsync(Actor actor, int employeeId, int itemId, decimal amount, string period,
        string employeeName, CancellationToken ct)
    {
        if (amount <= 0) return;
        var list = await _db.EmployeeDeductions
            .Where(d => d.EmployeeId == employeeId && d.AppliedInItemId == null)
            .OrderBy(d => d.AtUtc).ThenBy(d => d.Id).ToListAsync(ct);
        var left = decimal.Round(amount, 2);
        foreach (var d in list)
        {
            if (left <= 0) break;
            if (!string.IsNullOrWhiteSpace(d.Period) && string.CompareOrdinal(d.Period, period) > 0) continue;
            var take = Math.Min(d.Amount, left);
            if (take >= d.Amount)
            {
                d.AppliedInItemId = itemId;
                left = decimal.Round(left - take, 2);
                _audit.Log(actor, "تطبيق خصم في كشف المرتبات", "EmployeeDeduction", d.Id.ToString(),
                    $"{employeeName} — كشف {period}: {Fmt.Money(d.Amount)} — {d.Reason}");
            }
            else
            {
                // خصم جزئي: يبقى الباقي لشهر آخر.
                d.Amount = decimal.Round(d.Amount - take, 2);
                left = 0;
                _audit.Log(actor, "خصم جزئي في كشف المرتبات", "EmployeeDeduction", d.Id.ToString(),
                    $"{employeeName} — كشف {period}: خُصم {Fmt.Money(take)} وبقي {Fmt.Money(d.Amount)} — {d.Reason}");
            }
        }
    }

    /// <summary>
    /// قسط السلفة الشهري المستحق على الموظف لهذا الشهر: مجموع (الأقل من القسط والرصيد المتبقي)
    /// لكل سلفة سارية بدأت قبل أو في هذا الشهر. لا يُخصم أكثر من الرصيد أبدًا.
    /// </summary>
    public async Task<decimal> AutoAdvanceAsync(int employeeId, string period, CancellationToken ct = default)
    {
        var list = await _db.EmployeeAdvances.AsNoTracking()
            .Where(a => a.EmployeeId == employeeId)
            .ToListAsync(ct);
        var due = 0m;
        foreach (var a in list)
        {
            var remaining = RemainingOf(a);
            if (remaining <= 0) continue;
            if (!string.IsNullOrWhiteSpace(a.StartPeriod) && string.CompareOrdinal(a.StartPeriod, period) > 0) continue;
            var monthly = a.MonthlyAmount > 0 ? a.MonthlyAmount : a.Amount;
            due += Math.Min(monthly, remaining);
        }
        return decimal.Round(due, 2);
    }

    /// <summary>توزيع الخصم على السلف (الأقدم أولًا) عند اعتماد الكشف: يُنقص الرصيد ويُسجّل تدقيقًا لكل سلفة.</summary>
    private async Task AllocateAdvanceAsync(Actor actor, int employeeId, decimal amount, string period,
        string employeeName, CancellationToken ct)
    {
        var left = decimal.Round(amount, 2);
        if (left <= 0) return;
        var advances = await _db.EmployeeAdvances.Where(a => a.EmployeeId == employeeId)
            .OrderBy(a => a.GivenAtUtc).ThenBy(a => a.Id).ToListAsync(ct);
        foreach (var a in advances)
        {
            if (left <= 0) break;
            var remaining = RemainingOf(a);
            if (remaining <= 0) continue;
            if (!string.IsNullOrWhiteSpace(a.StartPeriod) && string.CompareOrdinal(a.StartPeriod, period) > 0) continue;
            var take = Math.Min(remaining, left);
            a.Remaining = decimal.Round(remaining - take, 2);
            left = decimal.Round(left - take, 2);
            _audit.Log(actor, "خصم قسط سلفة", "EmployeeAdvance", a.Id.ToString(),
                $"{employeeName} — كشف {period}: خُصم {Fmt.Money(take)} — الرصيد المتبقي {Fmt.Money(a.Remaining)}");
        }
        if (left > 0)
            _audit.Log(actor, "خصم سلفة بلا رصيد", "EmployeeAdvance", employeeId.ToString(),
                $"{employeeName} — كشف {period}: خُصم {Fmt.Money(amount)} والسلف لم تكفِ لتغطية {Fmt.Money(left)}");
    }

    public static string CurrentPeriod() => Fmt.ToCairo(DateTime.UtcNow).ToString("yyyy-MM");

    /// <summary>صيغة الشهر yyyy-MM صحيحة؟ (حماية: أي قيمة غريبة من الرابط لا تُسقِط الشاشة).</summary>
    public static bool IsValidPeriod(string? period) =>
        !string.IsNullOrWhiteSpace(period) && period!.Trim().Length == 7 &&
        DateTime.TryParseExact(period.Trim() + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out _);

    /// <summary>الشهر إن كان صالحًا وإلا الشهر الحالي — تُستخدم في كل شاشة تقرأ الشهر من الرابط.</summary>
    public static string SafePeriod(string? period) => IsValidPeriod(period) ? period!.Trim() : CurrentPeriod();

    private static (DateTime From, DateTime To) Range(string period)
    {
        var safe = SafePeriod(period);
        var p = DateTime.ParseExact(safe + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return (p, p.AddMonths(1));
    }

    /// <summary>سلفة موظف: تُسجَّل الآن وتُخصم عند أول تشغيل مرتبات بعدها.</summary>
    public async Task<OperationResult<EmployeeAdvance>> AddAdvanceAsync(
        Actor actor, int employeeId, decimal amount, string? note, CancellationToken ct = default,
        int installments = 1, DateTime? givenAt = null, string? startPeriod = null)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<EmployeeAdvance>.Fail("تسجيل السلفة من صلاحية المالك أو المحاسب.", "forbidden");
        if (amount <= 0) return OperationResult<EmployeeAdvance>.Fail("مبلغ السلفة يجب أن يكون أكبر من صفر.", "invalid_amount");
        var emp = await _db.Employees.FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (emp is null) return OperationResult<EmployeeAdvance>.Fail("الموظف غير موجود.", "employee_not_found");

        var parts = installments < 1 ? 1 : Math.Min(installments, 60);
        var total = decimal.Round(amount, 2);
        var advance = new EmployeeAdvance
        {
            EmployeeId = employeeId,
            Amount = total,
            GivenAtUtc = givenAt is DateTime g ? g : _clock.UtcNow,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            CreatedByUserId = actor.UserId,
            Installments = parts,
            MonthlyAmount = decimal.Round(total / parts, 2, MidpointRounding.AwayFromZero),
            Remaining = total,
            StartPeriod = string.IsNullOrWhiteSpace(startPeriod) ? null : startPeriod!.Trim()
        };
        _db.EmployeeAdvances.Add(advance);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "سلفة موظف", "EmployeeAdvance", advance.Id.ToString(),
            $"{emp.FullName} — {Fmt.Money(advance.Amount)} على {parts} قسطًا ({Fmt.Money(advance.MonthlyAmount)} شهريًا) — الرصيد {Fmt.Money(advance.Remaining)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<EmployeeAdvance>.Ok(advance);
    }

    /// <summary>إنشاء مسودة تشغيل مرتبات لشهر: يحسب الخصومات من الحضور والسلف غير المخصومة.</summary>
    public async Task<OperationResult<PayrollRun>> CreateRunAsync(
        Actor actor, string? period, int? officeId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<PayrollRun>.Fail("تشغيل المرتبات من صلاحية المالك أو المحاسب.", "forbidden");

        var p = string.IsNullOrWhiteSpace(period) ? CurrentPeriod() : period!.Trim();
        if (!DateTime.TryParseExact(p + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _))
            return OperationResult<PayrollRun>.Fail("صيغة الشهر غير صحيحة (yyyy-MM).", "invalid_period");

        if (await _db.PayrollRuns.AnyAsync(r => r.Period == p && r.OfficeId == officeId, ct))
            return OperationResult<PayrollRun>.Fail("يوجد تشغيل مرتبات لهذا الشهر بالفعل.", "duplicate_period");

        var (from, to) = Range(p);
        var employees = await _db.Employees.AsNoTracking()
            .Where(e => e.IsActive && (officeId == null || e.OfficeId == officeId))
            .OrderBy(e => e.FullName).ToListAsync(ct);
        if (employees.Count == 0) return OperationResult<PayrollRun>.Fail("لا يوجد موظفون نشطون في هذا النطاق.", "no_employees");

        // جدول المرتبات هو المصدر: الأساسي + البدلات − (غياب × قيمة اليوم + دقائق × قيمة الدقيقة) − التأمينات − السلف.
        var sheet = await new PayrollSheetService(_db, new SettingsService(_db), _clock).BuildAsync(p, officeId, ct);
        var sheetById = sheet.Rows.ToDictionary(r => r.EmployeeId);

        var settings = new SettingsService(_db);
        var insPct = decimal.TryParse(await settings.GetAsync(SettingsService.PayrollInsurancePercent, "0", ct),
            System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var ip) ? ip : 0m;
        // حصة الشركة: نسبة تُدخلها من شاشة الإعدادات، لا قيمة مثبّتة في الكود.
        var insCompanyPct = decimal.TryParse(await settings.GetAsync(SettingsService.PayrollInsuranceCompanyPercent, "0", ct),
            System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var icp) ? icp : 0m;

        var run = new PayrollRun
        {
            Period = p,
            OfficeId = officeId,
            Status = "draft",
            CreatedAtUtc = _clock.UtcNow,
            CreatedBy = actor.UserName
        };
        _db.PayrollRuns.Add(run);
        await _db.SaveChangesAsync(ct);

        foreach (var emp in employees)
        {
            var row = sheetById.TryGetValue(emp.Id, out var r) ? r : null;
            var basic = row?.Basic ?? emp.Salary;
            var allowances = row?.Allowances ?? emp.Allowances;
            // الخصومات والجزاءات تُطبَّق تلقائيًا (أمر main ٢٥ ديسمبر) إن لم يُدخل المشغّل خصمًا يدويًا.
            var deduction = row?.Deduction ?? 0m;
            if (deduction <= 0) deduction = await AutoDeductionsAsync(emp.Id, p, ct);
            // السلفة تُخصم تلقائيًا من الرصيد المتبقي (أمر المالك ٢٥ ديسمبر): لا خطوة يدوية،
            // ولا يُخصم أكثر من الرصيد، وإن انتهى الرصيد توقف الخصم.
            var advance = row?.Advances ?? 0m;
            if (advance <= 0) advance = await AutoAdvanceAsync(emp.Id, p, ct);
            var lateMinutes = row?.LateMinutes ?? 0;
            var absenceDays = row?.AbsenceDays ?? 0;
            var insurance = row?.Insurance ?? decimal.Round(basic * insPct / 100m, 2);
            var companyInsurance = decimal.Round(basic * insCompanyPct / 100m, 2);
            var commission = row?.Commission ?? 0m;
            var bonuses = row?.Bonuses ?? 0m;
            var net = row?.Net ?? decimal.Round(basic + allowances + commission + bonuses - deduction - insurance - advance, 2);

            _db.PayrollItems.Add(new PayrollItem
            {
                RunId = run.Id,
                EmployeeId = emp.Id,
                EmployeeName = emp.FullName,
                BaseSalary = basic,
                Allowances = allowances,
                AbsenceDays = absenceDays,
                Deductions = decimal.Round(deduction, 2),
                Advances = decimal.Round(advance, 2),
                LateMinutes = lateMinutes,
                Insurance = insurance,
                Commission = row?.Commission ?? 0m,
                Bonuses = bonuses,
                CompanyInsurance = companyInsurance,
                Net = net
            });
        }
        await _db.SaveChangesAsync(ct);

        var runItems = await _db.PayrollItems.Where(i => i.RunId == run.Id).ToListAsync(ct);
        run.Items = runItems.OrderBy(i => i.EmployeeName).ToList();
        run.TotalNet = runItems.Sum(i => i.Net);
        await _db.SaveChangesAsync(ct);

        _audit.Log(actor, "تشغيل مرتبات", "PayrollRun", run.Id.ToString(),
            $"{p} — {employees.Count} موظفًا — صافي {Fmt.Money(run.TotalNet)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<PayrollRun>.Ok(run);
    }

    /// <summary>
    /// يضمن وجود حساب التأمينات المستحقة 2020 في الدليل قبل الترحيل. يُضاف مرة واحدة فقط
    /// ولا يُمَس أي حساب قائم ولا يُعاد إنشاؤه.
    /// </summary>
    public async Task EnsureInsuranceAccountAsync(CancellationToken ct = default)
    {
        if (await _db.Accounts.AnyAsync(a => a.Code == InsuranceAccount, ct)) return;
        _db.Accounts.Add(new Account
        {
            Code = InsuranceAccount,
            Name = "تأمينات اجتماعية مستحقة",
            Type = "liab",
            Nature = "cr",
            IsActive = true,
            CreatedAtUtc = _clock.UtcNow
        });
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>كشف التأمينات الشهري: صف لكل موظف — الأساسي وحصة الموظف وحصة الشركة.</summary>
    public async Task<IReadOnlyList<PayrollInsuranceRow>> InsuranceStatementAsync(
        string? period, int? officeId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var p = string.IsNullOrWhiteSpace(period) ? CurrentPeriod() : period!.Trim();
        var rows = await (from i in _db.PayrollItems.AsNoTracking()
                          join r in _db.PayrollRuns.AsNoTracking() on i.RunId equals r.Id
                          where r.Period == p && (officeId == null || r.OfficeId == officeId)
                          orderby i.EmployeeName
                          select new PayrollInsuranceRow
                          {
                              EmployeeId = i.EmployeeId,
                              EmployeeName = i.EmployeeName,
                              BaseSalary = i.BaseSalary,
                              EmployeeShare = i.Insurance,
                              CompanyShare = i.CompanyInsurance,
                              Net = i.Net,
                              Status = r.Status,
                              Period = r.Period
                          }).ToListAsync(ct);
        return rows;
    }

    /// <summary>اعتماد وترحيل: حركة خزينة خارج + قيد يومية لكل موظف، والسلف تُعلَّم كمخصومة.</summary>
    public async Task<OperationResult<decimal>> ApproveAsync(Actor actor, int runId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<decimal>.Fail("اعتماد المرتبات من صلاحية المالك فقط.", "forbidden");

        var run = await _db.PayrollRuns.FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null) return OperationResult<decimal>.Fail("تشغيل المرتبات غير موجود.", "not_found");
        if (run.Status != "draft") return OperationResult<decimal>.Fail("هذا التشغيل معتمد بالفعل.", "already_approved");

        var (from, to) = Range(run.Period);
        if (await _accounting.IsLockedAsync(Fmt.FromCairo(to.AddDays(-1)), ct))
            return OperationResult<decimal>.Fail("الفترة المحاسبية مقفولة. افتحها أولًا.", "period_locked");

        var items = await _db.PayrollItems.Where(i => i.RunId == run.Id).ToListAsync(ct);
        if (items.Count == 0) return OperationResult<decimal>.Fail("لا يوجد سطور في التشغيل.", "empty");

        var paid = 0m;
        foreach (var item in items.Where(i => i.Net > 0))
        {
            var emp = await _db.Employees.FirstOrDefaultAsync(e => e.Id == item.EmployeeId, ct);
            var officeId = emp?.OfficeId ?? run.OfficeId;

            var movement = new TreasuryTransaction
            {
                OccurredAtUtc = _clock.UtcNow,
                Direction = LedgerDirection.Out,
                Amount = item.Net,
                Category = "مرتب",
                Description = $"مرتب {run.Period} — {item.EmployeeName}",
                UserId = actor.UserId,
                ReferenceNumber = $"PAY-{run.Period.Replace("-", "")}-{item.EmployeeId}",
                OfficeId = officeId
            };
            _db.TreasuryTransactions.Add(movement);
            await _db.SaveChangesAsync(ct);

            // القيد يُنشأ تلقائيًا مع الحركة (ترحيل تلقائي في نفس المعاملة) على حساب المرتبات 5050،
            // فلا نكتب قيدًا يدويًا ثانيًا — وإلا تضاعف المصروف مرتين في الدفاتر.
            var posted = await _db.JournalEntries.AsNoTracking()
                .FirstOrDefaultAsync(e => e.SourceType == TreasuryPostingService.SourceType && e.SourceId == movement.Id.ToString(), ct);
            item.TreasuryTransactionId = movement.Id;
            item.JournalEntryId = posted?.Id;
            paid += item.Net;

            // خصم السلفة من الرصيد المتبقي عند الاعتماد فقط (المسودة لا تُنقص الرصيد).
            if (item.Advances > 0)
                await AllocateAdvanceAsync(actor, item.EmployeeId, item.Advances, run.Period, item.EmployeeName, ct);

            // تثبيت الخصومات والجزاءات على سطر الكشف: تُعلَّم مطبَّقة فلا تُخصم مرتين.
            if (item.Deductions > 0)
                await ApplyDeductionsAsync(actor, item.EmployeeId, item.Id, item.Deductions, run.Period, item.EmployeeName, ct);

            // التأمينات: حصة الموظف وحصة الشركة تُرحَّلان على حساب التأمينات المستحقة 2020 (خصم)
            // لا على المصروف مباشرة، والمصروف 5050 يحمل الحصتين معًا في نفس القيد.
            var insuranceTotal = item.Insurance + item.CompanyInsurance;
            if (insuranceTotal > 0)
            {
                await EnsureInsuranceAccountAsync(ct);
                var insuranceEntry = await _accounting.AddEntryAsync(actor,
                    Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd"),
                    $"تأمينات اجتماعية {run.Period} — {item.EmployeeName}",
                    new List<(string Code, decimal Debit, decimal Credit, string? Memo)>
                    {
                        (SalaryAccount, insuranceTotal, 0m, "حصة الموظف + حصة الشركة"),
                        (InsuranceAccount, 0m, insuranceTotal, "تأمينات مستحقة")
                    }, officeId, ct);
                item.InsuranceJournalEntryId = insuranceEntry.Value?.Id;
            }

            foreach (var advance in await _db.EmployeeAdvances
                         .Where(a => a.EmployeeId == item.EmployeeId && a.DeductedInItemId == null && a.GivenAtUtc < Fmt.FromCairo(to))
                         .ToListAsync(ct))
                advance.DeductedInItemId = item.Id;

            // البند ٥٨: مكافآت هذا الشهر المصروفة مع المرتب تُعلَّم مصروفة بهذا التشغيل.
            try
            {
                foreach (var bonus in await _db.EmployeeBonuses
                             .Where(b => b.EmployeeId == item.EmployeeId && b.Status == "معتمد" && b.WithPayroll
                                 && b.PaidInPayrollRunId == null && b.ForMonth == run.Period)
                             .ToListAsync(ct))
                {
                    bonus.PaidInPayrollRunId = run.Id;
                    bonus.PaidAtUtc = _clock.UtcNow;
                }
            }
            catch { /* الجدول يُنشأ عند أول مكافأة */ }
        }

        run.Status = "approved";
        run.ApprovedAtUtc = _clock.UtcNow;
        run.ApprovedBy = actor.UserName;
        run.TotalNet = paid;
        await _db.SaveChangesAsync(ct);

        _audit.Log(actor, "اعتماد مرتبات", "PayrollRun", run.Id.ToString(),
            $"{run.Period} — صُرف {Fmt.Money(paid)} لـ {items.Count} موظفًا");
        await _db.SaveChangesAsync(ct);
        return OperationResult<decimal>.Ok(paid);
    }

    /// <summary>حذف مسودة لم تُعتمد (لا أثر مالي بعد). المسودة المعتمدة لا تُحذف أبدًا.</summary>
    public async Task<OperationResult> DeleteDraftAsync(Actor actor, int runId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult.Fail("حذف المسودة من صلاحية المالك فقط.", "forbidden");

        var run = await _db.PayrollRuns.FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null) return OperationResult.Fail("التشغيل غير موجود.", "not_found");
        if (run.Status != "draft") return OperationResult.Fail("لا يُحذف تشغيل معتمد أو مرحَّل.", "not_draft");

        var items = await _db.PayrollItems.Where(i => i.RunId == runId).ToListAsync(ct);
        _db.PayrollItems.RemoveRange(items);
        _db.PayrollRuns.Remove(run);
        await _db.SaveChangesAsync(ct);

        _audit.Log(actor, "حذف مسودة مرتبات", "PayrollRun", runId.ToString(), $"شهر {run.Period}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<IReadOnlyList<PayrollRun>> RunsAsync(CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var runs = await _db.PayrollRuns.AsNoTracking().OrderByDescending(r => r.Period).ThenByDescending(r => r.Id).ToListAsync(ct);
        var ids = runs.Select(r => r.Id).ToList();
        var items = await _db.PayrollItems.AsNoTracking().Where(i => ids.Contains(i.RunId)).ToListAsync(ct);
        foreach (var r in runs) r.Items = items.Where(i => i.RunId == r.Id).OrderBy(i => i.EmployeeName).ToList();
        return runs;
    }

    public async Task<IReadOnlyList<EmployeeAdvance>> OpenAdvancesAsync(CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        return await _db.EmployeeAdvances.AsNoTracking().Where(a => a.DeductedInItemId == null)
            .OrderByDescending(a => a.Id).ToListAsync(ct);
    }
}
