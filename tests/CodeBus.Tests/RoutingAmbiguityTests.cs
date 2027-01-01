using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل «المسار الملتبس» (عيب حيّ ٢٨ ديسمبر): كان في FleetController إجراءان بالاسم نفسه OpenTicket،
/// فكل ضغطة على «فتح تذكرة» من شاشة الصيانة ترمي AmbiguousMatchException (خطأ ٥٠٠) ولا تفتح شيئًا.
/// القاعدة: لا يتكرر اسم إجراء عام في المتحكم الواحد — لأن MVC لا يفرّق بينهما بمعاملات الدالة.
/// </summary>
public class RoutingAmbiguityTests
{
    private static IReadOnlyList<string> VerbsOf(MethodInfo m)
    {
        var verbs = new List<string>();
        foreach (var a in m.GetCustomAttributes(true))
        {
            var n = a.GetType().Name;
            if (n == "HttpGetAttribute") verbs.Add("GET");
            else if (n == "HttpPostAttribute") verbs.Add("POST");
            else if (n == "HttpPutAttribute") verbs.Add("PUT");
            else if (n == "HttpDeleteAttribute") verbs.Add("DELETE");
            else if (n == "AcceptVerbsAttribute")
                foreach (var v in (IEnumerable<string>)((dynamic)a).HttpMethods) verbs.Add(v.ToUpperInvariant());
        }
        if (verbs.Count == 0) verbs.Add("ANY");
        return verbs.Distinct().ToList();
    }

    [Fact(DisplayName = "لا إجراءين بنفس الاسم في أي متحكم (وإلا صار المسار ملتبسًا وردّ 500)")]
    public void No_Controller_Has_Two_Actions_With_The_Same_Name()
    {
        var asm = typeof(CodeBus.Web.Controllers.FleetController).Assembly;
        var problems = new List<string>();
        foreach (var type in asm.GetTypes().Where(t => typeof(Controller).IsAssignableFrom(t) && !t.IsAbstract))
        {
            var actions = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.ReturnType == typeof(IActionResult) || m.ReturnType == typeof(Task<IActionResult>))
                .Select(m => (m.Name, Verbs: VerbsOf(m)))
                .ToList();
            // الالتباس يقع فقط حين يشترك إجراءان في الاسم ونفس الفعل (GET/POST معًا مسموح)
            foreach (var g in actions.GroupBy(a => a.Name))
            {
                var seen = new HashSet<string>();
                foreach (var a in g)
                {
                    foreach (var v in a.Verbs)
                        if (!seen.Add(v))
                            problems.Add(type.Name + "." + g.Key + " (" + v + ")");
                }
            }
        }
        Assert.True(problems.Count == 0, "مسارات ملتبسة: " + string.Join(" · ", problems));
    }
}
