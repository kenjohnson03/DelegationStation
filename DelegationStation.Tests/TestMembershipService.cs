using System.Security.Claims;
using DelegationStation.Interfaces;

namespace DelegationStation.Tests;

internal sealed class TestMembershipService : IUserMembershipService
{
    public Func<ClaimsPrincipal, IReadOnlySet<string>?> Resolve { get; set; } = user =>
        user.Claims.Where(c => c.Type == ClaimTypes.Role || c.Type == "roles")
            .Select(c => c.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public Task<IReadOnlySet<string>?> GetMembershipAsync(ClaimsPrincipal user) => Task.FromResult(Resolve(user));
    public string? Notification => null;
    public event Action? NotificationChanged { add { } remove { } }
}
