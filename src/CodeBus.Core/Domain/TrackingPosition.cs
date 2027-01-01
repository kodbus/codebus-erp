namespace CodeBus.Core.Domain;

/// <summary>
/// عيّنة موقع من جهاز التتبّع (فكرة المالك ٥، ٢٨ ديسمبر): تُحفظ أثناء المزامنة لتُستنتج منها التوقفات.
/// تُكتب فقط عند تغيّر يستحق (موقع تحرّك أو مرور زمن كافٍ)، وتُقرأ للتقارير. لا تُعدَّل ولا تُحذف.
/// </summary>
public class TrackingPosition
{
    public int Id { get; set; }
    public int DeviceId { get; set; }
    public DateTime AtUtc { get; set; }
    public double Lat { get; set; }
    public double Lon { get; set; }
    public int? SpeedKmh { get; set; }
}
