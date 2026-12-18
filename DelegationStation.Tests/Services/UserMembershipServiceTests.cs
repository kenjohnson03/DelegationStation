using System.Security.Claims;
using DelegationStation.Authorization;
using DelegationStation.Interfaces;
using DelegationStation.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Graph.Models;

namespace DelegationStation.Tests.Services;

[TestClass]
public class UserMembershipServiceTests
{
    internal const string Tenant = "00000000-0000-0000-0000-000000000001";
    internal const string UserId = "00000000-0000-0000-0000-000000000002";
    internal const string GroupId = "00000000-0000-0000-0000-000000000003";

    [TestMethod]
    public async Task DefaultCacheExpiresAbsolutelyAndDoesNotRewriteClaims()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var clock = new TestClock();
        var graph = new MembershipGraph { Groups = new HashSet<string> { GroupId } };
        var service = Create(graph, cache, clock);
        var user = User(GroupId);
        var claims = user.Claims.ToArray();

        Assert.IsTrue((await service.GetMembershipAsync(user))!.Contains(GroupId));
        clock.Advance(TimeSpan.FromMinutes(14));
        await service.GetMembershipAsync(user);
        Assert.AreEqual(1, graph.Calls);
        graph.Groups = new HashSet<string>();
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.AreEqual(0, (await service.GetMembershipAsync(user))!.Count);
        Assert.AreEqual(2, graph.Calls);
        Assert.AreEqual(UserMembershipService.AccessChangedMessage, service.Notification);
        CollectionAssert.AreEqual(claims, user.Claims.ToArray());
    }

    [TestMethod]
    public async Task FailedExpiredLookupDeniesInsteadOfUsingStaleMembershipAndCanRecover()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var clock = new TestClock();
        var graph = new MembershipGraph { Groups = new HashSet<string> { GroupId } };
        var service = Create(graph, cache, clock, minutes: "1");
        var user = User();
        await service.GetMembershipAsync(user);
        clock.Advance(TimeSpan.FromMinutes(1));
        graph.Failure = new HttpRequestException("Graph unavailable");

        Assert.IsNull(await service.GetMembershipAsync(user));
        Assert.AreEqual(UserMembershipService.LookupFailedMessage, service.Notification);
        graph.Failure = null;
        graph.Groups = new HashSet<string>();
        Assert.AreEqual(0, (await service.GetMembershipAsync(user))!.Count);
        Assert.AreEqual(UserMembershipService.AccessChangedMessage, service.Notification);
        Assert.AreEqual(3, graph.Calls);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FirstVerifiedMembershipDoesNotTreatLoginClaimsAsConfirmedLoss(bool failInitially)
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var graph = new MembershipGraph { Groups = new HashSet<string> { GroupId } };
        var service = Create(graph, cache, new TestClock());
        var user = User(Guid.NewGuid().ToString());
        var claims = user.Claims.ToArray();
        if (failInitially)
        {
            graph.Failure = new HttpRequestException("Insufficient privileges");
            Assert.IsNull(await service.GetMembershipAsync(user));
            Assert.AreEqual(UserMembershipService.LookupFailedMessage, service.Notification);
            graph.Failure = null;
        }

        Assert.IsTrue((await service.GetMembershipAsync(user))!.Contains(GroupId));
        Assert.IsNull(service.Notification);
        CollectionAssert.AreEqual(claims, user.Claims.ToArray());
    }

    [TestMethod]
    public async Task FailedExpiredLookupCanRecoverWithoutReportingLossWhenMembershipIsUnchanged()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var clock = new TestClock();
        var graph = new MembershipGraph { Groups = new HashSet<string> { GroupId } };
        var service = Create(graph, cache, clock, minutes: "1");
        var user = User();
        await service.GetMembershipAsync(user);
        clock.Advance(TimeSpan.FromMinutes(1));
        graph.Failure = new HttpRequestException("Graph unavailable");
        Assert.IsNull(await service.GetMembershipAsync(user));
        Assert.AreEqual(UserMembershipService.LookupFailedMessage, service.Notification);
        graph.Failure = null;

        Assert.IsTrue((await service.GetMembershipAsync(user))!.Contains(GroupId));
        Assert.IsNull(service.Notification);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnchangedOrExpandedMembershipDoesNotReportAccessLoss(bool addGroup)
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var clock = new TestClock();
        var graph = new MembershipGraph { Groups = new HashSet<string> { GroupId } };
        var service = Create(graph, cache, clock);
        var user = User();
        await service.GetMembershipAsync(user);
        clock.Advance(TimeSpan.FromMinutes(15));
        if (addGroup)
            graph.Groups = new HashSet<string> { GroupId, Guid.NewGuid().ToString() };

        var membership = await service.GetMembershipAsync(user);

        Assert.IsNotNull(membership);
        Assert.IsTrue(membership.Contains(GroupId));
        Assert.AreEqual(2, graph.Calls);
        Assert.IsNull(service.Notification);
    }

    [TestMethod]
    public async Task CacheIsSharedAcrossScopesButIsolatedByTenantAndUser()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var clock = new TestClock();
        var graph = new MembershipGraph();
        await Create(graph, cache, clock).GetMembershipAsync(User());
        await Create(graph, cache, clock).GetMembershipAsync(User());
        Assert.AreEqual(1, graph.Calls);
        await Create(graph, cache, clock).GetMembershipAsync(User(userId: Guid.NewGuid().ToString()));
        var tenant = Guid.NewGuid().ToString();
        await Create(graph, cache, clock, tenant: tenant).GetMembershipAsync(User(tenant: tenant));
        Assert.AreEqual(3, graph.Calls);
    }

    [TestMethod]
    public async Task MissingUnauthenticatedAndWrongTenantIdentitiesNeverReachGraph()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var graph = new MembershipGraph();
        var service = Create(graph, cache, new TestClock());
        Assert.IsNull(await service.GetMembershipAsync(new ClaimsPrincipal()));
        Assert.IsNull(await service.GetMembershipAsync(new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("oid", UserId) }, "test"))));
        Assert.IsNull(await service.GetMembershipAsync(User(tenant: Guid.NewGuid().ToString())));
        Assert.AreEqual(0, graph.Calls);
    }

    [TestMethod]
    public async Task MembershipDoesNotRequirePimOrLoginGroupClaims()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var graph = new MembershipGraph { Groups = new HashSet<string> { GroupId } };
        var service = Create(graph, cache, new TestClock());
        Assert.IsTrue((await service.GetMembershipAsync(User()))!.Contains(GroupId));
        Assert.IsNull(service.Notification);
    }

    [TestMethod]
    public async Task SlowLookupCannotReturnAlreadyExpiredVerification()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var clock = new TestClock();
        var graph = new MembershipGraph { OnLookup = () => clock.Advance(TimeSpan.FromMinutes(15)) };
        var service = Create(graph, cache, clock);
        Assert.IsNull(await service.GetMembershipAsync(User()));
        Assert.AreEqual(UserMembershipService.LookupFailedMessage, service.Notification);
    }

    [TestMethod]
    public async Task AdminAndTagPoliciesUseCurrentMembershipNotLoginRoles()
    {
        var membership = new TestMembershipService { Resolve = _ => new HashSet<string>() };
        var handler = new DelegationAuthorizationHandler(Configuration(),
            NullLogger<DelegationAuthorizationHandler>.Instance, membership);
        var tag = new DeviceTag();
        tag.RoleDelegations.Add(new RoleDelegation { SecurityGroupId = GroupId, Role = new Role() });
        var user = User(GroupId);
        var admin = new AdminGroupRequirement();
        var deniedAdmin = new AuthorizationHandlerContext(new IAuthorizationRequirement[] { admin }, user, null);
        var deniedTag = new AuthorizationHandlerContext(new[] { DeviceTagOperations.Read }, user, tag);
        await handler.HandleAsync(deniedAdmin);
        await handler.HandleAsync(deniedTag);
        Assert.IsFalse(deniedAdmin.HasSucceeded);
        Assert.IsFalse(deniedTag.HasSucceeded);

        membership.Resolve = _ => new HashSet<string> { GroupId };
        var granted = new AuthorizationHandlerContext(new IAuthorizationRequirement[] { admin, DeviceTagOperations.Read }, User(), tag);
        await handler.HandleAsync(granted);
        Assert.IsTrue(granted.HasSucceeded);
        membership.Resolve = _ => null;
        var unavailable = new AuthorizationHandlerContext(new IAuthorizationRequirement[] { admin, DeviceTagOperations.Read }, user, tag);
        await handler.HandleAsync(unavailable);
        Assert.IsFalse(unavailable.HasSucceeded);
        Assert.IsTrue(unavailable.HasFailed);
    }

    internal static ClaimsPrincipal User(string? loginGroup = null, string tenant = Tenant, string userId = UserId)
    {
        var claims = new List<Claim> { new("tid", tenant), new("oid", userId) };
        if (loginGroup != null) claims.Add(new Claim(ClaimTypes.Role, loginGroup));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    internal static IConfiguration Configuration(string? minutes = null, string tenant = Tenant) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AzureAd:TenantId"] = tenant,
            ["DefaultAdminGroupObjectId"] = GroupId,
            ["MembershipValidation:CacheMinutes"] = minutes
        }).Build();

    internal static UserMembershipService Create(MembershipGraph graph, IMemoryCache cache, TimeProvider clock,
        string? minutes = null, string tenant = Tenant) =>
        new(graph, cache, Configuration(minutes, tenant), clock, NullLogger<UserMembershipService>.Instance);

    internal sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan duration) => now += duration;
    }

    internal sealed class MembershipGraph : IGraphService
    {
        public IReadOnlySet<string> Groups { get; set; } = new HashSet<string>();
        public int Calls { get; private set; }
        public Exception? Failure { get; set; }
        public Action? OnLookup { get; set; }
        public Task<IReadOnlySet<string>> GetUserSecurityGroupsAsync(string userId)
        {
            Calls++;
            OnLookup?.Invoke();
            if (Failure != null) throw Failure;
            return Task.FromResult(Groups);
        }
        public Task<string> GetSecurityGroupName(string groupId) => throw new NotSupportedException();
        public Task<List<AdministrativeUnit>> SearchAdministrativeUnitAsync(string query) => throw new NotSupportedException();
        public Task<List<Group>> SearchGroupAsync(string query) => throw new NotSupportedException();
    }
}
