using DelegationStation.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace DelegationStation.Tests.Pages
{
    [TestClass]
    public class AppTests : BunitTestContext
    {
        [TestMethod]
        public void UnknownRouteShouldShowPageNotFoundAlert()
        {
            var authContext = this.AddAuthorization();
            authContext.SetAuthorized("TEST USER");
            ComponentFactories.AddStub<MaintenanceBanner>();
            ComponentFactories.AddStub<NavMenu>();
            ComponentFactories.AddStub<LoginDisplay>();
            Services.GetRequiredService<NavigationManager>().NavigateTo("/nonexistent-page");

            var cut = Render<DelegationStation.App>();

            cut.WaitForAssertion(() =>
                Assert.AreEqual("Page Not Found",
                    cut.Find(".alert-danger[role='alert']").TextContent.Trim()));
        }
    }
}
