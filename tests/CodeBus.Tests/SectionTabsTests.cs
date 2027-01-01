using System.Net;
using System.Net.Http;
using System.Reflection;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر المالك ٢٧ ديسمبر «من داخل الشاشة»: كل قسم يصبح مدخلًا واحدًا، وداخل شاشته شريط تبويبات
/// يفتح صفحات القسم نفسها. الطريقة (أ): التبويبات روابط للصفحات القائمة، فلا تُعاد بناء أي شاشة.
/// </summary>
public class SectionTabsTests
{
    private static readonly Assembly WebAssembly = typeof(CodeBus.Web.Controllers.TripsController).Assembly;

    [Fact(DisplayName = "تبويبات الأقسام: كل تبويب يقود إلى متحكم وإجراء موجودين فعلًا")]
    public void Every_tab_targets_a_real_action()
    {
        foreach (var section in SectionTabs.Sections)
        {
            foreach (var tab in section.Tabs)
            {
                var controller = WebAssembly.GetTypes().FirstOrDefault(t =>
                    typeof(Controller).IsAssignableFrom(t) && t.Name == tab.Controller + "Controller");
                Assert.True(controller is not null, $"لا يوجد متحكم اسمه {tab.Controller} (قسم {section.Title})");
                var action = controller!.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name == tab.Action && m.GetParameters().All(p => p.ParameterType != typeof(string) || p.HasDefaultValue || true));
                Assert.True(action is not null, $"لا يوجد إجراء {tab.Action} في {tab.Controller} (قسم {section.Title})");
            }
        }
    }

    [Fact(DisplayName = "تبويبات الأقسام: كل شاشة تعرف قسمها، والقسم يعرف شاشاته")]
    public void Section_round_trip()
    {
        foreach (var section in SectionTabs.Sections)
        {
            foreach (var tab in section.Tabs)
            {
                var found = SectionTabs.For(tab.Controller, tab.Action);
                Assert.NotNull(found);
                Assert.Equal(section.Key, found!.Key);
            }
        }
    }

    [Fact(DisplayName = "تبويبات الأقسام: الصيانة والأسطول والرحلات الخارجية معرَّفة (مثال المالك)")]
    public void Owner_examples_defined()
    {
        var maintenance = SectionTabs.For("Parts", "Index");
        Assert.NotNull(maintenance);
        Assert.Equal("الصيانة", maintenance!.Title);
        Assert.Contains(maintenance.Tabs, t => t.Controller == "Fleet" && t.Action == "MaintenanceReport");
        Assert.Contains(maintenance.Tabs, t => t.Controller == "PreTrip" && t.Action == "Index");

        var fleet = SectionTabs.For("Drivers", "Index");
        Assert.NotNull(fleet);
        Assert.Equal("الأسطول", fleet!.Title);
        Assert.Contains(fleet.Tabs, t => t.Controller == "Fleet" && t.Action == "Index");

        var ext = SectionTabs.For("ExternalTrips", "Index");
        Assert.NotNull(ext);
        Assert.Equal("الرحلات الخارجية", ext!.Title);
    }

    [Fact(DisplayName = "تبويبات الأقسام: شريط التبويبات يُعرض فعلًا داخل الشاشة على الحيّة/المعاينة")]
    public async Task Tabs_render_inside_section_screens()
    {
        using var app = new WebApp();
        var client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = true, HandleCookies = true, BaseAddress = new Uri("https://localhost")
        });
        var loginHtml = await client.GetStringAsync("/Account/Login");
        var token = System.Text.RegularExpressions.Regex.Match(loginHtml,
            "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var resp = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = "owner", ["Password"] = "Owner@2026", ["ReturnUrl"] = "", ["__RequestVerificationToken"] = token
        }));
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        var parts = await client.GetStringAsync("/Parts");
        Assert.Contains("data-section=\"maintenance\"", parts);
        Assert.Contains("href=\"/PreTrip\"", parts);
        Assert.Contains("href=\"/Fleet/MaintenanceReport\"", parts);

        var fleet = await client.GetStringAsync("/Fleet");
        Assert.Contains("data-section=\"fleet\"", fleet);
        Assert.Contains("href=\"/Drivers\"", fleet);
        Assert.Contains("href=\"/Petroapp\"", fleet);

        // شاشة خارج الأقسام لا تحمل أي شريط تبويبات.
        var home = await client.GetStringAsync("/");
        Assert.DoesNotContain("data-section=", home);
    }
}
