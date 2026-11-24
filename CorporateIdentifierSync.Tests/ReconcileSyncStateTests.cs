using CorporateIdentifierSync.Enums;
using CorporateIdentifierSync.Interfaces;
using DelegationStationShared.Models;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Microsoft.Graph.Beta.Models;
using System.Reflection;
using Xunit;
using Device = DelegationStationShared.Models.Device;
using DeviceTag = DelegationStationShared.Models.DeviceTag;

namespace CorporateIdentifierSync.Tests.ReconcileSyncStateTests
{
    [Collection("EnvVarTests")]
    public class ReconcileSyncStateTests
    {
        // -----------------------------------------------------------------------
        // Inner helpers
        // -----------------------------------------------------------------------

        /// <summary>Captures every log call so tests can assert on log output.</summary>
        private sealed class CapturingLogger : ILogger
        {
            public List<(LogLevel Level, string Message)> Logs { get; } = [];

            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => NullScope.Instance;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
                => Logs.Add((logLevel, formatter(state, exception)));

            private sealed class NullScope : IDisposable
            {
                public static readonly NullScope Instance = new();
                public void Dispose() { }
            }
        }

        /// <summary>Returns a <see cref="CapturingLogger"/> for every category.</summary>
        private sealed class CapturingLoggerFactory : ILoggerFactory
        {
            public CapturingLogger Logger { get; } = new();
            public bool CreateLoggerCalled { get; private set; }

            public void AddProvider(ILoggerProvider provider) { }

            public ILogger CreateLogger(string categoryName)
            {
                CreateLoggerCalled = true;
                return Logger;
            }

            public void Dispose() { }
        }

        /// <summary>Minimal <see cref="IAsyncDisposable"/> used as a lock handle.</summary>
        private sealed class AsyncDisposableHandle : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        /// <summary>Stub for <see cref="IFunctionSingletonLock"/> that either acquires or rejects the lock.</summary>
        private sealed class StubSingletonLock : IFunctionSingletonLock
        {
            private readonly bool _acquireLock;

            public StubSingletonLock(bool acquireLock) => _acquireLock = acquireLock;

            public Task<IAsyncDisposable?> TryAcquireAsync(
                string lockName,
                CancellationToken cancellationToken = default)
                => Task.FromResult<IAsyncDisposable?>(_acquireLock ? new AsyncDisposableHandle() : null);
        }

        /// <summary>
        /// Configurable stub for <see cref="ICosmosDbService"/>.
        /// Methods needed by the paths under test return configurable values;
        /// all unused methods throw <see cref="NotImplementedException"/>.
        /// </summary>
        private sealed class StubCosmosDbService : ICosmosDbService
        {
            public SystemSettings Settings { get; set; } = new()
                { MaxCorpIdsAllowed = 5000, CorpIdWarningThresholdPercent = 90 };
            public int SettingsReadCount { get; private set; }
            public Exception? SettingsException { get; set; }
            public int NonSyncingTagsReadCount { get; private set; }

            public Task<int> GetMaxCorpIdsAllowedAsync() => throw new NotImplementedException();

            public Task<SystemSettings> GetSystemSettingsAsync()
            {
                SettingsReadCount++;
                if (SettingsException is not null)
                {
                    throw SettingsException;
                }
                return Task.FromResult(Settings);
            }

            public List<string> NonSyncingTagsToReturn { get; set; } = [];
            public List<Device> SyncedDevicesInTagsToReturn { get; set; } = [];
            public Func<List<string>, int, Task<List<Device>>>? OnGetSyncedDevicesInTags { get; set; }
            public List<string> SyncingTagsToReturn { get; set; } = [];
            public CorpIDCounter CounterToReturn { get; set; } = new CorpIDCounter(0);

            public Task<List<string>> GetNonSyncingDeviceTags()
            {
                NonSyncingTagsReadCount++;
                return Task.FromResult(NonSyncingTagsToReturn);
            }

            public Task<List<Device>> GetSyncedDevicesInTags(List<string> tagIds, int batchSize)
                => OnGetSyncedDevicesInTags?.Invoke(tagIds, batchSize) ?? Task.FromResult(SyncedDevicesInTagsToReturn);

            public Task<List<string>> GetSyncingDeviceTags()
                => Task.FromResult(SyncingTagsToReturn);

            public Task<CorpIDCounter> GetCorpIDCounter()
                => Task.FromResult(CounterToReturn);

            public Task<bool> TrySetCorpIDCounter(CorpIDCounter counter, string etag)
                => Task.FromResult(true);

            public Task<List<Device>> GetAddedDevices(int batchSize) => throw new NotImplementedException();
            public Task<List<Device>> GetAddedDevicesNotSyncing(List<string> tagIds, int batchSize) => throw new NotImplementedException();
            public Task<List<Device>> GetAddedDevicesToSync(List<string> tagIds, int batchSize) => throw new NotImplementedException();
            public Task<List<Device>> GetDevicesMarkedForDeletion() => throw new NotImplementedException();
            public Task UpdateDevice(Device device) => throw new NotImplementedException();
            public Task DeleteDevice(Device device) => throw new NotImplementedException();
            public Task<Device?> GetDevice(Guid id, string partitionKey) => throw new NotImplementedException();
            public Task<List<Device>> GetDevicesSyncedBefore(DateTime date) => throw new NotImplementedException();
            public Task<List<Device>> GetSyncedDevicesSyncedBefore(DateTime date) => throw new NotImplementedException();
            public Task<DeviceTag> GetDeviceTag(string id) => throw new NotImplementedException();
            public Task<List<Device>> GetNotSyncingDevicesInTags(List<string> tagsWithSyncEnabled, int batchSize) => throw new NotImplementedException();
            public Task<int> GetSyncedDeviceCountAsync() => throw new NotImplementedException();
        }

        /// <summary>Stub for <see cref="IGraphBetaService"/> — not called by the methods under test.</summary>
        private sealed class StubGraphBetaService : IGraphBetaService
        {
            public Task<ImportedDeviceIdentity> AddCorporateIdentifier(
                ImportedDeviceIdentityType type, string identifier)
                => throw new NotImplementedException();

            public Task<DeleteCorpIdResult> DeleteCorporateIdentifier(string identifierID)
                => throw new NotImplementedException();

            public Task<bool> CorporateIdentifierExists(string identiferID)
                => throw new NotImplementedException();

            public Task<int> GetCorporateDeviceIdentifierCountAsync()
                => throw new NotImplementedException();
        }

        /// <summary>
        /// Saves and restores a set of environment variables for test isolation.
        /// </summary>
        private sealed class EnvVarScope : IDisposable
        {
            private readonly Dictionary<string, string?> _saved = [];

            public void Set(string name, string? value)
            {
                if (!_saved.ContainsKey(name))
                {
                    _saved[name] = Environment.GetEnvironmentVariable(name);
                }

                Environment.SetEnvironmentVariable(name, value);
            }

            public void Dispose()
            {
                foreach (KeyValuePair<string, string?> entry in _saved)
                {
                    Environment.SetEnvironmentVariable(entry.Key, entry.Value);
                }
            }
        }

        // -----------------------------------------------------------------------
        // Factory helpers
        // -----------------------------------------------------------------------

        private static ReconcileSyncState CreateSut(
            CapturingLoggerFactory loggerFactory,
            StubCosmosDbService? db = null,
            bool acquireLock = true)
        {
            db ??= new StubCosmosDbService();
            return new ReconcileSyncState(
                loggerFactory,
                db,
                new StubGraphBetaService(),
                new StubSingletonLock(acquireLock));
        }

        private static TimerInfo MakeTimerInfo(bool withScheduleStatus)
        {
            var timer = new TimerInfo();
            if (withScheduleStatus)
            {
                timer.ScheduleStatus = new ScheduleStatus
                {
                    Next = DateTime.UtcNow.AddHours(1),
                };
            }

            return timer;
        }

        // -----------------------------------------------------------------------
        // Reflection helpers
        // -----------------------------------------------------------------------

        private static bool GetIsCorpIDSyncEnabled(ReconcileSyncState sut)
        {
            var field = typeof(ReconcileSyncState)
                .GetField("_IsCorpIDSyncEnabled", BindingFlags.NonPublic | BindingFlags.Instance);
            return (bool)field!.GetValue(sut)!;
        }

        private static int GetMaxCorpIDsAllowed(ReconcileSyncState sut)
        {
            var field = typeof(ReconcileSyncState)
                .GetField("_MaxCorpIDsAllowed", BindingFlags.NonPublic | BindingFlags.Instance);
            return (int)field!.GetValue(sut)!;
        }


        #region GetEnvironmentVariableTests
        // -----------------------------------------------------------------------
        // GetEnvironmentVariables – EnableCorpIDSync
        // -----------------------------------------------------------------------

        /// <summary>
        /// Verifies that GetEnvironmentVariables sets _IsCorpIDSyncEnabled to the expected value.
        /// Invalid or missing inputs default to false; valid boolean strings are parsed correctly.
        /// </summary>
        [Theory]
        [InlineData(null, false)]           // not set → default false
        [InlineData("not-a-bool", false)]   // unparseable → default false
        [InlineData("true", true)]          // valid → true
        [InlineData("false", false)]        // valid → false
        public void GetEnvironmentVariables_SetsIsCorpIDSyncEnabledFromEnvVar(string? envVarValue, bool expected)
        {
            using var env = new EnvVarScope();
            env.Set("EnableCorpIDSync", envVarValue);
            env.Set("ReconcileSyncBatchSize", "100");
            env.Set("MAX_CORPIDS_ALLOWED", "5000");

            var loggerFactory = new CapturingLoggerFactory();
            ReconcileSyncState sut = CreateSut(loggerFactory);

            sut.GetEnvironmentVariables();

            Assert.Equal(expected, GetIsCorpIDSyncEnabled(sut));
        }

        [Fact]
        public async Task Run_WhenBatchSizeChanges_UsesLatestDatabaseBatchSize()
        {
            using var env = new EnvVarScope();
            env.Set("EnableCorpIDSync", "true");
            env.Set("ReconcileSyncBatchSize", "999");
            var loggerFactory = new CapturingLoggerFactory();
            var db = new StubCosmosDbService();
            var requestedBatchSizes = new List<int>();
            db.OnGetSyncedDevicesInTags = (_, batchSize) =>
            {
                requestedBatchSizes.Add(batchSize);
                return Task.FromResult(new List<Device>());
            };
            db.Settings.ReconcileSyncBatchSize = 100;
            var sut = CreateSut(loggerFactory, db);

            await sut.Run(new TimerInfo());
            db.Settings.ReconcileSyncBatchSize = 250;
            await sut.Run(new TimerInfo());

            Assert.Equal(new[] { 100, 250 }, requestedBatchSizes);
            Assert.Equal(2, db.SettingsReadCount);
        }

        [Fact]
        public async Task Run_WhenSettingsChange_RefreshesDatabaseCapacity()
        {
            using var env = new EnvVarScope();
            env.Set("EnableCorpIDSync", "true");
            env.Set("ReconcileSyncBatchSize", "100");
            env.Set("MAX_CORPIDS_ALLOWED", "99999");

            var loggerFactory = new CapturingLoggerFactory();
            var db = new StubCosmosDbService();
            ReconcileSyncState sut = CreateSut(loggerFactory, db);
            await sut.Run(new TimerInfo());
            Assert.Equal(5000, GetMaxCorpIDsAllowed(sut));
            db.Settings.MaxCorpIdsAllowed = 7000;
            await sut.Run(new TimerInfo());
            Assert.Equal(7000, GetMaxCorpIDsAllowed(sut));
            Assert.Equal(2, db.SettingsReadCount);
        }
        #endregion GetEnvironmentVariableTests

        [Theory]
        [InlineData(System.Net.HttpStatusCode.NotFound)]
        [InlineData(System.Net.HttpStatusCode.ServiceUnavailable)]
        public async Task Run_WhenSettingsCannotBeRead_LogsErrorAndDoesNotProcessDevices(System.Net.HttpStatusCode statusCode)
        {
            using var env = new EnvVarScope();
            env.Set("EnableCorpIDSync", "true");
            env.Set("ReconcileSyncBatchSize", "100");
            var loggerFactory = new CapturingLoggerFactory();
            var db = new StubCosmosDbService
            {
                SettingsException = new Microsoft.Azure.Cosmos.CosmosException(
                    "Settings read failed.", statusCode, 0, "test", 0)
            };
            var sut = CreateSut(loggerFactory, db);

            await sut.Run(new TimerInfo());

            Assert.Equal(0, db.NonSyncingTagsReadCount);
            Assert.Contains(loggerFactory.Logger.Logs, l => l.Level == LogLevel.Error &&
                l.Message.Contains("Failed to retrieve system settings. Exiting function."));
        }

        #region SingletonLockTests
        // -----------------------------------------------------------------------
        // Run tests
        // -----------------------------------------------------------------------

        /// <summary>
        /// Verifies that Run logs a warning and does not proceed when the singleton lock cannot be acquired.
        /// </summary>
        [Fact]
        public async Task Run_WhenLockNotAcquired_LogsWarningAndDoesNotProceed()
        {
            using var env = new EnvVarScope();
            env.Set("EnableCorpIDSync", "true");
            env.Set("ReconcileSyncBatchSize", "100");
            env.Set("MAX_CORPIDS_ALLOWED", "5000");

            var loggerFactory = new CapturingLoggerFactory();
            ReconcileSyncState sut = CreateSut(loggerFactory, acquireLock: false);
            TimerInfo timer = MakeTimerInfo(withScheduleStatus: false);

            await sut.Run(timer);

            Assert.Contains(
                loggerFactory.Logger.Logs,
                l => l.Level == LogLevel.Warning && l.Message.Contains("Another instance of ReconcileSyncState is already running"));

            // GetEnvironmentVariables should NOT have been called (no execution-start message)
            Assert.DoesNotContain(
                loggerFactory.Logger.Logs,
                l => l.Message.Contains("C# Timer trigger function executed at"));
        }
        #endregion SingletonLockTests

        #region EarlyExitTests
        /// <summary>
        /// Verifies that Run logs an informational message and does not call the database when sync is not enabled.
        /// </summary>
        [Fact]
        public async Task Run_WhenSyncNotEnabled_LogsInfoAndDoesNotCallDb()
        {
            using var env = new EnvVarScope();
            env.Set("EnableCorpIDSync", "false");
            env.Set("ReconcileSyncBatchSize", "100");
            env.Set("MAX_CORPIDS_ALLOWED", "5000");

            var db = new StubCosmosDbService();
            var loggerFactory = new CapturingLoggerFactory();
            ReconcileSyncState sut = CreateSut(loggerFactory, db);
            TimerInfo timer = MakeTimerInfo(withScheduleStatus: false);

            await sut.Run(timer);

            Assert.Contains(
                loggerFactory.Logger.Logs,
                l => l.Level == LogLevel.Information && l.Message.Contains("Syncing not enabled. No work to do."));

            // The completion message should NOT appear since we returned early
            Assert.DoesNotContain(
                loggerFactory.Logger.Logs,
                l => l.Message.Contains("ReconcileSyncState completed"));
        }
        #endregion EarlyExitTests

        /// <summary>
        /// Verifies that Run completes a full execution including both the non-syncing and syncing device sections when sync is enabled.
        /// </summary>
        [Fact]
        public async Task Run_WhenSyncEnabled_CompletesFullRunWithBothSections()
        {
            using var env = new EnvVarScope();
            env.Set("EnableCorpIDSync", "true");
            env.Set("ReconcileSyncBatchSize", "100");
            env.Set("MAX_CORPIDS_ALLOWED", "5000");

            var db = new StubCosmosDbService
            {
                NonSyncingTagsToReturn = [],
                SyncedDevicesInTagsToReturn = [],
                SyncingTagsToReturn = [],
            };

            var loggerFactory = new CapturingLoggerFactory();
            ReconcileSyncState sut = CreateSut(loggerFactory, db);
            TimerInfo timer = MakeTimerInfo(withScheduleStatus: false);

            await sut.Run(timer);

            Assert.Contains(
                loggerFactory.Logger.Logs,
                l => l.Level == LogLevel.Information && l.Message.Contains("Removed Corp IDs for"));

            Assert.Contains(
                loggerFactory.Logger.Logs,
                l => l.Level == LogLevel.Information && l.Message.Contains("Added Corp IDs for"));

            Assert.Contains(
                loggerFactory.Logger.Logs,
                l => l.Level == LogLevel.Information && l.Message.Contains("ReconcileSyncState completed"));
        }

    }
}
