using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>
/// «دليل البرنامج» — شاشة واحدة للموظف الجديد: شرح كل شاشة بجملة، وكيف يبيع تذكرة،
/// وكيف يعمل صندوقه، وكيف يطبع. عربية بسيطة وبمثال عملي. لا قراءة ولا كتابة في البيانات.
/// </summary>
[Authorize]
public class GuideController : Controller
{
    public IActionResult Index() => View();
}
