using DelegationStationShared.Models;
using DelegationStation.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using System.ComponentModel.DataAnnotations;

namespace DelegationStation.Pages
{
    public partial class SystemSettings
    {
        [CascadingParameter]
        public Task<AuthenticationState>? AuthState { get; set; }
        private System.Security.Claims.ClaimsPrincipal user = new System.Security.Claims.ClaimsPrincipal();
        private string userId = string.Empty;
        private string userName = string.Empty;

        [Inject]
        private NavigationManager nav { get; set; } = default!;

        [Inject]
        private ISystemSettingsDBService systemSettingsDBService { get; set; } = default!;

        [Inject]
        private ILogger<SystemSettings> logger { get; set; } = default!;

        private DelegationStationShared.Models.SystemSettings? settings;
        private SystemSettingsModel model = new SystemSettingsModel();
        private string userMessage = string.Empty;
        private const string MissingSettingsError = "Error: System settings have not been created. Initialize the system settings in Cosmos DB.";

        protected override async Task OnInitializedAsync()
        {
            if (AuthState is not null)
            {
                var authState = await AuthState;
                user = authState?.User ?? new System.Security.Claims.ClaimsPrincipal();
                userName = user.Claims.Where(c => c.Type == "name").Select(c => c.Value.ToString()).FirstOrDefault() ?? "";
                userId = user.Claims.Where(c => c.Type == "http://schemas.microsoft.com/identity/claims/objectidentifier").Select(c => c.Value.ToString()).FirstOrDefault() ?? "";
            }

            Guid c = Guid.NewGuid();
            try
            {
                settings = await systemSettingsDBService.GetSystemSettingsAsync();
                if (settings is null)
                {
                    logger.LogError($"Correlation Id: {c}\n{MissingSettingsError}\nUser: {userName} {userId}");
                    userMessage = MissingSettingsError;
                    return;
                }
            }
            catch (Exception ex)
            {
                string message = $"Correlation Id: {c.ToString()}\nError retrieving system settings.";
                logger.LogError(ex, $"{message}\nUser: {userName} {userId}");
                userMessage = message;
                return;
            }

            model = SystemSettingsModel.FromSettings(settings);
        }

        private async Task Save()
        {
            Guid c = Guid.NewGuid();
            if (settings is null)
            {
                logger.LogError($"Correlation Id: {c}\nCannot save system settings because no existing settings were loaded.\nUser: {userName} {userId}");
                userMessage = MissingSettingsError;
                return;
            }

            model.ApplyTo(settings);
            try
            {
                settings = await systemSettingsDBService.AddOrUpdateSystemSettingsAsync(settings);
                model = SystemSettingsModel.FromSettings(settings);
                userMessage = "System settings saved.";
            }
            catch (Exception ex)
            {
                string message = $"Correlation Id: {c.ToString()}\nError saving system settings.";
                logger.LogError(ex, $"{message}\nUser: {userName} {userId}");
                userMessage = message;
            }
        }

        private void Cancel()
        {
            if (settings is not null)
            {
                model = SystemSettingsModel.FromSettings(settings);
                userMessage = string.Empty;
            }
        }

        private const string PositiveIntegerPattern = "^[1-9][0-9]*$";
        private const string PositiveIntegerError = "Enter a positive whole number.";

        private class SystemSettingsModel
        {
            [Required(ErrorMessage = PositiveIntegerError)]
            [RegularExpression(PositiveIntegerPattern, ErrorMessage = PositiveIntegerError)]
            [Range(1d, int.MaxValue, ErrorMessage = "Enter a positive whole number no greater than 2147483647.")]
            public string MaxCorpIdsAllowed { get; set; } = string.Empty;

            [Required(ErrorMessage = PositiveIntegerError)]
            [RegularExpression(PositiveIntegerPattern, ErrorMessage = PositiveIntegerError)]
            [Range(1d, 100d, ErrorMessage = "Enter a whole number between 1 and 100.")]
            public string CorpIdWarningThresholdPercent { get; set; } = string.Empty;

            [Required(ErrorMessage = PositiveIntegerError)]
            [RegularExpression(PositiveIntegerPattern, ErrorMessage = PositiveIntegerError)]
            [Range(1d, int.MaxValue, ErrorMessage = "Enter a positive whole number no greater than 2147483647.")]
            public string MaxCorpIdRetries { get; set; } = string.Empty;

            [Required(ErrorMessage = PositiveIntegerError)]
            [RegularExpression(PositiveIntegerPattern, ErrorMessage = PositiveIntegerError)]
            [Range(1d, int.MaxValue, ErrorMessage = "Enter a positive whole number no greater than 2147483647.")]
            public string AddNewDeviceBatchSize { get; set; } = string.Empty;

            [Required(ErrorMessage = PositiveIntegerError)]
            [RegularExpression(PositiveIntegerPattern, ErrorMessage = PositiveIntegerError)]
            [Range(1d, int.MaxValue, ErrorMessage = "Enter a positive whole number no greater than 2147483647.")]
            public string ReconcileSyncBatchSize { get; set; } = string.Empty;

            [Required(ErrorMessage = "Enter a non-negative whole number.")]
            [RegularExpression("^(0|[1-9][0-9]*)$", ErrorMessage = "Enter a non-negative whole number.")]
            [Range(0d, int.MaxValue, ErrorMessage = "Enter a non-negative whole number no greater than 2147483647.")]
            public string ConfirmSyncIntervalHours { get; set; } = string.Empty;

            [Required(ErrorMessage = PositiveIntegerError)]
            [RegularExpression(PositiveIntegerPattern, ErrorMessage = PositiveIntegerError)]
            public string ExpireProcessedAfterDays { get; set; } = string.Empty;

            [Required(ErrorMessage = PositiveIntegerError)]
            [RegularExpression(PositiveIntegerPattern, ErrorMessage = PositiveIntegerError)]
            public string ExpireUnprocessedAfterDays { get; set; } = string.Empty;

            public static SystemSettingsModel FromSettings(DelegationStationShared.Models.SystemSettings settings)
            {
                return new SystemSettingsModel
                {
                    MaxCorpIdsAllowed = ToFieldValue(settings.MaxCorpIdsAllowed),
                    CorpIdWarningThresholdPercent = ToFieldValue(settings.CorpIdWarningThresholdPercent),
                    MaxCorpIdRetries = ToFieldValue(settings.MaxCorpIdRetries),
                    AddNewDeviceBatchSize = ToFieldValue(settings.AddNewDeviceBatchSize),
                    ReconcileSyncBatchSize = ToFieldValue(settings.ReconcileSyncBatchSize),
                    ConfirmSyncIntervalHours = settings.ConfirmSyncIntervalHours.ToString(),
                    ExpireProcessedAfterDays = ToFieldValue(settings.ExpireProcessedAfterDays),
                    ExpireUnprocessedAfterDays = ToFieldValue(settings.ExpireUnprocessedAfterDays)
                };
            }

            public void ApplyTo(DelegationStationShared.Models.SystemSettings settings)
            {
                settings.MaxCorpIdsAllowed = int.Parse(MaxCorpIdsAllowed);
                settings.CorpIdWarningThresholdPercent = int.Parse(CorpIdWarningThresholdPercent);
                settings.MaxCorpIdRetries = int.Parse(MaxCorpIdRetries);
                settings.AddNewDeviceBatchSize = int.Parse(AddNewDeviceBatchSize);
                settings.ReconcileSyncBatchSize = int.Parse(ReconcileSyncBatchSize);
                settings.ConfirmSyncIntervalHours = int.Parse(ConfirmSyncIntervalHours);
                settings.ExpireProcessedAfterDays = int.Parse(ExpireProcessedAfterDays);
                settings.ExpireUnprocessedAfterDays = int.Parse(ExpireUnprocessedAfterDays);
                settings.ModifiedDT = DateTime.UtcNow;
            }

            private static string ToFieldValue(int value)
            {
                return value > 0 ? value.ToString() : string.Empty;
            }
        }
    }
}


