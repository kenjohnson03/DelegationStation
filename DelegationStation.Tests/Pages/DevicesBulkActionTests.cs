using DelegationStation.Interfaces;
using DelegationStation.Pages;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;

namespace DelegationStation.Tests.Pages
{
    [TestClass]
    public class DevicesBulkActionTests : BunitTestContext
    {
        [TestMethod]
        [DataRow("", true, false)]
        [DataRow("Make,Model,SerialNumber,OS,PreferredHostname,Action\n", true, false)]
        [DataRow("Make,Model,SerialNumber,OS,PreferredHostname,Action\nMake,Model,12345,Windows,ahost1,remove\n", true, false)]
        [DataRow("Dell,Laptop,12345,,,invalid\n", false, false)]
        [DataRow("Dell,Laptop,12345,,,remove\n", false, true)]
        [DataRow("Dell,Laptop,12345,,,invalid\nDell,Laptop,123456,,,remove\n", false, true)]
        public void UploadCsv_ShowsEmptyUploadErrorOnlyWhenNoValidRowsAndNoOtherErrors(
            string csv, bool expectEmptyUploadError, bool expectValidRows)
        {
            string contentRoot = Path.Combine(Path.GetTempPath(), $"DelegationStation-BulkUpload-{Guid.NewGuid():N}");
            Directory.CreateDirectory(contentRoot);
            try
            {
                JSInterop.Mode = JSRuntimeMode.Loose;
                this.AddAuthorization().SetAuthorized("TEST USER");
                var tag = new DeviceTag { Name = "Test Tag" };
                Services.AddSingleton<IDeviceTagDBService>(new Interfaces.Fakes.StubIDeviceTagDBService
                {
                    GetDeviceTagsAsyncIEnumerableOfStringString = (_, _) => Task.FromResult(new List<DeviceTag> { tag })
                });
                Services.AddSingleton<IDeviceDBService>(new Interfaces.Fakes.StubIDeviceDBService());
                Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
                Services.AddSingleton<IWebHostEnvironment>(new TestEnvironment { ContentRootPath = contentRoot });

                var cut = Render<DevicesBulkAction>();
                cut.Find(".form-check-input").Change(true);
                cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText(csv, "Devices.csv"));

                cut.WaitForAssertion(() =>
                {
                    Assert.AreEqual(expectEmptyUploadError,
                        cut.Markup.Contains("No valid device rows were found in the uploaded CSV."));
                    Assert.AreEqual(expectValidRows,
                        cut.FindAll("td").Any(cell => cell.TextContent == "Dell"));
                    if (csv.Contains("invalid"))
                    {
                        Assert.IsTrue(cut.Markup.Contains("Invalid action."));
                    }
                });
            }
            finally
            {
                Directory.Delete(contentRoot, recursive: true);
            }
        }

        private sealed class TestEnvironment : IWebHostEnvironment
        {
            public string ApplicationName { get; set; } = "DelegationStation";
            public string EnvironmentName { get; set; } = "Testing";
            public string ContentRootPath { get; set; } = "";
            public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
            public string WebRootPath { get; set; } = "";
            public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        }
    }
}
