using System.Reflection;
using System.Security.Claims;
using DelegationStation.API;
using DelegationStation.Authorization;
using DelegationStation.Interfaces;
using DelegationStation.Interfaces.Fakes;
using DelegationStation.Pages;
using DelegationStation.Services;
using DelegationStation.Shared;
using DelegationStation.Tests.Services;
using DelegationStationShared.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using static DelegationStation.Tests.Services.UserMembershipServiceTests;

namespace DelegationStation.Tests.Pages;

[TestClass]
public class ProtectedMembershipTests : BunitTestContext
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void QueryAfterExpiryRemovesInaccessibleTagsAndNeverQueriesOnLookupFailure(bool failLookup)
    {
        var (clock, graph, _) = ConfigureMembership();
        var tag = new DeviceTag { Name = "Protected tag" };
        var queries = 0;
        Services.AddSingleton<IDeviceTagDBService>(new StubIDeviceTagDBService
        {
            CurrentSearchGet = () => new DeviceTagSearch { pageNumber = 1, pageSize = 10 },
            GetDeviceTagCountAsyncIEnumerableOfStringString = (groups, _) => Task.FromResult(groups.Contains(GroupId) ? 1 : 0),
            GetDeviceTagsByPageAsyncIEnumerableOfStringInt32Int32String = (groups, _, _, _) =>
            {
                queries++;
                return Task.FromResult(groups.Contains(GroupId) ? new List<DeviceTag> { tag } : new());
            },
            GetDeviceCountByTagIdAsyncString = _ => Task.FromResult(0)
        });
        var cut = Render<Tags>();
        StringAssert.Contains(cut.Markup, "Protected tag");
        var before = queries;
        clock.Advance(TimeSpan.FromMinutes(15));
        graph.Groups = new HashSet<string>();
        if (failLookup) graph.Failure = new HttpRequestException("Graph unavailable");

        cut.FindAll("button").Single(button => button.TextContent == "Search").Click();

        cut.WaitForAssertion(() => Assert.DoesNotContain("Protected tag", cut.Markup));
        Assert.AreEqual(failLookup ? before : before + 1, queries);
    }

    [TestMethod]
    [DataRow("search", false)]
    [DataRow("search", true)]
    [DataRow("page", false)]
    [DataRow("page", true)]
    [DataRow("search-page", false)]
    [DataRow("search-page", true)]
    public void DeviceQueriesAfterExpiryClearInaccessibleDevicesAndTags(string operation, bool failLookup)
    {
        var (clock, graph, _) = ConfigureMembership();
        var tag = new DeviceTag { Name = "Protected tag" };
        var device = new Device { Make = "Make", Model = "Model", SerialNumber = "ProtectedSerial", Tags = new() { tag.Id.ToString() } };
        var queries = 0;
        Task<List<Device>> QueryDevices(IEnumerable<string> groups)
        {
            queries++;
            return Task.FromResult(groups.Contains(GroupId) ? new List<Device> { device } : new());
        }
        Services.AddSingleton<IDeviceTagDBService>(new StubIDeviceTagDBService
        {
            GetDeviceTagsAsyncIEnumerableOfStringString = (groups, _) =>
                Task.FromResult(groups.Contains(GroupId) ? new List<DeviceTag> { tag } : new())
        });
        Services.AddSingleton<IDeviceDBService>(new StubIDeviceDBService
        {
            GetDeviceSearchCountAsyncIEnumerableOfStringDevice = (groups, _) => Task.FromResult(groups.Contains(GroupId) ? 11 : 0),
            GetDevicesAsyncIEnumerableOfStringDeviceInt32Int32 = (groups, _, _, _) => QueryDevices(groups),
            GetDevicesSearchAsyncIEnumerableOfStringDeviceInt32Int32 = (groups, _, _, _) => QueryDevices(groups)
        });
        var cut = Render<Devices>();
        if (operation == "search-page")
            cut.FindAll("button").First(button => button.TextContent.Trim() == "Search").Click();
        StringAssert.Contains(cut.Markup, "ProtectedSerial");
        StringAssert.Contains(cut.Markup, "Protected tag");
        var before = queries;
        clock.Advance(TimeSpan.FromMinutes(15));
        graph.Groups = new HashSet<string>();
        if (failLookup) graph.Failure = new HttpRequestException("Graph unavailable");

        if (operation == "search")
            cut.FindAll("button").First(button => button.TextContent.Trim() == "Search").Click();
        else
            cut.Find("a[aria-label='Next']").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.DoesNotContain("ProtectedSerial", cut.Markup);
            Assert.DoesNotContain("Protected tag", cut.Markup);
        });
        Assert.AreEqual(failLookup ? before : before + 1, queries);
    }

    [TestMethod]
    public void AcceptedBulkBatchFinishesAfterExpiryButNextSubmissionIsDenied()
    {
        var (clock, graph, _) = ConfigureMembership();
        var tag = new DeviceTag { Name = "Bulk tag" };
        var writes = 0;
        Services.AddSingleton<IWebHostEnvironment>(new TestEnvironment());
        Services.AddSingleton<IDeviceTagDBService>(new StubIDeviceTagDBService
        {
            GetDeviceTagsAsyncIEnumerableOfStringString = (groups, _) =>
                Task.FromResult(groups.Contains(GroupId) ? new List<DeviceTag> { tag } : new()),
            GetDeviceTagAsyncString = _ => Task.FromResult(tag)
        });
        Services.AddSingleton<IDeviceDBService>(new StubIDeviceDBService
        {
            AddOrUpdateDeviceAsyncDevice = device =>
            {
                writes++;
                if (writes == 1)
                {
                    clock.Advance(TimeSpan.FromMinutes(16));
                    graph.Groups = new HashSet<string>();
                }
                return Task.FromResult(device);
            }
        });
        JSInterop.Mode = JSRuntimeMode.Loose;
        var cut = Render<DevicesBulkAction>();
        typeof(DevicesBulkAction).GetField("devices", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(cut.Instance, new List<DeviceBulk>
            {
                new() { Make = "Make", Model = "Model", SerialNumber = "One", Action = DeviceBulkAction.add },
                new() { Make = "Make", Model = "Model", SerialNumber = "Two", Action = DeviceBulkAction.add }
            });
        cut.Find("input[type=checkbox]").Change(true);

        cut.Find("button[title='Run actions on data']").Click();

        cut.WaitForAssertion(() => Assert.AreEqual(2, writes));
        Assert.AreEqual(1, graph.Calls, "An accepted batch must not reauthorize each device.");
        cut.Find("button[title='Run actions on data']").Click();
        cut.WaitForAssertion(() => Assert.AreEqual(2, graph.Calls));
        Assert.AreEqual(2, writes, "A later submission must not reuse acceptance of an earlier batch.");
        StringAssert.Contains(cut.Markup, "Update Errors");
    }

    [TestMethod]
    public async Task BulkDownloadDeniesLostMembershipAndLookupFailuresBeforeReadingDevices()
    {
        var (clock, graph, _) = ConfigureMembership();
        var tag = new DeviceTag();
        var reads = 0;
        var devices = new StubIDeviceDBService
        {
            GetDevicesByTagAsyncString = _ =>
            {
                reads++;
                return Task.FromResult(new List<Device>());
            }
        };
        var tags = new StubIDeviceTagDBService { GetDeviceTagAsyncString = _ => Task.FromResult(tag) };
        var controller = new BulkDeviceController(devices, tags,
            NullLogger<BulkDeviceController>.Instance, Services.GetRequiredService<IAuthorizationService>(),
            Services.GetRequiredService<IUserMembershipService>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = User(GroupId) } }
        };
        Assert.IsInstanceOfType<FileContentResult>(await controller.Download(tag.Id.ToString()));
        clock.Advance(TimeSpan.FromMinutes(15));
        graph.Failure = new HttpRequestException("Graph unavailable");
        var failure = (ObjectResult)await controller.Download(tag.Id.ToString());
        Assert.AreEqual(StatusCodes.Status503ServiceUnavailable, failure.StatusCode);
        Assert.AreEqual(UserMembershipService.LookupFailedMessage, failure.Value);
        graph.Failure = null;
        graph.Groups = new HashSet<string>();
        var loss = (ObjectResult)await controller.Download(tag.Id.ToString());
        Assert.AreEqual(StatusCodes.Status403Forbidden, loss.StatusCode);
        Assert.AreEqual(UserMembershipService.AccessChangedMessage, loss.Value);
        Assert.AreEqual(1, reads);
    }

    [TestMethod]
    public async Task HelpRemainsFreeOfMembershipWarningsAfterLookupFailure()
    {
        var (_, graph, membership) = ConfigureMembership();
        graph.Failure = new HttpRequestException("Insufficient privileges");
        await membership.GetMembershipAsync(User());
        Assert.AreEqual(UserMembershipService.LookupFailedMessage, membership.Notification);
        ComponentFactories.AddStub<NavMenu>();
        ComponentFactories.AddStub<LoginDisplay>();
        ComponentFactories.AddStub<MaintenanceBanner>();
        Services.AddSingleton<IReleaseNotesService>(new HelpContent());
        Services.AddSingleton<IFaqService>(new HelpContent());
        Services.AddSingleton<HelpNotificationService>();
        Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        Services.AddScoped<ProtectedLocalStorage>();
        JSInterop.Mode = JSRuntimeMode.Loose;

        var layout = Render<MainLayout>(parameters => parameters.Add(page => page.Body, builder =>
        {
            builder.OpenComponent<Help>(0);
            builder.CloseComponent();
        }));

        StringAssert.Contains(layout.Markup, "Recent Updates");
        Assert.DoesNotContain(UserMembershipService.LookupFailedMessage, layout.Markup);
        Assert.AreEqual(0, layout.FindComponents<MembershipNotification>().Count);
        Assert.AreEqual(1, graph.Calls, "Help must not request membership verification.");
    }

    [TestMethod]
    public void SystemStatusLookupFailureAppearsOnlyInSharedNotification()
    {
        var (_, graph, _) = ConfigureMembership();
        graph.Failure = new HttpRequestException("Insufficient privileges");
        var counterQueries = 0;
        Services.AddSingleton<IDeviceTagDBService>(new StubIDeviceTagDBService());
        Services.AddSingleton<IDeviceDBService>(new StubIDeviceDBService());
        Services.AddSingleton<ICorpIdDBService>(new StubICorpIdDBService
        {
            GetCorpIDCounterAsync = () =>
            {
                counterQueries++;
                return Task.FromResult<CorpIDCounter?>(new CorpIDCounter(2500));
            }
        });
        var page = Render<DelegationStation.Pages.SystemStatus>();

        page.WaitForAssertion(() =>
            Assert.AreEqual(UserMembershipService.LookupFailedMessage, page.Find("[role=alert]").TextContent));
        Assert.AreEqual(1, page.FindAll("[role=alert]").Count);
        Assert.AreEqual(0, page.FindAll("dl").Count, "Unverified status must not render placeholder counts.");
        Assert.AreEqual(0, counterQueries);
    }

    [TestMethod]
    public async Task NotificationDistinguishesConfirmedLossFromLookupFailure()
    {
        var (clock, graph, membership) = ConfigureMembership();
        var cut = Render<MembershipNotification>();
        await cut.InvokeAsync(() => membership.GetMembershipAsync(User()));
        clock.Advance(TimeSpan.FromMinutes(15));
        graph.Groups = new HashSet<string>();
        await cut.InvokeAsync(() => membership.GetMembershipAsync(User()));
        cut.WaitForAssertion(() => Assert.AreEqual(UserMembershipService.AccessChangedMessage, cut.Find("[role=alert]").TextContent));
        clock.Advance(TimeSpan.FromMinutes(15));
        graph.Failure = new HttpRequestException("Graph unavailable");
        await cut.InvokeAsync(() => membership.GetMembershipAsync(User()));
        cut.WaitForAssertion(() => Assert.AreEqual(UserMembershipService.LookupFailedMessage, cut.Find("[role=alert]").TextContent));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RoleSaveRechecksExpiredAdminMembership(bool failLookup)
    {
        var (clock, graph, _) = ConfigureMembership();
        var role = new Role { Name = "Existing role" };
        var writes = 0;
        Services.AddSingleton<IRoleDBService>(new StubIRoleDBService
        {
            GetRoleAsyncString = _ => Task.FromResult(role),
            AddOrUpdateRoleAsyncRole = value =>
            {
                writes++;
                return Task.FromResult(value);
            }
        });
        var cut = Render<RoleEdit>(parameters => parameters.Add(page => page.Id, role.Id.ToString()));
        clock.Advance(TimeSpan.FromMinutes(15));
        graph.Groups = new HashSet<string>();
        if (failLookup) graph.Failure = new HttpRequestException("Graph unavailable");

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.IsTrue(graph.Calls >= 2));
        Assert.AreEqual(0, writes);
    }

    private (TestClock Clock, MembershipGraph Graph, IUserMembershipService Membership) ConfigureMembership()
    {
        var auth = this.AddAuthorization();
        auth.SetAuthorized("Test user");
        auth.SetClaims(new Claim("tid", Tenant), new Claim("oid", UserId),
            new Claim("http://schemas.microsoft.com/identity/claims/objectidentifier", UserId),
            new Claim(ClaimTypes.Role, GroupId));
        var clock = new TestClock();
        var graph = new MembershipGraph { Groups = new HashSet<string> { GroupId } };
        var cache = new MemoryCache(new MemoryCacheOptions());
        Services.AddSingleton<IMemoryCache>(cache);
        var membership = Create(graph, cache, clock);
        Services.AddSingleton<IUserMembershipService>(membership);
        Services.AddSingleton(Configuration());
        Services.AddAuthorizationCore(options => options.AddPolicy("DelegationStationAdmin",
            policy => policy.Requirements.Add(new AdminGroupRequirement())));
        Services.AddScoped<IAuthorizationService, DefaultAuthorizationService>();
        Services.AddScoped<IAuthorizationPolicyProvider, DefaultAuthorizationPolicyProvider>();
        Services.AddScoped<IAuthorizationHandler, DelegationAuthorizationHandler>();
        return (clock, graph, membership);
    }

    private sealed class HelpContent : IReleaseNotesService, IFaqService
    {
        public IReadOnlyList<ReleaseNote> ReleaseNotes => Array.Empty<ReleaseNote>();
        public string CurrentVersion => "0";
        public IReadOnlyList<FaqItem> FaqItems => Array.Empty<FaqItem>();
    }

    private sealed class TestEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "Tests";
        public string EnvironmentName { get; set; } = "Testing";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
