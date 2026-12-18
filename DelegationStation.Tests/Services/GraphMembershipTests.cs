using System.Net;
using System.Text;
using System.Text.Json;
using DelegationStation.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Graph;
using Microsoft.Graph.Models.ODataErrors;
using Microsoft.Kiota.Abstractions.Authentication;

namespace DelegationStation.Tests.Services;

[TestClass]
public class GraphMembershipTests
{
    [TestMethod]
    public async Task MembershipRequestsOnlySecurityEnabledGroupsAndReturnsIds()
    {
        var calls = 0;
        using var http = new HttpClient(new GraphResponseHandler(request =>
        {
            calls++;
            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual("/v1.0/users/test/getMemberGroups", request.RequestUri!.AbsolutePath);
            Assert.IsFalse(request.Headers.Contains("ConsistencyLevel"));
            using var body = JsonDocument.Parse(request.Content!.ReadAsStream());
            Assert.IsTrue(body.RootElement.GetProperty("securityEnabledOnly").GetBoolean());
            return """{"value":["00000000-0000-0000-0000-000000000001","00000000-0000-0000-0000-000000000002","00000000-0000-0000-0000-000000000001"]}""";
        }));
        var graph = new GraphService(new GraphServiceClient(http, new AnonymousAuthenticationProvider()),
            NullLogger<GraphService>.Instance);

        var groups = await graph.GetUserSecurityGroupsAsync("test");

        CollectionAssert.AreEquivalent(new[] { "00000000-0000-0000-0000-000000000001", "00000000-0000-0000-0000-000000000002" }, groups.ToArray());
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("""{"value":[""]}""")]
    [DataRow("""{"value":["invalid"]}""")]
    [DataRow("""{"value":["00000000-0000-0000-0000-000000000001",null]}""")]
    public async Task IncompleteMembershipIsRejected(string response)
    {
        using var incompleteHttp = new HttpClient(new GraphResponseHandler(_ => response));
        var incomplete = new GraphService(new GraphServiceClient(incompleteHttp, new AnonymousAuthenticationProvider()),
            NullLogger<GraphService>.Instance);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => incomplete.GetUserSecurityGroupsAsync("test"));

    }

    [TestMethod]
    public async Task EmptyMembershipIsValid()
    {
        using var http = new HttpClient(new GraphResponseHandler(_ => """{"value":[]}"""));
        var graph = new GraphService(new GraphServiceClient(http, new AnonymousAuthenticationProvider()),
            NullLogger<GraphService>.Instance);
        Assert.AreEqual(0, (await graph.GetUserSecurityGroupsAsync("test")).Count);
    }

    [TestMethod]
    [DataRow(400, "Directory_ResultSizeLimitExceeded")]
    [DataRow(403, "Authorization_RequestDenied")]
    public async Task GraphErrorsPropagateRatherThanBecomingEmptyMembership(int status, string code)
    {
        using var http = new HttpClient(new GraphResponseHandler(
            _ => JsonSerializer.Serialize(new { error = new { code, message = "Membership lookup failed" } }), (HttpStatusCode)status));
        var graph = new GraphService(new GraphServiceClient(http, new AnonymousAuthenticationProvider()),
            NullLogger<GraphService>.Instance);
        var error = await Assert.ThrowsExactlyAsync<ODataError>(() => graph.GetUserSecurityGroupsAsync("test"));
        Assert.AreEqual(code, error.Error!.Code);
    }

    private sealed class GraphResponseHandler(Func<HttpRequestMessage, string> response, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(response(request), Encoding.UTF8, "application/json")
            });
    }
}
