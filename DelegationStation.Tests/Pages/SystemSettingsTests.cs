using Microsoft.Extensions.DependencyInjection;
using Microsoft.QualityTools.Testing.Fakes;
using Microsoft.Extensions.Configuration;
using DelegationStation.Interfaces;
using SettingsPage = DelegationStation.Pages.SystemSettings;
using SettingsModel = DelegationStationShared.Models.SystemSettings;

namespace DelegationStation.Tests.Pages
{
    [TestClass]
    public class SystemSettingsTests : BunitTestContext
    {
        private static IConfiguration CreateConfiguration(Guid defaultId)
        {
            var myConfiguration = new Dictionary<string, string?>
            {
                {"DefaultAdminGroupObjectId", defaultId.ToString()}
            };

            return new ConfigurationBuilder()
                .AddInMemoryCollection(myConfiguration)
                .Build();
        }

        private static SettingsModel CreateSettings()
        {
            return new SettingsModel
            {
                MaxCorpIdsAllowed = 5000,
                CorpIdWarningThresholdPercent = 80,
                MaxCorpIdRetries = 7,
                AddNewDeviceBatchSize = 200,
                ReconcileSyncBatchSize = 100,
                ConfirmSyncIntervalHours = 48,
                ExpireProcessedAfterDays = 30,
                ExpireUnprocessedAfterDays = 15
            };
        }

        private void SetupAdminAuthorization(Guid defaultId)
        {
            var authContext = this.AddAuthorization();
            authContext.SetAuthorized("TEST USER");
            authContext.SetClaims(new System.Security.Claims.Claim("name", "TEST USER"));
            authContext.SetClaims(new System.Security.Claims.Claim("http://schemas.microsoft.com/ws/2008/06/identity/claims/role", defaultId.ToString()));
            authContext.SetPolicies("DelegationStationAdmin");
        }

        [TestMethod]
        public void SystemSettingsShouldRenderLoadedValues()
        {
            using (ShimsContext.Create())
            {
                // Arrange
                Guid defaultId = Guid.NewGuid();
                SetupAdminAuthorization(defaultId);

                SettingsModel settings = CreateSettings();
                var fakeSystemSettingsDBService = new DelegationStation.Interfaces.Fakes.StubISystemSettingsDBService()
                {
                    GetSystemSettingsAsync = () => Task.FromResult<SettingsModel?>(settings)
                };

                Services.AddSingleton<ISystemSettingsDBService>(fakeSystemSettingsDBService);
                Services.AddSingleton<IConfiguration>(CreateConfiguration(defaultId));

                // Act
                var cut = Render<SettingsPage>();

                // Assert
                Assert.IsTrue(cut.Markup.Contains("5000"), $"MaxCorpIdsAllowed should be rendered.\nActual:\n{cut.Markup}");
                Assert.IsTrue(cut.Markup.Contains("80"), "CorpIdWarningThresholdPercent should be rendered.");
                Assert.AreEqual("7", cut.Find("#MaxCorpIdRetries").GetAttribute("value"));
                Assert.AreEqual("200", cut.Find("#AddNewDeviceBatchSize").GetAttribute("value"));
                Assert.AreEqual("100", cut.Find("#ReconcileSyncBatchSize").GetAttribute("value"));
                Assert.AreEqual("48", cut.Find("#ConfirmSyncIntervalHours").GetAttribute("value"));
                Assert.IsTrue(cut.Markup.Contains("30"), "ExpireProcessedAfterDays should be rendered.");
                Assert.IsTrue(cut.Markup.Contains("15"), "ExpireUnprocessedAfterDays should be rendered.");
            }
        }

        [TestMethod]
        public void ExistingSettingsWithoutNewFieldsShouldDisplayInitialValues()
        {
            using (ShimsContext.Create())
            {
                Guid defaultId = Guid.NewGuid();
                SetupAdminAuthorization(defaultId);
                var legacySettings = Newtonsoft.Json.JsonConvert.DeserializeObject<SettingsModel>(
                    "{\"MaxCorpIdsAllowed\":5000,\"CorpIdWarningThresholdPercent\":80," +
                    "\"ExpireProcessedAfterDays\":30,\"ExpireUnprocessedAfterDays\":15}");
                Services.AddSingleton<ISystemSettingsDBService>(
                    new DelegationStation.Interfaces.Fakes.StubISystemSettingsDBService
                    {
                        GetSystemSettingsAsync = () => Task.FromResult(legacySettings)
                    });
                Services.AddSingleton<IConfiguration>(CreateConfiguration(defaultId));

                var cut = Render<SettingsPage>();

                Assert.AreEqual("10", cut.Find("#MaxCorpIdRetries").GetAttribute("value"));
                Assert.AreEqual("5000", cut.Find("#AddNewDeviceBatchSize").GetAttribute("value"));
                Assert.AreEqual("1000", cut.Find("#ReconcileSyncBatchSize").GetAttribute("value"));
                Assert.AreEqual("24", cut.Find("#ConfirmSyncIntervalHours").GetAttribute("value"));
            }
        }

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void MissingOrFailedSettingsLoadShouldShowErrorAndNotAllowCreation(bool loadFails)
        {
            using (ShimsContext.Create())
            {
                Guid defaultId = Guid.NewGuid();
                SetupAdminAuthorization(defaultId);

                bool saveCalled = false;
                var fakeSystemSettingsDBService = new DelegationStation.Interfaces.Fakes.StubISystemSettingsDBService()
                {
                    GetSystemSettingsAsync = () => loadFails
                        ? Task.FromException<SettingsModel?>(new InvalidOperationException("Database unavailable."))
                        : Task.FromResult<SettingsModel?>(null),
                    AddOrUpdateSystemSettingsAsyncSystemSettings = (s) =>
                    {
                        saveCalled = true;
                        return Task.FromResult(s);
                    }
                };

                Services.AddSingleton<ISystemSettingsDBService>(fakeSystemSettingsDBService);
                Services.AddSingleton<IConfiguration>(CreateConfiguration(defaultId));

                var cut = Render<SettingsPage>();

                var error = cut.Find(".alert-danger[role='alert']");
                Assert.IsTrue(error.TextContent.Contains(loadFails
                    ? "Error retrieving system settings."
                    : "System settings have not been created."));
                Assert.AreEqual(0, cut.FindAll("form").Count, "No form should be available without loaded settings.");
                Assert.AreEqual(0, cut.FindAll("input, button").Count, "Users should not be able to enter or save new settings.");
                Assert.IsFalse(saveCalled, "Missing or failed settings retrieval must not create settings.");
            }
        }

        [TestMethod]
        public void SettingsShouldNotBeEditableUntilLoaded()
        {
            using (ShimsContext.Create())
            {
                Guid defaultId = Guid.NewGuid();
                SetupAdminAuthorization(defaultId);

                var pendingSettings = new TaskCompletionSource<SettingsModel?>();
                var fakeSystemSettingsDBService = new DelegationStation.Interfaces.Fakes.StubISystemSettingsDBService()
                {
                    GetSystemSettingsAsync = () => pendingSettings.Task
                };

                Services.AddSingleton<ISystemSettingsDBService>(fakeSystemSettingsDBService);
                Services.AddSingleton<IConfiguration>(CreateConfiguration(defaultId));

                var cut = Render<SettingsPage>();

                Assert.AreEqual(0, cut.FindAll("form").Count, "The form must not be shown before existing settings are loaded.");

                pendingSettings.SetResult(CreateSettings());
                cut.WaitForAssertion(() =>
                    Assert.AreEqual("5000", cut.Find("#MaxCorpIdsAllowed").GetAttribute("value")));
            }
        }

        [TestMethod]
        public void UnauthorizedShouldNotRenderSettings()
        {
            using (ShimsContext.Create())
            {
                // Arrange
                Guid defaultId = Guid.NewGuid();
                var authContext = this.AddAuthorization();
                authContext.SetAuthorized("TEST USER");
                authContext.SetClaims(new System.Security.Claims.Claim("name", "TEST USER"));

                var fakeSystemSettingsDBService = new DelegationStation.Interfaces.Fakes.StubISystemSettingsDBService()
                {
                    GetSystemSettingsAsync = () => Task.FromResult<SettingsModel?>(CreateSettings())
                };

                Services.AddSingleton<ISystemSettingsDBService>(fakeSystemSettingsDBService);
                Services.AddSingleton<IConfiguration>(CreateConfiguration(defaultId));

                // Act
                var cut = Render<SettingsPage>();

                // Assert
                Assert.IsTrue(cut.Markup.Contains("You are not authorized to view this page."),
                    $"Non-admin users should see the not authorized message.\nActual:\n{cut.Markup}");
            }
        }

        [TestMethod]
        public void SaveShouldPersistSettings()
        {
            using (ShimsContext.Create())
            {
                // Arrange
                Guid defaultId = Guid.NewGuid();
                SetupAdminAuthorization(defaultId);

                SettingsModel? savedSettings = null;
                var fakeSystemSettingsDBService = new DelegationStation.Interfaces.Fakes.StubISystemSettingsDBService()
                {
                    GetSystemSettingsAsync = () => Task.FromResult<SettingsModel?>(CreateSettings()),
                    AddOrUpdateSystemSettingsAsyncSystemSettings = (s) =>
                    {
                        savedSettings = s;
                        return Task.FromResult(s);
                    }
                };

                Services.AddSingleton<ISystemSettingsDBService>(fakeSystemSettingsDBService);
                Services.AddSingleton<IConfiguration>(CreateConfiguration(defaultId));

                var cut = Render<SettingsPage>();

                // Act
                cut.Find("#MaxCorpIdRetries").Change("4");
                cut.Find("#AddNewDeviceBatchSize").Change("300");
                cut.Find("#ReconcileSyncBatchSize").Change("150");
                cut.Find("#ConfirmSyncIntervalHours").Change("0");
                cut.Find("button.btn-success").Click();

                // Assert
                Assert.IsNotNull(savedSettings, "Save should call the DB service to persist settings.");
                Assert.AreEqual(5000, savedSettings!.MaxCorpIdsAllowed, "Persisted MaxCorpIdsAllowed should match the form value.");
                Assert.AreEqual(4, savedSettings.MaxCorpIdRetries);
                Assert.AreEqual(300, savedSettings.AddNewDeviceBatchSize);
                Assert.AreEqual(150, savedSettings.ReconcileSyncBatchSize);
                Assert.AreEqual(0, savedSettings.ConfirmSyncIntervalHours);
                Assert.IsTrue(cut.Markup.Contains("System settings saved."),
                    $"A success message should be shown after saving.\nActual:\n{cut.Markup}");
            }
        }

        [DataTestMethod]
        [DataRow("#MaxCorpIdsAllowed", "abc", "Enter a positive whole number.")]
        [DataRow("#MaxCorpIdsAllowed", "2147483648", "Enter a positive whole number no greater than 2147483647.")]
        [DataRow("#CorpIdWarningThresholdPercent", "101", "Enter a whole number between 1 and 100.")]
        [DataRow("#CorpIdWarningThresholdPercent", "99999999999999999999", "Enter a whole number between 1 and 100.")]
        [DataRow("#MaxCorpIdRetries", "0", "Enter a positive whole number.")]
        [DataRow("#MaxCorpIdRetries", "abc", "Enter a positive whole number.")]
        [DataRow("#MaxCorpIdRetries", "2147483648", "Enter a positive whole number no greater than 2147483647.")]
        [DataRow("#AddNewDeviceBatchSize", "0", "Enter a positive whole number.")]
        [DataRow("#AddNewDeviceBatchSize", "2147483648", "Enter a positive whole number no greater than 2147483647.")]
        [DataRow("#ReconcileSyncBatchSize", "-1", "Enter a positive whole number.")]
        [DataRow("#ReconcileSyncBatchSize", "abc", "Enter a positive whole number.")]
        [DataRow("#ReconcileSyncBatchSize", "2147483648", "Enter a positive whole number no greater than 2147483647.")]
        [DataRow("#ConfirmSyncIntervalHours", "-1", "Enter a non-negative whole number.")]
        [DataRow("#ConfirmSyncIntervalHours", "1.5", "Enter a non-negative whole number.")]
        [DataRow("#ConfirmSyncIntervalHours", "", "Enter a non-negative whole number.")]
        [DataRow("#ConfirmSyncIntervalHours", "2147483648", "Enter a non-negative whole number no greater than 2147483647.")]
        public void InvalidInputShouldShowValidationErrorAndNotSave(string field, string value, string error)
        {
            using (ShimsContext.Create())
            {
                // Arrange
                Guid defaultId = Guid.NewGuid();
                SetupAdminAuthorization(defaultId);

                bool saveCalled = false;
                var fakeSystemSettingsDBService = new DelegationStation.Interfaces.Fakes.StubISystemSettingsDBService()
                {
                    GetSystemSettingsAsync = () => Task.FromResult<SettingsModel?>(CreateSettings()),
                    AddOrUpdateSystemSettingsAsyncSystemSettings = (s) =>
                    {
                        saveCalled = true;
                        return Task.FromResult(s);
                    }
                };

                Services.AddSingleton<ISystemSettingsDBService>(fakeSystemSettingsDBService);
                Services.AddSingleton<IConfiguration>(CreateConfiguration(defaultId));

                var cut = Render<SettingsPage>();

                // Act
                cut.Find(field).Change(value);
                cut.Find("button.btn-success").Click();

                // Assert
                Assert.IsTrue(cut.Markup.Contains(error),
                    $"A validation error should be shown for non-integer input.\nActual:\n{cut.Markup}");
                Assert.IsFalse(saveCalled, "Save should not be called when a field is invalid.");
            }
        }
    }
}
