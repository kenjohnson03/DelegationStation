using Microsoft.Extensions.DependencyInjection;
using Microsoft.QualityTools.Testing.Fakes;
using Microsoft.Extensions.Configuration;
using DelegationStation.Interfaces;
using SettingsPage = DelegationStation.Pages.SystemSettings;
using SettingsModel = DelegationStationShared.Models.SystemSettings;
using Microsoft.Extensions.Logging;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using DelegationStation.Services;

namespace DelegationStation.Tests.Pages
{
    [TestClass]
    public class SystemSettingsTests : BunitTestContext
    {
        private sealed class RecordingLogger : ILogger<SettingsPage>
        {
            public List<(LogLevel Level, string Message)> Logs { get; } = new();
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
                Exception? exception, Func<TState, Exception?, string> formatter)
                => Logs.Add((logLevel, formatter(state, exception)));
        }

        private sealed class UnavailableCosmosClient(System.Net.HttpStatusCode statusCode) : CosmosClient
        {
            public int ProvisioningCalls { get; private set; }
            protected override void Dispose(bool disposing) { }
            public override Container GetContainer(string databaseId, string containerId) => new UnavailableContainer(statusCode);
            public override Task<DatabaseResponse> CreateDatabaseIfNotExistsAsync(
                string id, int? throughput = null, RequestOptions requestOptions = null,
                CancellationToken cancellationToken = default)
            {
                ProvisioningCalls++;
                return Task.FromException<DatabaseResponse>(new InvalidOperationException("Provisioning must not run."));
            }
        }

        private sealed class UnavailableContainer(System.Net.HttpStatusCode statusCode) : StubContainer
        {
            public override Task<ItemResponse<T>> ReadItemAsync<T>(string id, PartitionKey partitionKey,
                ItemRequestOptions requestOptions = null, CancellationToken cancellationToken = default)
                => Task.FromException<ItemResponse<T>>(new CosmosException(
                    "Database or container unavailable.", statusCode, 0, "test", 0));
        }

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
            authContext.SetClaims(
                new System.Security.Claims.Claim("name", "TEST USER"),
                new System.Security.Claims.Claim("http://schemas.microsoft.com/ws/2008/06/identity/claims/role", defaultId.ToString()),
                new System.Security.Claims.Claim("http://schemas.microsoft.com/identity/claims/objectidentifier", defaultId.ToString()));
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

        [DataTestMethod]
        [DataRow(System.Net.HttpStatusCode.NotFound, "System settings have not been created.")]
        [DataRow(System.Net.HttpStatusCode.ServiceUnavailable, "Error retrieving system settings.")]
        public void MissingOrUnavailableCosmosResourcesShouldShowErrorWithoutProvisioning(
            System.Net.HttpStatusCode statusCode, string expectedMessage)
        {
            using (ShimsContext.Create())
            {
                var userId = Guid.NewGuid();
                SetupAdminAuthorization(userId);
                using var client = new UnavailableCosmosClient(statusCode);
                var service = new SystemSettingsDBService(client, "test-db", "test-container",
                    NullLogger<SystemSettingsDBService>.Instance);
                Services.AddSingleton<ISystemSettingsDBService>(service);
                Services.AddSingleton<IConfiguration>(CreateConfiguration(userId));
                var cut = Render<SettingsPage>();

                cut.WaitForAssertion(() =>
                {
                    Assert.IsTrue(cut.Find(".alert-danger[role='alert']").TextContent
                        .Contains(expectedMessage));
                    Assert.AreEqual(0, cut.FindAll("form, input, button").Count);
                    Assert.AreEqual(0, client.ProvisioningCalls);
                });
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
        [DataRow("MaxCorpIdsAllowed", 5000, 6000)]
        [DataRow("CorpIdWarningThresholdPercent", 80, 90)]
        [DataRow("MaxCorpIdRetries", 7, 8)]
        [DataRow("AddNewDeviceBatchSize", 200, 300)]
        [DataRow("ReconcileSyncBatchSize", 100, 150)]
        [DataRow("ConfirmSyncIntervalHours", 48, 0)]
        [DataRow("ExpireProcessedAfterDays", 30, 60)]
        [DataRow("ExpireUnprocessedAfterDays", 15, 20)]
        public void SaveShouldLogChangedSettingsAndUser(string settingName, int oldValue, int newValue)
        {
            using (ShimsContext.Create())
            {
                var userId = Guid.NewGuid();
                SetupAdminAuthorization(userId);
                var logger = new RecordingLogger();
                Services.AddSingleton<ILogger<SettingsPage>>(logger);
                Services.AddSingleton<IConfiguration>(CreateConfiguration(userId));
                Services.AddSingleton<ISystemSettingsDBService>(
                    new DelegationStation.Interfaces.Fakes.StubISystemSettingsDBService
                    {
                        GetSystemSettingsAsync = () => Task.FromResult<SettingsModel?>(CreateSettings()),
                        AddOrUpdateSystemSettingsAsyncSystemSettings = settings => Task.FromResult(settings)
                    });
                var cut = Render<SettingsPage>();

                cut.Find($"#{settingName}").Change(newValue.ToString());
                cut.Find("#MaxCorpIdRetries").Change(settingName == "MaxCorpIdRetries" ? newValue.ToString() : "9");
                cut.Find("button.btn-success").Click();

                var audit = logger.Logs.Single(log => log.Message.StartsWith("System settings changed:"));
                Assert.AreEqual(LogLevel.Information, audit.Level);
                Assert.IsTrue(audit.Message.Contains($"{settingName}: {oldValue} -> {newValue}"));
                if (settingName != "MaxCorpIdRetries")
                {
                    Assert.IsTrue(audit.Message.Contains("MaxCorpIdRetries: 7 -> 9"));
                }
                Assert.IsTrue(audit.Message.Contains($"User: TEST USER {userId}"));
                Assert.IsFalse(audit.Message.Contains("ModifiedDT"));
                Assert.IsFalse(audit.Message.Contains("CreatedDT"));

                cut.Find("button.btn-success").Click();
                Assert.AreEqual(1, logger.Logs.Count(log => log.Message.StartsWith("System settings changed:")),
                    "Saving unchanged settings must not log another change.");
            }
        }

        [TestMethod]
        public void FailedSaveShouldNotLogChangesAndRetryShouldUseLastSavedValues()
        {
            using (ShimsContext.Create())
            {
                var userId = Guid.NewGuid();
                SetupAdminAuthorization(userId);
                var logger = new RecordingLogger();
                var original = CreateSettings();
                bool failSave = true;
                Services.AddSingleton<ILogger<SettingsPage>>(logger);
                Services.AddSingleton<IConfiguration>(CreateConfiguration(userId));
                Services.AddSingleton<ISystemSettingsDBService>(
                    new DelegationStation.Interfaces.Fakes.StubISystemSettingsDBService
                    {
                        GetSystemSettingsAsync = () => Task.FromResult<SettingsModel?>(original),
                        AddOrUpdateSystemSettingsAsyncSystemSettings = settings => failSave
                            ? Task.FromException<SettingsModel>(new InvalidOperationException("Database unavailable."))
                            : Task.FromResult(settings)
                    });
                var cut = Render<SettingsPage>();
                cut.Find("#MaxCorpIdRetries").Change("9");
                cut.Find("button.btn-success").Click();

                Assert.IsTrue(cut.Markup.Contains("Error saving system settings."));
                Assert.IsFalse(logger.Logs.Any(log => log.Message.StartsWith("System settings changed:")));
                Assert.AreEqual(7, original.MaxCorpIdRetries);

                failSave = false;
                cut.Find("button.btn-success").Click();

                var audit = logger.Logs.Single(log => log.Message.StartsWith("System settings changed:"));
                Assert.IsTrue(audit.Message.Contains("MaxCorpIdRetries: 7 -> 9"));
            }
        }

        [TestMethod]
        public void StaleSaveShouldShowReloadMessageAndKeepEditsWithoutLoggingSuccess()
        {
            using (ShimsContext.Create())
            {
                var userId = Guid.NewGuid();
                SetupAdminAuthorization(userId);
                var logger = new RecordingLogger();
                var original = CreateSettings();
                original.ETag = "loaded-version";
                Services.AddSingleton<ILogger<SettingsPage>>(logger);
                Services.AddSingleton<IConfiguration>(CreateConfiguration(userId));
                Services.AddSingleton<ISystemSettingsDBService>(
                    new DelegationStation.Interfaces.Fakes.StubISystemSettingsDBService
                    {
                        GetSystemSettingsAsync = () => Task.FromResult<SettingsModel?>(original),
                        AddOrUpdateSystemSettingsAsyncSystemSettings = settings =>
                        {
                            Assert.AreEqual("loaded-version", settings.ETag);
                            return Task.FromException<SettingsModel>(new CosmosException(
                                "Stale settings", System.Net.HttpStatusCode.PreconditionFailed, 0, "test", 0));
                        }
                    });
                var cut = Render<SettingsPage>();
                cut.Find("#MaxCorpIdRetries").Change("9");

                cut.Find("button.btn-success").Click();

                Assert.IsTrue(cut.Find(".alert-danger[role='alert']").TextContent
                    .Contains("changed by another administrator. Reload the page"));
                Assert.AreEqual("9", cut.Find("#MaxCorpIdRetries").GetAttribute("value"));
                Assert.AreEqual(7, original.MaxCorpIdRetries);
                Assert.IsFalse(logger.Logs.Any(log => log.Message.StartsWith("System settings changed:")));
                Assert.IsFalse(cut.Markup.Contains("System settings saved."));
                Assert.IsTrue(logger.Logs.Any(log => log.Level == LogLevel.Warning &&
                    log.Message.Contains(userId.ToString())));
            }
        }

        [TestMethod]
        public void SuccessfulSaveShouldUseReturnedETagForNextSave()
        {
            using (ShimsContext.Create())
            {
                var userId = Guid.NewGuid();
                SetupAdminAuthorization(userId);
                var original = CreateSettings();
                original.ETag = "first-version";
                var submittedETags = new List<string>();
                Services.AddSingleton<IConfiguration>(CreateConfiguration(userId));
                Services.AddSingleton<ISystemSettingsDBService>(
                    new DelegationStation.Interfaces.Fakes.StubISystemSettingsDBService
                    {
                        GetSystemSettingsAsync = () => Task.FromResult<SettingsModel?>(original),
                        AddOrUpdateSystemSettingsAsyncSystemSettings = settings =>
                        {
                            submittedETags.Add(settings.ETag);
                            settings.ETag = "second-version";
                            return Task.FromResult(settings);
                        }
                    });
                var cut = Render<SettingsPage>();

                cut.Find("#MaxCorpIdRetries").Change("9");
                cut.Find("button.btn-success").Click();
                cut.Find("#MaxCorpIdRetries").Change("10");
                cut.Find("button.btn-success").Click();

                CollectionAssert.AreEqual(new[] { "first-version", "second-version" }, submittedETags);
            }
        }

        [TestMethod]
        public void CancelShouldNotLogChangesOrAlterSavedValues()
        {
            using (ShimsContext.Create())
            {
                var userId = Guid.NewGuid();
                SetupAdminAuthorization(userId);
                var logger = new RecordingLogger();
                Services.AddSingleton<ILogger<SettingsPage>>(logger);
                Services.AddSingleton<IConfiguration>(CreateConfiguration(userId));
                Services.AddSingleton<ISystemSettingsDBService>(
                    new DelegationStation.Interfaces.Fakes.StubISystemSettingsDBService
                    {
                        GetSystemSettingsAsync = () => Task.FromResult<SettingsModel?>(CreateSettings()),
                        AddOrUpdateSystemSettingsAsyncSystemSettings = settings => Task.FromResult(settings)
                    });
                var cut = Render<SettingsPage>();

                cut.Find("#MaxCorpIdRetries").Change("9");
                cut.Find("button.btn-secondary").Click();
                cut.Find("button.btn-success").Click();

                Assert.AreEqual("7", cut.Find("#MaxCorpIdRetries").GetAttribute("value"));
                Assert.IsFalse(logger.Logs.Any(log => log.Message.StartsWith("System settings changed:")));
            }
        }

        [DataTestMethod]
        [DataRow("#MaxCorpIdsAllowed", "abc", "Enter a positive whole number.")]
        [DataRow("#CorpIdWarningThresholdPercent", "101", "Enter a whole number between 1 and 100.")]
        [DataRow("#CorpIdWarningThresholdPercent", "99999999999999999999", "Enter a whole number between 1 and 100.")]
        [DataRow("#MaxCorpIdRetries", "0", "Enter a positive whole number.")]
        [DataRow("#MaxCorpIdRetries", "abc", "Enter a positive whole number.")]
        [DataRow("#AddNewDeviceBatchSize", "0", "Enter a positive whole number.")]
        [DataRow("#ReconcileSyncBatchSize", "-1", "Enter a positive whole number.")]
        [DataRow("#ReconcileSyncBatchSize", "abc", "Enter a positive whole number.")]
        [DataRow("#ConfirmSyncIntervalHours", "-1", "Enter a non-negative whole number.")]
        [DataRow("#ConfirmSyncIntervalHours", "1.5", "Enter a non-negative whole number.")]
        [DataRow("#ConfirmSyncIntervalHours", "", "Enter a non-negative whole number.")]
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

        [DataTestMethod]
        [DataRow("#MaxCorpIdsAllowed")]
        [DataRow("#MaxCorpIdRetries")]
        [DataRow("#AddNewDeviceBatchSize")]
        [DataRow("#ReconcileSyncBatchSize")]
        [DataRow("#ConfirmSyncIntervalHours")]
        [DataRow("#ExpireProcessedAfterDays")]
        [DataRow("#ExpireUnprocessedAfterDays")]
        public void InputExceedingIntMaxValueShouldShowValidationErrorAndNotSave(string field)
        {
            string value = ((long)int.MaxValue + 1).ToString();
            string numberType = field == "#ConfirmSyncIntervalHours" ? "non-negative" : "positive";
            string error = $"Enter a {numberType} whole number no greater than {int.MaxValue}.";

            InvalidInputShouldShowValidationErrorAndNotSave(field, value, error);
        }
    }
}
