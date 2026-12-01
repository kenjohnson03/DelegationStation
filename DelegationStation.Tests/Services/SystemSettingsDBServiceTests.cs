using System.Net;
using DelegationStation.Services;
using DelegationStationShared.Models;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Fakes;
using Microsoft.Extensions.Logging.Abstractions;

namespace DelegationStation.Tests.Services
{
    [TestClass]
    public class SystemSettingsDBServiceTests
    {
        [TestMethod]
        public async Task SaveShouldReplaceExistingDocumentWithLoadedETag()
        {
            var container = new RecordingContainer();
            var service = new SystemSettingsDBService(container, NullLogger<SystemSettingsDBService>.Instance);
            var settings = new SystemSettings { ETag = "loaded-version" };

            var saved = await service.AddOrUpdateSystemSettingsAsync(settings);

            Assert.AreEqual(settings.Id, container.ItemId);
            Assert.AreEqual(new PartitionKey(settings.PartitionKey), container.ItemPartitionKey);
            Assert.AreEqual("loaded-version", container.RequestOptions?.IfMatchEtag);
            Assert.AreEqual("saved-version", saved.ETag);
        }

        [TestMethod]
        public async Task StaleSaveShouldPropagateConflictWithoutRetrying()
        {
            var conflict = new CosmosException("Stale settings", HttpStatusCode.PreconditionFailed, 0, "test", 0);
            var container = new RecordingContainer { Exception = conflict };
            var service = new SystemSettingsDBService(container, NullLogger<SystemSettingsDBService>.Instance);

            var actual = await Assert.ThrowsExactlyAsync<CosmosException>(() =>
                service.AddOrUpdateSystemSettingsAsync(new SystemSettings { ETag = "stale-version" }));

            Assert.AreSame(conflict, actual);
            Assert.AreEqual(1, container.ReplaceCalls);
            Assert.AreEqual("stale-version", container.RequestOptions?.IfMatchEtag);
        }

        [TestMethod]
        public async Task SaveWithoutETagShouldNotWriteUnconditionally()
        {
            var container = new RecordingContainer();
            var service = new SystemSettingsDBService(container, NullLogger<SystemSettingsDBService>.Instance);

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                service.AddOrUpdateSystemSettingsAsync(new SystemSettings()));

            Assert.AreEqual(0, container.ReplaceCalls);
        }

        private sealed class RecordingContainer : StubContainer
        {
            public string? ItemId { get; private set; }
            public PartitionKey ItemPartitionKey { get; private set; }
            public ItemRequestOptions? RequestOptions { get; private set; }
            public int ReplaceCalls { get; private set; }
            public Exception? Exception { get; init; }

            public override Task<ItemResponse<T>> ReplaceItemAsync<T>(
                T item, string id, PartitionKey? partitionKey = null,
                ItemRequestOptions? requestOptions = null, CancellationToken cancellationToken = default)
            {
                ReplaceCalls++;
                ItemId = id;
                ItemPartitionKey = partitionKey.GetValueOrDefault();
                RequestOptions = requestOptions;
                if (Exception is not null)
                {
                    return Task.FromException<ItemResponse<T>>(Exception);
                }

                if (item is SystemSettings settings)
                {
                    settings.ETag = "saved-version";
                }
                return Task.FromResult<ItemResponse<T>>(new SavedResponse<T>(item));
            }
        }

        private sealed class SavedResponse<T>(T resource) : ItemResponse<T>
        {
            public override T Resource => resource;
        }
    }
}
