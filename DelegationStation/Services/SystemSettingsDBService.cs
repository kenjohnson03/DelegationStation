using Azure.Core;
using Azure.Identity;
using DelegationStation.Interfaces;
using DelegationStationShared.Models;
using Microsoft.Azure.Cosmos;

namespace DelegationStation.Services
{
    public class SystemSettingsDBService : ISystemSettingsDBService
    {
        private readonly ILogger<SystemSettingsDBService> _logger;
        private readonly Container _container;

        public SystemSettingsDBService(IConfiguration configuration, ILogger<SystemSettingsDBService> logger)
        {
            _logger = logger;
            if (configuration == null)
            {
                throw new Exception("SystemSettingsDBService appsettings configuration is null.");
            }

            string cosmosEndpoint = configuration.GetSection("COSMOS_ENDPOINT").Value ?? "";
            string cosmosConnectionString = configuration.GetSection("COSMOS_CONNECTION_STRING").Value ?? "";

            if (string.IsNullOrEmpty(cosmosConnectionString) && string.IsNullOrEmpty(cosmosEndpoint))
            {
                throw new Exception("SystemSettingsDBService appsettings COSMOS_CONNECTION_STRING and COSMOS_ENDPOINT settings are both null or empty. At least one must be set.");
            }
            if (string.IsNullOrEmpty(configuration.GetSection("DefaultAdminGroupObjectId").Value))
            {
                throw new Exception("DefaultAdminGroupObjectId appsettings is null or empty");
            }
            if (string.IsNullOrEmpty(configuration.GetSection("COSMOS_DATABASE_NAME").Value))
            {
                _logger.LogInformation("COSMOS_DATABASE_NAME is null or empty, using default value of DelegationStationData");
            }
            if (string.IsNullOrEmpty(configuration.GetSection("COSMOS_CONTAINER_NAME").Value))
            {
                _logger.LogInformation("COSMOS_CONTAINER_NAME is null or empty, using default value of DeviceData");
            }

            string dbName = string.IsNullOrEmpty(configuration.GetSection("COSMOS_DATABASE_NAME").Value) ? "DelegationStationData" : configuration.GetSection("COSMOS_DATABASE_NAME").Value!;
            string containerName = string.IsNullOrEmpty(configuration.GetSection("COSMOS_CONTAINER_NAME").Value) ? "DeviceData" : configuration.GetSection("COSMOS_CONTAINER_NAME").Value!;


            CosmosClient client;
            if (!string.IsNullOrEmpty(cosmosEndpoint))
            {
                logger.LogInformation("Using Managed Identity to connect to CosmosDB");
                TokenCredential credential = new ManagedIdentityCredential();
                client = new CosmosClient(cosmosEndpoint, credential);
            }
            else
            {
                logger.LogInformation("Using Connection String to connect to CosmosDB");
                client = new(
                    connectionString: configuration.GetSection("COSMOS_CONNECTION_STRING").Value!
                );
            }
            this._container = client.GetContainer(dbName, containerName);
        }

        internal SystemSettingsDBService(CosmosClient client, string databaseName, string containerName,
            ILogger<SystemSettingsDBService> logger)
        {
            _logger = logger;
            _container = client.GetContainer(databaseName, containerName);
        }

        internal SystemSettingsDBService(Container container, ILogger<SystemSettingsDBService> logger)
        {
            _logger = logger;
            _container = container;
        }

        public async Task<SystemSettings?> GetSystemSettingsAsync()
        {
            try
            {
                ItemResponse<SystemSettings> response = await this._container.ReadItemAsync<SystemSettings>(
                    "system-settings", new PartitionKey("SystemSettings"));
                return response.Resource;
            }
            catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return null;
            }
        }

        public async Task<SystemSettings> AddOrUpdateSystemSettingsAsync(SystemSettings systemSettings)
        {
            if (systemSettings == null)
            {
                throw new Exception("SystemSettingsDBService AddOrUpdateSystemSettingsAsync was sent null systemSettings");
            }

            if (string.IsNullOrWhiteSpace(systemSettings.ETag))
            {
                throw new InvalidOperationException("Cannot save system settings without the ETag of the loaded document. Reload the page before saving.");
            }

            systemSettings.ModifiedDT = DateTime.UtcNow;
            ItemResponse<SystemSettings> response = await this._container.ReplaceItemAsync(
                systemSettings, systemSettings.Id, new PartitionKey(systemSettings.PartitionKey),
                new ItemRequestOptions { IfMatchEtag = systemSettings.ETag });
            return response;
        }
    }
}
