using System.Security.Claims;

namespace DelegationStation.Interfaces;

public interface IUserMembershipService
{
    // Null means verification failed; an empty set is a verified absence of membership.
    Task<IReadOnlySet<string>?> GetMembershipAsync(ClaimsPrincipal user);
    string? Notification { get; }
    event Action? NotificationChanged;
}
