using DelegationStation.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.QualityTools.Testing.Fakes;
using Microsoft.Extensions.Configuration;
using DelegationStation.Interfaces;

namespace DelegationStation.Tests.Pages
{
    [TestClass]
    public class SystemStatusTests : Bunit.TestContext
    {
        private static DelegationStation.Interfaces.Fakes.StubIDeviceTagDBService CreateTagService(List<DeviceTag> deviceTags)
        {
            return new DelegationStation.Interfaces.Fakes.StubIDeviceTagDBService()
            {
                CurrentSearchGet = () => new DelegationStation.Services.DeviceTagSearch()
                    { pageNumber = 1, pageSize = 10, name = string.Empty },
                GetDeviceTagsAsyncIEnumerableOfStringString =
                    (groupIds, name) => Task.FromResult(deviceTags),
                GetDeviceTagCountAsyncIEnumerableOfStringString =
                    (groupIds, name) => Task.FromResult(deviceTags.Count),
                GetDeviceTagsByPageAsyncIEnumerableOfStringInt32Int32String =
                    (groupIds, pageNumber, pageSize, name) => Task.FromResult(deviceTags)
            };
        }

        private void ConfigureSettings(Guid defaultId, int maxCorpIDsAllowed = 10000, int warningThresholdPercent = 90)
        {
            var myConfiguration = new Dictionary<string, string?>
            {
                {"DefaultAdminGroupObjectId", defaultId.ToString()},
                {"MAX_CORPIDS_ALLOWED", "99999"}
            };

            Services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
                .AddInMemoryCollection(myConfiguration)
                .Build());
            Services.AddSingleton<ISystemSettingsDBService>(
                new DelegationStation.Interfaces.Fakes.StubISystemSettingsDBService
                {
                    GetSystemSettingsAsync = () => Task.FromResult<DelegationStationShared.Models.SystemSettings?>(new()
                    {
                        MaxCorpIdsAllowed = maxCorpIDsAllowed,
                        CorpIdWarningThresholdPercent = warningThresholdPercent
                    })
                });
        }

        private void ConfigureStatusPage()
        {
            var authContext = this.AddAuthorization();
            authContext.SetAuthorized("TEST USER");
            Services.AddSingleton<IDeviceTagDBService>(CreateTagService(new List<DeviceTag>()));
            Services.AddSingleton<IDeviceDBService>(
                new DelegationStation.Interfaces.Fakes.StubIDeviceDBService
                {
                    GetDevicesByTagAsyncString = _ => Task.FromResult(new List<Device>())
                });
            Services.AddSingleton<ICorpIdDBService>(
                new DelegationStation.Interfaces.Fakes.StubICorpIdDBService
                {
                    GetCorpIDCounterAsync = () => Task.FromResult<CorpIDCounter?>(new CorpIDCounter(80))
                });
        }

        [DataTestMethod]
        [DataRow(80, "text-warning")]
        [DataRow(81, "text-success")]
        public void UtilizationShouldUseDatabaseWarningThreshold(int threshold, string expectedStyle)
        {
            using (ShimsContext.Create())
            {
                ConfigureStatusPage();
                ConfigureSettings(Guid.NewGuid(), 100, threshold);

                var cut = Render<SystemStatus>();

                Assert.IsTrue(cut.Find(".fs-4").ClassList.Contains(expectedStyle));
            }
        }

        [TestMethod]
        public void CorporateIdentifierStatusShouldShowErrorWhenSettingsMissing()
        {
            using (ShimsContext.Create())
            {
                ConfigureStatusPage();
                ConfigureSettings(Guid.NewGuid());
                Services.AddSingleton<ISystemSettingsDBService>(
                    new DelegationStation.Interfaces.Fakes.StubISystemSettingsDBService
                    {
                        GetSystemSettingsAsync = () => Task.FromResult<DelegationStationShared.Models.SystemSettings?>(null)
                    });

                var cut = Render<SystemStatus>();

                Assert.IsTrue(cut.Markup.Contains("Failed to load Corporate Identifier status."));
                Assert.IsFalse(cut.Markup.Contains("Total Allowed"));
                Assert.AreEqual(0, cut.FindAll("#tag-search, form, table, nav").Count);
                Assert.IsFalse(cut.Markup.Contains("Corporate Identifiers by Tag"));
            }
        }

        [TestMethod]
        public void CorporateIdentifierStatusShouldShowErrorWhenSettingsLoadFails()
        {
            using (ShimsContext.Create())
            {
                ConfigureStatusPage();
                ConfigureSettings(Guid.NewGuid());
                Services.AddSingleton<ISystemSettingsDBService>(
                    new DelegationStation.Interfaces.Fakes.StubISystemSettingsDBService
                    {
                        GetSystemSettingsAsync = () => throw new InvalidOperationException("Invalid system settings.")
                    });

                var cut = Render<SystemStatus>();

                Assert.IsTrue(cut.Markup.Contains("Failed to load Corporate Identifier status."));
                Assert.IsFalse(cut.Markup.Contains("Total Allowed"));
                Assert.AreEqual(0, cut.FindAll("#tag-search, form, table, nav").Count);
                Assert.IsFalse(cut.Markup.Contains("Corporate Identifiers by Tag"));
            }
        }

        [TestMethod]
        public void CorporateIdentifierStatusShouldRenderCounterValues()
        {
            using (ShimsContext.Create())
            {
                // Arrange
                Guid defaultId = Guid.NewGuid();
                var authContext = this.AddAuthorization();
                authContext.SetAuthorized("TEST USER");
                authContext.SetClaims(new System.Security.Claims.Claim("name", "TEST USER"));
                authContext.SetClaims(new System.Security.Claims.Claim("http://schemas.microsoft.com/ws/2008/06/identity/claims/role", defaultId.ToString()));

                var fakeDeviceTagDBService = CreateTagService(new List<DeviceTag>());
                var fakeDeviceDBService = new DelegationStation.Interfaces.Fakes.StubIDeviceDBService()
                {
                    GetDevicesByTagAsyncString = (tagId) => Task.FromResult(new List<Device>())
                };
                var fakeCorpIdDBService = new DelegationStation.Interfaces.Fakes.StubICorpIdDBService()
                {
                    GetCorpIDCounterAsync = () => Task.FromResult<CorpIDCounter?>(new CorpIDCounter(2500))
                };

                Services.AddSingleton<IDeviceTagDBService>(fakeDeviceTagDBService);
                Services.AddSingleton<IDeviceDBService>(fakeDeviceDBService);
                Services.AddSingleton<ICorpIdDBService>(fakeCorpIdDBService);
                ConfigureSettings(defaultId, 10000);

                // Act
                var cut = Render<SystemStatus>();

                // Assert
                Assert.IsTrue(cut.Markup.Contains("10000"), $"Max allowed corporate identifiers should be rendered.\nActual:\n{cut.Markup}");
                Assert.IsTrue(cut.Markup.Contains("2500"), "Current corporate identifier count should be rendered.");
                Assert.IsTrue(cut.Markup.Contains("25%"), "Utilization percentage should be rendered.");
                Assert.IsTrue(cut.Markup.Contains("text-success"), "Utilization below 90% should use the success style.");
            }
        }

        [TestMethod]
        public void CorporateIdentifierStatusShouldShowErrorWhenCounterMissing()
        {
            using (ShimsContext.Create())
            {
                // Arrange
                Guid defaultId = Guid.NewGuid();
                var authContext = this.AddAuthorization();
                authContext.SetAuthorized("TEST USER");
                authContext.SetClaims(new System.Security.Claims.Claim("name", "TEST USER"));
                authContext.SetClaims(new System.Security.Claims.Claim("http://schemas.microsoft.com/ws/2008/06/identity/claims/role", defaultId.ToString()));

                var fakeDeviceTagDBService = CreateTagService(new List<DeviceTag>());
                var fakeDeviceDBService = new DelegationStation.Interfaces.Fakes.StubIDeviceDBService()
                {
                    GetDevicesByTagAsyncString = (tagId) => Task.FromResult(new List<Device>())
                };
                var fakeCorpIdDBService = new DelegationStation.Interfaces.Fakes.StubICorpIdDBService()
                {
                    GetCorpIDCounterAsync = () => Task.FromResult<CorpIDCounter?>(null)
                };

                Services.AddSingleton<IDeviceTagDBService>(fakeDeviceTagDBService);
                Services.AddSingleton<IDeviceDBService>(fakeDeviceDBService);
                Services.AddSingleton<ICorpIdDBService>(fakeCorpIdDBService);
                ConfigureSettings(defaultId);

                // Act
                var cut = Render<SystemStatus>();

                // Assert
                Assert.IsTrue(cut.Markup.Contains("Corporate Identifier counter was not found in the database."),
                    $"An error message should be shown when the counter is missing.\nActual:\n{cut.Markup}");
            }
        }

        [TestMethod]
        public void CorporateIdentifierStatusShouldShowErrorWhenCounterLoadFails()
        {
            using (ShimsContext.Create())
            {
                // Arrange
                Guid defaultId = Guid.NewGuid();
                var authContext = this.AddAuthorization();
                authContext.SetAuthorized("TEST USER");
                authContext.SetClaims(new System.Security.Claims.Claim("name", "TEST USER"));
                authContext.SetClaims(new System.Security.Claims.Claim("http://schemas.microsoft.com/ws/2008/06/identity/claims/role", defaultId.ToString()));

                var fakeDeviceTagDBService = CreateTagService(new List<DeviceTag>());
                var fakeDeviceDBService = new DelegationStation.Interfaces.Fakes.StubIDeviceDBService()
                {
                    GetDevicesByTagAsyncString = (tagId) => Task.FromResult(new List<Device>())
                };
                var fakeCorpIdDBService = new DelegationStation.Interfaces.Fakes.StubICorpIdDBService()
                {
                    GetCorpIDCounterAsync = () => throw new Exception("Database unavailable")
                };

                Services.AddSingleton<IDeviceTagDBService>(fakeDeviceTagDBService);
                Services.AddSingleton<IDeviceDBService>(fakeDeviceDBService);
                Services.AddSingleton<ICorpIdDBService>(fakeCorpIdDBService);
                ConfigureSettings(defaultId);

                // Act
                var cut = Render<SystemStatus>();

                // Assert
                Assert.IsTrue(cut.Markup.Contains("Failed to load Corporate Identifier status."),
                    $"An error message should be shown when loading the counter throws.\nActual:\n{cut.Markup}");
            }
        }

        [TestMethod]
        public void UtilizationShouldUseDangerStyleWhenAtOrAboveLimit()
        {
            using (ShimsContext.Create())
            {
                // Arrange
                Guid defaultId = Guid.NewGuid();
                var authContext = this.AddAuthorization();
                authContext.SetAuthorized("TEST USER");
                authContext.SetClaims(new System.Security.Claims.Claim("name", "TEST USER"));
                authContext.SetClaims(new System.Security.Claims.Claim("http://schemas.microsoft.com/ws/2008/06/identity/claims/role", defaultId.ToString()));

                var fakeDeviceTagDBService = CreateTagService(new List<DeviceTag>());
                var fakeDeviceDBService = new DelegationStation.Interfaces.Fakes.StubIDeviceDBService()
                {
                    GetDevicesByTagAsyncString = (tagId) => Task.FromResult(new List<Device>())
                };
                var fakeCorpIdDBService = new DelegationStation.Interfaces.Fakes.StubICorpIdDBService()
                {
                    GetCorpIDCounterAsync = () => Task.FromResult<CorpIDCounter?>(new CorpIDCounter(150))
                };

                Services.AddSingleton<IDeviceTagDBService>(fakeDeviceTagDBService);
                Services.AddSingleton<IDeviceDBService>(fakeDeviceDBService);
                Services.AddSingleton<ICorpIdDBService>(fakeCorpIdDBService);
                ConfigureSettings(defaultId, 100);

                // Act
                var cut = Render<SystemStatus>();

                // Assert
                Assert.IsTrue(cut.Markup.Contains("text-danger"),
                    $"Utilization at or above 100% should use the danger style.\nActual:\n{cut.Markup}");
                // The count is capped at the max allowed for display purposes.
                Assert.IsTrue(cut.Markup.Contains("100%"), "Utilization should be capped at 100%.");
            }
        }

        [TestMethod]
        public void TagsTableShouldRenderTagsWithSyncedDeviceCounts()
        {
            using (ShimsContext.Create())
            {
                // Arrange
                Guid defaultId = Guid.NewGuid();
                var authContext = this.AddAuthorization();
                authContext.SetAuthorized("TEST USER");
                authContext.SetClaims(new System.Security.Claims.Claim("name", "TEST USER"));
                authContext.SetClaims(new System.Security.Claims.Claim("http://schemas.microsoft.com/ws/2008/06/identity/claims/role", defaultId.ToString()));

                DeviceTag deviceTag = new DeviceTag() { Name = "testTag" };
                var deviceTags = new List<DeviceTag> { deviceTag };
                var fakeDeviceTagDBService = CreateTagService(deviceTags);

                var devices = new List<Device>
                {
                    new Device() { Status = DelegationStationShared.Enums.DeviceStatus.Synced },
                    new Device() { Status = DelegationStationShared.Enums.DeviceStatus.Synced },
                    new Device() { Status = DelegationStationShared.Enums.DeviceStatus.Added }
                };
                var fakeDeviceDBService = new DelegationStation.Interfaces.Fakes.StubIDeviceDBService()
                {
                    GetDevicesByTagAsyncString = (tagId) => Task.FromResult(devices)
                };
                var fakeCorpIdDBService = new DelegationStation.Interfaces.Fakes.StubICorpIdDBService()
                {
                    GetCorpIDCounterAsync = () => Task.FromResult<CorpIDCounter?>(new CorpIDCounter(0))
                };

                Services.AddSingleton<IDeviceTagDBService>(fakeDeviceTagDBService);
                Services.AddSingleton<IDeviceDBService>(fakeDeviceDBService);
                Services.AddSingleton<ICorpIdDBService>(fakeCorpIdDBService);
                ConfigureSettings(defaultId, 10000);

                // Act
                var cut = Render<SystemStatus>();

                // Assert
                Assert.IsTrue(cut.Markup.Contains("testTag"), $"Tag name should be rendered.\nActual:\n{cut.Markup}");
                // Only the two Synced devices should be counted.
                Assert.IsTrue(cut.Markup.Contains("<td>2</td>"), "Only synced devices should be counted.");
            }
        }

        [TestMethod]
        public void TagsTableShouldShowNoTagsMessageWhenEmpty()
        {
            using (ShimsContext.Create())
            {
                // Arrange
                Guid defaultId = Guid.NewGuid();
                var authContext = this.AddAuthorization();
                authContext.SetAuthorized("TEST USER");
                authContext.SetClaims(new System.Security.Claims.Claim("name", "TEST USER"));
                authContext.SetClaims(new System.Security.Claims.Claim("http://schemas.microsoft.com/ws/2008/06/identity/claims/role", defaultId.ToString()));

                var fakeDeviceTagDBService = CreateTagService(new List<DeviceTag>());
                var fakeDeviceDBService = new DelegationStation.Interfaces.Fakes.StubIDeviceDBService()
                {
                    GetDevicesByTagAsyncString = (tagId) => Task.FromResult(new List<Device>())
                };
                var fakeCorpIdDBService = new DelegationStation.Interfaces.Fakes.StubICorpIdDBService()
                {
                    GetCorpIDCounterAsync = () => Task.FromResult<CorpIDCounter?>(new CorpIDCounter(0))
                };

                Services.AddSingleton<IDeviceTagDBService>(fakeDeviceTagDBService);
                Services.AddSingleton<IDeviceDBService>(fakeDeviceDBService);
                Services.AddSingleton<ICorpIdDBService>(fakeCorpIdDBService);
                ConfigureSettings(defaultId);

                // Act
                var cut = Render<SystemStatus>();

                // Assert
                Assert.IsTrue(cut.Markup.Contains("No tags found."),
                    $"A no tags message should be shown when there are no tags.\nActual:\n{cut.Markup}");
            }
        }

        [TestMethod]
        public void TagsTableShouldShowErrorWhenDeviceCountRetrievalFails()
        {
            using (ShimsContext.Create())
            {
                // Arrange
                Guid defaultId = Guid.NewGuid();
                var authContext = this.AddAuthorization();
                authContext.SetAuthorized("TEST USER");
                authContext.SetClaims(new System.Security.Claims.Claim("name", "TEST USER"));
                authContext.SetClaims(new System.Security.Claims.Claim("http://schemas.microsoft.com/ws/2008/06/identity/claims/role", defaultId.ToString()));

                DeviceTag deviceTag = new DeviceTag() { Name = "testTag" };
                var fakeDeviceTagDBService = CreateTagService(new List<DeviceTag> { deviceTag });

                var fakeDeviceDBService = new DelegationStation.Interfaces.Fakes.StubIDeviceDBService()
                {
                    GetDevicesByTagAsyncString = (tagId) => throw new Exception("Device lookup failed")
                };
                var fakeCorpIdDBService = new DelegationStation.Interfaces.Fakes.StubICorpIdDBService()
                {
                    GetCorpIDCounterAsync = () => Task.FromResult<CorpIDCounter?>(new CorpIDCounter(0))
                };

                Services.AddSingleton<IDeviceTagDBService>(fakeDeviceTagDBService);
                Services.AddSingleton<IDeviceDBService>(fakeDeviceDBService);
                Services.AddSingleton<ICorpIdDBService>(fakeCorpIdDBService);
                ConfigureSettings(defaultId);

                // Act
                var cut = Render<SystemStatus>();

                // Assert
                Assert.IsTrue(cut.Markup.Contains("Unable to retrieve device count"),
                    $"A failed device count should be shown per tag.\nActual:\n{cut.Markup}");
                Assert.IsTrue(cut.Markup.Contains("N/A"), "Utilization should be N/A when the device count fails.");
            }
        }

        [TestMethod]
        public void TagsTableShouldNotRenderWhenNotAuthorized()
        {
            using (ShimsContext.Create())
            {
                // Arrange
                Guid defaultId = Guid.NewGuid();
                var authContext = this.AddAuthorization();
                authContext.SetNotAuthorized();

                var fakeDeviceTagDBService = CreateTagService(new List<DeviceTag>());
                var fakeDeviceDBService = new DelegationStation.Interfaces.Fakes.StubIDeviceDBService()
                {
                    GetDevicesByTagAsyncString = (tagId) => Task.FromResult(new List<Device>())
                };
                var fakeCorpIdDBService = new DelegationStation.Interfaces.Fakes.StubICorpIdDBService()
                {
                    GetCorpIDCounterAsync = () => Task.FromResult<CorpIDCounter?>(new CorpIDCounter(0))
                };

                Services.AddSingleton<IDeviceTagDBService>(fakeDeviceTagDBService);
                Services.AddSingleton<IDeviceDBService>(fakeDeviceDBService);
                Services.AddSingleton<ICorpIdDBService>(fakeCorpIdDBService);
                ConfigureSettings(defaultId);

                // Act
                var cut = Render<SystemStatus>();

                // Assert
                Assert.IsTrue(cut.Markup.Contains("Not Authorized"),
                    $"An unauthorized user should see the not authorized message.\nActual:\n{cut.Markup}");
                Assert.IsFalse(cut.Markup.Contains("Number of Devices"),
                    "The tags table should not render for an unauthorized user.");
            }
        }
    }
}
