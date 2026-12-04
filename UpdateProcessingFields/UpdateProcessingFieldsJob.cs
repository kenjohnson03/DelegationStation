using System.Net;
using DelegationStationShared.Enums;
using DelegationStationShared.Models;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using Microsoft.Graph;
using Newtonsoft.Json;
using ManagedDevice = Microsoft.Graph.Models.ManagedDevice;
using ManagedDeviceCollectionResponse = Microsoft.Graph.Models.ManagedDeviceCollectionResponse;

namespace UpdateProcessingFields;

public sealed class UpdateProcessingFieldsJob
{
    private readonly Container _container;
    private readonly GraphServiceClient _graphClient;
    private readonly ILogger<UpdateProcessingFieldsJob> _logger;
    private readonly int _batchSize;
    private readonly string _migrationId;

    public UpdateProcessingFieldsJob(Container container, GraphServiceClient graphClient,
        ILogger<UpdateProcessingFieldsJob> logger, int batchSize, string migrationId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationId);
        _container = container;
        _graphClient = graphClient;
        _logger = logger;
        _batchSize = batchSize;
        _migrationId = migrationId;
    }

    public async Task RunAsync()
    {
        var query = new QueryDefinition(
            "SELECT TOP @batchSize * FROM c WHERE c.Type = 'Device' " +
            "AND (NOT IS_DEFINED(c.Status) OR IS_NULL(c.Status) OR c.Status != @deleting) " +
            "AND (NOT IS_DEFINED(c.ProcessingStatus) OR IS_NULL(c.ProcessingStatus) OR c.ProcessingStatus != @processed) " +
            "AND (NOT IS_DEFINED(c.LastProcessingAttemptUTC) OR IS_NULL(c.LastProcessingAttemptUTC)) " +
            "AND (NOT IS_DEFINED(c.MigrationID) OR IS_NULL(c.MigrationID) OR c.MigrationID != @migrationId) " +
            "ORDER BY c.ModifiedUTC ASC")
            .WithParameter("@batchSize", _batchSize)
            .WithParameter("@deleting", (int)DeviceStatus.Deleting)
            .WithParameter("@processed", (int)ProcessingStatus.Processed)
            .WithParameter("@migrationId", _migrationId);

        // Read the whole batch before patching, so updates cannot change the paged query's membership.
        var devices = new List<Device>();
        using var iterator = _container.GetItemQueryIterator<Device>(query);
        while (iterator.HasMoreResults)
            devices.AddRange(await iterator.ReadNextAsync());

        if (devices.Count == 0)
        {
            _logger.LogInformation("UpdateProcessingFields: No devices left to process for MigrationID {MigrationID}.", _migrationId);
            return;
        }

        _logger.LogInformation("UpdateProcessingFields: Starting migration {MigrationID} for {Count} devices.", _migrationId, devices.Count);
        int updated = 0;
        int conflicts = 0;
        foreach (var device in devices)
        {
            if (string.IsNullOrWhiteSpace(device.ETag))
                throw new InvalidOperationException(
                    $"Device {device.Id} (Make: {device.Make}, Model: {device.Model}, SerialNumber: {device.SerialNumber}) has no eTag; refusing an unconditional patch.");

            DateTime? enrolledUtc = await GetNewestEnrollmentAsync(device);
            var operations = new List<PatchOperation>
            {
                PatchOperation.Set("/MigrationID", _migrationId)
            };
            if (enrolledUtc.HasValue)
            {
                operations.Add(PatchOperation.Set("/ProcessingStatus", ProcessingStatus.Processed));
                operations.Add(PatchOperation.Set("/LastSeenEnrollmentUTC", enrolledUtc.Value));
                operations.Add(PatchOperation.Set("/LastProcessingAttemptUTC", enrolledUtc.Value));
                operations.Add(PatchOperation.Set("/SuccessfullyProcessedUTC", enrolledUtc.Value));
            }
            // PatchItemAsync does not support IfMatchEtag. Its filter is checked atomically with the patch.
            var options = new PatchItemRequestOptions
            {
                FilterPredicate = $"FROM c WHERE c._etag = {JsonConvert.ToString(device.ETag)}"
            };
            try
            {
                await _container.PatchItemAsync<Device>(
                    device.Id.ToString(), new PartitionKey(device.PartitionKey), operations, options);
                updated++;
                if (enrolledUtc.HasValue)
                {
                    _logger.LogInformation(
                        "UpdateProcessingFields: Successfully marked device {DeviceID} (Make: {Make}, Model: {Model}, SerialNumber: {SerialNumber}) as Processed. EnrollmentUTC: {EnrollmentUTC:O}.",
                        device.Id, device.Make, device.Model, device.SerialNumber, enrolledUtc.Value);
                }
                else
                {
                    _logger.LogWarning(
                        "UpdateProcessingFields: No usable enrollment found in Intune for device {DeviceID} (Make: {Make}, Model: {Model}, SerialNumber: {SerialNumber}). Set only MigrationID to {MigrationID}.",
                        device.Id, device.Make, device.Model, device.SerialNumber, _migrationId);
                }
            }
            catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.PreconditionFailed)
            {
                conflicts++;
                _logger.LogWarning(
                    "UpdateProcessingFields: Device {DeviceID} (Make: {Make}, Model: {Model}, SerialNumber: {SerialNumber}) changed; discarding this attempt for a later run.",
                    device.Id, device.Make, device.Model, device.SerialNumber);
            }
            catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                _logger.LogWarning(
                    "UpdateProcessingFields: Device {DeviceID} (Make: {Make}, Model: {Model}, SerialNumber: {SerialNumber}) was deleted; discarding this attempt.",
                    device.Id, device.Make, device.Model, device.SerialNumber);
            }
        }

        _logger.LogInformation("UpdateProcessingFields: run is completed: {Updated} updated, {Conflicts} to be re-attempted due to conflict.",
            updated, conflicts);
    }

    private async Task<DateTime?> GetNewestEnrollmentAsync(Device device)
    {
        if (string.IsNullOrWhiteSpace(device.Make) || string.IsNullOrWhiteSpace(device.Model)
            || string.IsNullOrWhiteSpace(device.SerialNumber))
            return null;

        static string Escape(string value) => value.Trim().Replace("'", "''");
        var page = await _graphClient.DeviceManagement.ManagedDevices.GetAsync(config =>
        {
            config.QueryParameters.Filter =
                $"manufacturer eq '{Escape(device.Make)}' and model eq '{Escape(device.Model)}' and serialNumber eq '{Escape(device.SerialNumber)}'";
            config.QueryParameters.Select = ["manufacturer", "model", "serialNumber", "enrolledDateTime"];
        }) ?? throw new InvalidOperationException("Graph returned no managed-device response.");

        DateTime? newest = null;
        var pageIterator = PageIterator<ManagedDevice, ManagedDeviceCollectionResponse>.CreatePageIterator(
            _graphClient, page, managedDevice =>
            {
                if (string.Equals(device.Make.Trim(), managedDevice.Manufacturer?.Trim(), StringComparison.OrdinalIgnoreCase)
                    && string.Equals(device.Model.Trim(), managedDevice.Model?.Trim(), StringComparison.OrdinalIgnoreCase)
                    && string.Equals(device.SerialNumber.Trim(), managedDevice.SerialNumber?.Trim(), StringComparison.OrdinalIgnoreCase)
                    && managedDevice.EnrolledDateTime is DateTimeOffset enrollment
                    && (!newest.HasValue || enrollment.UtcDateTime > newest.Value))
                    newest = enrollment.UtcDateTime;
                return true;
            });
        await pageIterator.IterateAsync();
        return newest;
    }
}
