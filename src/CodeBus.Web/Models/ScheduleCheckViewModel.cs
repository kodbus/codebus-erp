namespace CodeBus.Web.Models;

/// <summary>سطر تعارض في فاحص الجدول (قراءة فقط).</summary>
public record ScheduleConflictRow(string Kind, string Severity, int TripId, string Code, string Line, string When, string Detail);

/// <summary>شاشة فاحص الجدول: تعارضات جدول الرحلات قبل وقوعها.</summary>
public class ScheduleCheckViewModel
{
    public IReadOnlyList<ScheduleConflictRow> Rows { get; set; } = Array.Empty<ScheduleConflictRow>();
    public int Trips { get; set; }
    public int Days { get; set; }
    public DateTime FromUtc { get; set; }
    public DateTime ToUtc { get; set; }
}
