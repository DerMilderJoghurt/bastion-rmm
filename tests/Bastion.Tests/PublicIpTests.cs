using System.Net;
using Bastion.Agent.Platform;
using Bastion.Server.Agents;
using Bastion.Server.Data;

namespace Bastion.Tests;

public class PublicIpTests
{
    private sealed class Fake(Func<string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.Host);
            return Task.FromResult(answer(request.RequestUri.Host));
        }
    }

    private static HttpResponseMessage Text(string s) => new(HttpStatusCode.OK) { Content = new StringContent(s) };

    [Theory]
    [InlineData("203.0.113.7\n", "203.0.113.7")]
    [InlineData("2001:db8::1", null)]
    [InlineData("1", null)]
    [InlineData("<html>Fehler</html>", null)]
    [InlineData("", null)]
    public void Only_a_complete_ipv4_counts(string answer, string? expected) => Assert.Equal(expected, PublicIpLookup.Parse(answer));

    [Fact]
    public async Task Next_service_when_one_fails()
    {
        var fake = new Fake(host => host switch
        {
            "ident.me" => throw new HttpRequestException("aus"),
            "api.ipify.org" => Text("<html>Wartung</html>"),
            _ => Text("203.0.113.7\n"),
        });
        Assert.Equal("203.0.113.7", await PublicIpLookup.FindAsync(new HttpClient(fake), PublicIpLookup.Services, CancellationToken.None));
        Assert.Equal(["ident.me", "api.ipify.org", "icanhazip.com"], fake.Asked);
    }

    [Fact]
    public async Task First_answer_is_enough_and_none_is_no_error()
    {
        var first = new Fake(_ => Text("203.0.113.7"));
        Assert.Equal("203.0.113.7", await PublicIpLookup.FindAsync(new HttpClient(first), PublicIpLookup.Services, CancellationToken.None));
        Assert.Equal(["ident.me"], first.Asked);
        var none = new Fake(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        Assert.Null(await PublicIpLookup.FindAsync(new HttpClient(none), PublicIpLookup.Services, CancellationToken.None));
    }

    [Theory]
    [InlineData("192.168.10.5", "203.0.113.7", "203.0.113.7")]
    [InlineData("198.51.100.4", "203.0.113.7", "198.51.100.4")]
    [InlineData("192.168.10.5", null, null)]
    public void Address_seen_by_the_server_wins(string remote, string? asked, string? expected)
        => Assert.Equal(expected, DeviceOverview.PublicIpOf(new AgentEntity { LastRemoteIp = remote, PublicIp = asked }));
}
