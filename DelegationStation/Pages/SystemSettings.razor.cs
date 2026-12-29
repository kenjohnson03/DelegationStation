using DelegationStationShared.Models;
using DelegationStation.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using System.ComponentModel.DataAnnotations;
using Microsoft.Azure.Cosmos;
using System.Net;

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

        [Inject]
        private IAuthorizationService authorizationService { get; set; } = default!;

        private DelegationStationShared.Models.SystemSettings? settings;
        private SystemSettingsModel settingsForm = new SystemSettingsModel();
        private string userMessage = string.Empty;
        private bool isSaving;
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

            settingsForm = SystemSettingsModel.FromSettings(settings);
        }

        private async Task Save()
        {
            if (isSaving)
            {
                return;
            }

            isSaving = true;
            Guid c = Guid.NewGuid();
            try
            {
                if (!(await authorizationService.AuthorizeAsync(user, "DelegationStationAdmin")).Succeeded)
                {
                    userMessage = $"Error: Not authorized to save system settings.\nCorrelation Id: {c}";
                    logger.LogError($"{userMessage}\nUser: {userName} {userId}");
                    return;
                }

                if (settings is null)
                {
                    logger.LogError($"Correlation Id: {c}\nCannot save system settings because no existing settings were loaded.\nUser: {userName} {userId}");
                    userMessage = MissingSettingsError;
                    return;
                }

                var updatedSettings = new DelegationStationShared.Models.SystemSettings
                {
                    Id = settings.Id,
                    PartitionKey = settings.PartitionKey,
                    CreatedDT = settings.CreatedDT,
                    ETag = settings.ETag
                };
                settingsForm.ApplyTo(updatedSettings);
                var savedSettings = await systemSettingsDBService.AddOrUpdateSystemSettingsAsync(updatedSettings);
                var changes = GetSettingChanges(settings, savedSettings);
                settings = savedSettings;
                settingsForm = SystemSettingsModel.FromSettings(settings);
                if (changes.Count > 0)
                {
                    logger.LogInformation(
                        "System settings changed: {Changes}\nUser: {UserName} {UserId}\nCorrelation Id: {CorrelationId}",
                        string.Join("; ", changes), userName, userId, c);
                }
                userMessage = "System settings saved.";
            }
            catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.PreconditionFailed)
            {
                userMessage = "Error: System settings were changed by another administrator. Reload the page to review the latest settings before saving again.";
                logger.LogWarning(ex,
                    "System settings save rejected because the document changed.\nUser: {UserName} {UserId}\nCorrelation Id: {CorrelationId}",
                    userName, userId, c);
            }
            catch (Exception ex)
            {
                string message = $"Correlation Id: {c.ToString()}\nError saving system settings.";
                logger.LogError(ex, $"{message}\nUser: {userName} {userId}");
                userMessage = message;
            }
            finally
            {
                isSaving = false;
            }
        }

        private static List<string> GetSettingChanges(
            DelegationStationShared.Models.SystemSettings original,
            DelegationStationShared.Models.SystemSettings updated)
        {
            (string Name, int OldValue, int NewValue)[] values =
            {
                (nameof(original.MaxCorpIdsAllowed), original.MaxCorpIdsAllowed, updated.MaxCorpIdsAllowed),
                (nameof(original.CorpIdWarningThresholdPercent), original.CorpIdWarningThresholdPercent, updated.CorpIdWarningThresholdPercent),
                (nameof(original.MaxCorpIdRetries), original.MaxCorpIdRetries, updated.MaxCorpIdRetries),
                (nameof(original.AddNewDeviceBatchSize), original.AddNewDeviceBatchSize, updated.AddNewDeviceBatchSize),
                (nameof(original.ReconcileSyncBatchSize), original.ReconcileSyncBatchSize, updated.ReconcileSyncBatchSize),
                (nameof(original.ConfirmSyncIntervalHours), original.ConfirmSyncIntervalHours, updated.ConfirmSyncIntervalHours),
                (nameof(original.ExpireProcessedAfterDays), original.ExpireProcessedAfterDays, updated.ExpireProcessedAfterDays),
                (nameof(original.ExpireUnprocessedAfterDays), original.ExpireUnprocessedAfterDays, updated.ExpireUnprocessedAfterDays)
            };

            return values.Where(value => value.OldValue != value.NewValue)
                .Select(value => $"{value.Name}: {value.OldValue} -> {value.NewValue}")
                .ToList();
        }

        private void Cancel()
        {
            if (!isSaving && settings is not null)
            {
                settingsForm = SystemSettingsModel.FromSettings(settings);
                userMessage = string.Empty;
            }
        }

        private const string PositiveIntegerPattern = "^[1-9][0-9]*$";
        private const string PositiveIntegerError = "Enter a positive whole number.";
        private const int MaxConfirmSyncIntervalHours = 365 * 24;

        private class SystemSettingsModel
        {
            [Required(ErrorMessage = PositiveIntegerError)]
            [RegularExpression(PositiveIntegerPattern, ErrorMessage = PositiveIntegerError)]
            [Range(1d, int.MaxValue, ErrorMessage = "Enter a positive whole number no greater than {2}.")]
            public string MaxCorpIdsAllowed { get; set; } = string.Empty;

            [Required(ErrorMessage = PositiveIntegerError)]
            [RegularExpression(PositiveIntegerPattern, ErrorMessage = PositiveIntegerError)]
            [Range(1d, 100d, ErrorMessage = "Enter a whole number between 1 and 100.")]
            public string CorpIdWarningThresholdPercent { get; set; } = string.Empty;

            [Required(ErrorMessage = PositiveIntegerError)]
            [RegularExpression(PositiveIntegerPattern, ErrorMessage = PositiveIntegerError)]
            [Range(1d, int.MaxValue, ErrorMessage = "Enter a positive whole number no greater than {2}.")]
            public string MaxCorpIdRetries { get; set; } = string.Empty;

            [Required(ErrorMessage = PositiveIntegerError)]
            [RegularExpression(PositiveIntegerPattern, ErrorMessage = PositiveIntegerError)]
            [Range(1d, int.MaxValue, ErrorMessage = "Enter a positive whole number no greater than {2}.")]
            public string AddNewDeviceBatchSize { get; set; } = string.Empty;

            [Required(ErrorMessage = PositiveIntegerError)]
            [RegularExpression(PositiveIntegerPattern, ErrorMessage = PositiveIntegerError)]
            [Range(1d, int.MaxValue, ErrorMessage = "Enter a positive whole number no greater than {2}.")]
            public string ReconcileSyncBatchSize { get; set; } = string.Empty;

            [Required(ErrorMessage = "Enter a non-negative whole number.")]
            [RegularExpression("^(0|[1-9][0-9]*)$", ErrorMessage = "Enter a non-negative whole number.")]
            [Range(0d, MaxConfirmSyncIntervalHours, ErrorMessage = "Enter a non-negative whole number no greater than {2}.")]
            public string ConfirmSyncIntervalHours { get; set; } = string.Empty;

            [Required(ErrorMessage = PositiveIntegerError)]
            [RegularExpression(PositiveIntegerPattern, ErrorMessage = PositiveIntegerError)]
            [Range(1d, int.MaxValue, ErrorMessage = "Enter a positive whole number no greater than {2}.")]
            public string ExpireProcessedAfterDays { get; set; } = string.Empty;

            [Required(ErrorMessage = PositiveIntegerError)]
            [RegularExpression(PositiveIntegerPattern, ErrorMessage = PositiveIntegerError)]
            [Range(1d, int.MaxValue, ErrorMessage = "Enter a positive whole number no greater than {2}.")]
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


