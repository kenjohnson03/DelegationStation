using System.Security.Claims;
using System.Collections.Frozen;
using DelegationStation.Interfaces;
using Microsoft.Extensions.Caching.Memory;

namespace DelegationStation.Services;

public sealed class UserMembershipService : IUserMembershipService
{
    public const string AccessChangedMessage = "Your access has changed. You may no longer be able to view some devices or perform certain actions. Check whether your PIM activation has expired.";
    public const string LookupFailedMessage = "Your current access could not be verified. Please try again.";

    private readonly IGraphService graph;
    private readonly IMemoryCache cache;
    private readonly TimeProvider clock;
    private readonly ILogger<UserMembershipService> logger;
    private readonly string tenantId;
    private readonly TimeSpan lifetime;
    private readonly SemaphoreSlim refreshLock = new(1, 1);
    private readonly Dictionary<string, IReadOnlySet<string>> previousMembership = new();

    public string? Notification { get; private set; }
    public event Action? NotificationChanged;

    public UserMembershipService(IGraphService graph, IMemoryCache cache, IConfiguration configuration,
        TimeProvider clock, ILogger<UserMembershipService> logger)
    {
        this.graph = graph;
        this.cache = cache;
        this.clock = clock;
        this.logger = logger;
        tenantId = configuration["AzureAd:TenantId"] ?? "";
        var minutes = configuration.GetValue<double?>("MembershipValidation:CacheMinutes") ?? 15;
        if (!double.IsFinite(minutes) || minutes <= 0 || minutes > TimeSpan.MaxValue.TotalMinutes)
            throw new ArgumentOutOfRangeException("MembershipValidation:CacheMinutes", "Cache duration must be positive and finite.");
        lifetime = TimeSpan.FromMinutes(minutes);
    }

    public async Task<IReadOnlySet<string>?> GetMembershipAsync(ClaimsPrincipal user)
    {
        var tenant = user.FindFirst("http://schemas.microsoft.com/identity/claims/tenantid")?.Value
            ?? user.FindFirst("tid")?.Value;
        var userId = user.FindFirst("http://schemas.microsoft.com/identity/claims/objectidentifier")?.Value
            ?? user.FindFirst("oid")?.Value;
        if (user.Identity?.IsAuthenticated != true || !Guid.TryParse(tenant, out var tenantGuid)
            || !Guid.TryParse(userId, out var userGuid) || !Guid.TryParse(tenantId, out var configuredTenant)
            || tenantGuid != configuredTenant)
        {
            logger.LogWarning("Membership validation denied: missing, invalid, or mismatched tenant/user identity.");
            SetNotification(LookupFailedMessage);
            return null;
        }

        var key = $"membership:{tenantGuid:D}:{userGuid:D}";
        await refreshLock.WaitAsync();
        try
        {
            if (!cache.TryGetValue(key, out MembershipEntry? entry) || entry!.ExpiresAt <= clock.GetUtcNow())
            {
                // Expiration starts before the lookup, so a slow request cannot extend trust.
                var expiresAt = clock.GetUtcNow().Add(lifetime);
                var groups = await graph.GetUserSecurityGroupsAsync(userGuid.ToString("D"));
                if (expiresAt <= clock.GetUtcNow())
                    throw new InvalidOperationException("Membership lookup exceeded the cache lifetime.");
                entry = new MembershipEntry(groups.ToFrozenSet(StringComparer.OrdinalIgnoreCase), expiresAt);
                cache.Set(key, entry, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = expiresAt - clock.GetUtcNow() });
            }

            if (previousMembership.TryGetValue(key, out var previous)
                && previous.Any(group => !entry.Groups.Contains(group)))
                SetNotification(AccessChangedMessage);
            else if (Notification == LookupFailedMessage)
                SetNotification(null);
            previousMembership[key] = entry.Groups;
            return entry.Groups;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unable to verify current security-group membership.");
            SetNotification(LookupFailedMessage);
            return null;
        }
        finally
        {
            refreshLock.Release();
        }
    }

    private void SetNotification(string? message)
    {
        if (Notification == message) return;
        Notification = message;
        NotificationChanged?.Invoke();
    }

    private sealed record MembershipEntry(IReadOnlySet<string> Groups, DateTimeOffset ExpiresAt);
}
