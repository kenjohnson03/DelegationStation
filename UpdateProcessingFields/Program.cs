using Azure.Core;
using Azure.Identity;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using Microsoft.Graph;
using System.Security.Cryptography.X509Certificates;

namespace UpdateProcessingFields;

public static class Program
{
    public static async Task<int> Main()
    {
        using var loggerFactory = LoggerFactory.Create(builder =>
        {
            builder.AddConsole();
            builder.AddApplicationInsightsWebJobs(options =>
                options.ConnectionString = Environment.GetEnvironmentVariable("APPINSIGHTS_CONNECTION_STRING"));
        });
        var logger = loggerFactory.CreateLogger<UpdateProcessingFieldsJob>();

        try
        {
            if (!int.TryParse(RequiredSetting("UPDATE_PROCESSING_FIELDS_BATCH_SIZE"), out int batchSize) || batchSize <= 0)
                throw new InvalidOperationException("UPDATE_PROCESSING_FIELDS_BATCH_SIZE must be a positive integer.");

            string migrationId = RequiredSetting("UPDATE_PROCESSING_FIELDS_MIGRATION_ID");
            string? endpoint = Environment.GetEnvironmentVariable("COSMOS_ENDPOINT");
            using var cosmosClient = !string.IsNullOrWhiteSpace(endpoint)
                ? new CosmosClient(endpoint, new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned))
                : new CosmosClient(RequiredSetting("COSMOS_CONNECTION_STRING"));
            var container = cosmosClient.GetContainer(
                Environment.GetEnvironmentVariable("COSMOS_DATABASE_NAME") ?? "DelegationStationData",
                Environment.GetEnvironmentVariable("COSMOS_CONTAINER_NAME") ?? "DeviceData");
            using var graphClient = CreateGraphClient();

            var job = new UpdateProcessingFieldsJob(container, graphClient, logger, batchSize, migrationId);
            await job.RunAsync();
            return 0;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "UpdateProcessingFields: failed.");
            return 1;
        }
    }

    private static GraphServiceClient CreateGraphClient()
    {
        string graphEndpoint = RequiredSetting("GraphEndpoint").TrimEnd('/');
        var options = new TokenCredentialOptions
        {
            AuthorityHost = RequiredSetting("AzureEnvironment") == "AzurePublicCloud"
                ? AzureAuthorityHosts.AzurePublicCloud
                : AzureAuthorityHosts.AzureGovernment
        };
        TokenCredential credential;
        if (bool.TryParse(Environment.GetEnvironmentVariable("GRAPH_USE_APP_CREDENTIALS"), out bool useAppCredentials)
            && useAppCredentials)
        {
            string tenantId = RequiredSetting("AzureAd__TenantId");
            string clientId = RequiredSetting("AzureAd__ClientId");
            string? certDN = Environment.GetEnvironmentVariable("AzureAd__ClientCertificates__CertificateDistinguishedName");
            if (string.IsNullOrWhiteSpace(certDN))
                certDN = Environment.GetEnvironmentVariable("AzureAd:ClientCertificates:CertificateDistinguishedName");
            if (string.IsNullOrWhiteSpace(certDN))
                certDN = Environment.GetEnvironmentVariable("CertificateDistinguishedName");
            if (!string.IsNullOrWhiteSpace(certDN))
            {
                using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
                store.Open(OpenFlags.ReadOnly);
                var certificate = store.Certificates.FirstOrDefault(cert => cert.Subject == certDN)
                    ?? throw new InvalidOperationException($"The configured Graph certificate '{certDN}' was not found in CurrentUser/My.");
                credential = new ClientCertificateCredential(tenantId, clientId, certificate, options);
            }
            else
            {
                credential = new ClientSecretCredential(tenantId, clientId, RequiredSetting("AzureApp__ClientSecret"), options);
            }
        }
        else
        {
            credential = new ManagedIdentityCredential(new ManagedIdentityCredentialOptions(ManagedIdentityId.SystemAssigned)
            {
                AuthorityHost = options.AuthorityHost
            });
        }

        return new GraphServiceClient(credential, [$"{graphEndpoint}/.default"], $"{graphEndpoint}/v1.0");
    }

    private static string RequiredSetting(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException($"Missing required environment variable {name}.");
    }
}
