using System.Net;
using Bastion.Agent;
using Bastion.Agent.Services;
using Bastion.Server;
using Bastion.Server.Agents;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Bastion.Tests;

/// <summary>Haupt- und zweite Adresse des Servers und wie der Agent dazwischen wechselt (ab 0.113.0).</summary>
public class AddressTests
{
    [Theory]
    [InlineData("https://RMM.example.de/", "https://rmm.example.de")]
    [InlineData(" rmm.example.de:443 ", "https://rmm.example.de")]
    [InlineData("https://rmm.example.de:8443", "https://rmm.example.de:8443")]
    [InlineData("http://localhost:8080", "http://localhost:8080")]
    [InlineData("https://bücher.example", "https://xn--bcher-kva.example")]
    public void ReadsAddresses(string given, string wanted) => Assert.Equal((wanted, null), ServerAddresses.Clean(given));

    [Theory]
    [InlineData("http://rmm.example.de")]
    [InlineData("https://rmm.example.de/pfad")]
    [InlineData("https://rmm.example.de?x=1")]
    [InlineData("https://ich:geheim@rmm.example.de")]
    [InlineData("ftp://rmm.example.de")]
    [InlineData("https://")]
    public void RefusesOtherText(string given)
    {
        var (url, error) = ServerAddresses.Clean(given);
        Assert.Null(url);
        Assert.NotNull(error);
    }

    [Fact]
    public void EmptyIsNoError() => Assert.Equal((null, null), ServerAddresses.Clean("  "));

    /// <summary>Dieselben Werte prüft address_test.go beim Agent für Linux und macOS.</summary>
    [Fact]
    public void ProofIsTheSameEverywhere()
        => Assert.Equal("f8000ee5a21654edfe18cb4626ac064486582609730ae029428908ba223ce314",
            ServerProof.Of(ServerProof.KeyOf("geheim"), "00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff", "https://rmm.example.de"));

    [Fact]
    public void ServerStoresTheKeyOfTheProof() => Assert.Equal(ServerProof.KeyOf("geheim"), Bastion.Server.Auth.SecretHasher.Hash("geheim"));

    [Fact]
    public void WhoComesOverTheSecondAddressStaysThere()
    {
        var options = new BastionOptions { PublicUrl = "https://rmm.example.de", SecondUrl = "https://zwei.example.de" };
        static HttpRequest Over(string host) { var http = new DefaultHttpContext(); http.Request.Scheme = "https"; http.Request.Host = new(host); return http.Request; }
        Assert.Equal("https://zwei.example.de", PublicServerUrl.Here(options, Over("ZWEI.example.de:443")));
        Assert.Equal("https://rmm.example.de", PublicServerUrl.Here(options, Over("rmm.example.de")));
        Assert.Equal("https://rmm.example.de", PublicServerUrl.Here(options, Over("192.0.2.1")));
        Assert.Equal("https://192.0.2.1", PublicServerUrl.Here(new(), Over("192.0.2.1")));
        Assert.Equal("https://rmm.example.de", PublicServerUrl.Resolve(Options.Create(options), Over("zwei.example.de")).Url);
    }

    /// <summary>Solange niemand etwas festgelegt hat, darf kein Agent von sich aus umziehen, etwa vom eigenen Netz ins Internet.</summary>
    [Fact]
    public void AgentsHearNothingUntilSomethingIsSaved()
    {
        var addresses = new ServerAddresses(Options.Create(new BastionOptions { PublicUrl = "https://rmm.example.de/" }), null!);
        Assert.Equal("https://rmm.example.de", addresses.Main);
        Assert.Null(addresses.Offer);
        Assert.True(addresses.Knows("https://RMM.example.de/"));
        Assert.False(addresses.Knows("https://boese.example"));
        Assert.False(addresses.Knows(""));
    }

    // ---- Agent ----

    private sealed class Listener : IDisposable
    {
        private readonly HttpListener _http = new();
        public string Url { get; }
        public Listener(string secret)
        {
            using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0)) { probe.Start(); Url = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}"; }
            _http.Prefixes.Add(Url + "/");
            _http.Start();
            _ = Task.Run(async () =>
            {
                while (_http.IsListening)
                {
                    var c = await _http.GetContextAsync();
                    var q = c.Request.QueryString;
                    var ok = c.Request.Url!.AbsolutePath == AgentProtocol.ProofPath && c.Request.Headers[AgentProtocol.AgentSecretHeader] is null;
                    c.Response.StatusCode = ok ? 200 : 404;
                    if (ok) c.Response.OutputStream.Write(System.Text.Encoding.UTF8.GetBytes(ServerProof.Of(ServerProof.KeyOf(secret), q["nonce"]!, q["address"]!)));
                    c.Response.Close();
                }
            });
        }
        public void Dispose() => _http.Close();
    }

    [Fact]
    public async Task AgentTakesTheOtherAddressOnlyWithProof()
    {
        using var mine = new Listener("geheim");
        using var other = new Listener("anderes");
        var folder = Directory.CreateTempSubdirectory("bastion-address-");
        try
        {
            var options = Options.Create(new AgentOptions { DataDirectory = folder.FullName, AllowInsecureHttp = true });
            var store = new AgentStateStore(options, NullLogger<AgentStateStore>.Instance);
            var book = new AddressBook(store, options, new ServerCertificateValidator(options), NullLogger<AddressBook>.Instance);
            var ct = CancellationToken.None;
            store.Save(new(Guid.NewGuid(), "geheim", "http://127.0.0.1:1/", "schlüssel"));

            book.Learn(new("0.113.0", "fremder", Addresses: [other.Url]));
            Assert.Null(store.Load()!.Addresses);
            book.Learn(new("0.113.0", "schlüssel", Addresses: [other.Url, mine.Url, "ftp://falsch"]));
            var state = store.Load()!;
            Assert.Equal([other.Url, mine.Url], state.Addresses);
            Assert.True(AddressBook.Knows(state, mine.Url + "/"));
            Assert.False(AddressBook.Knows(state, "http://127.0.0.1:2"));

            Assert.True(await book.ProvesAsync(state, mine.Url, ct));
            Assert.False(await book.ProvesAsync(state, other.Url, ct));

            await book.MissedAsync(state, state, ct);
            Assert.Same(state, book.Target(state));
            await book.MissedAsync(state, state, ct);
            var next = book.Target(state);
            Assert.Equal(mine.Url, next.ServerUrl);
            Assert.Equal("http://127.0.0.1:1/", store.Load()!.ServerUrl); // erst mit der Verbindung gespeichert
            Assert.Same(state, book.Target(state));
            book.Arrived(next);
            Assert.Equal(mine.Url, store.Load()!.ServerUrl);

            Assert.False(await book.RejectedAsync(store.Load()!, next, ct)); // sonst antwortet niemand mit Nachweis
            Assert.True(await book.RejectedAsync(state with { ServerUrl = mine.Url }, state with { ServerUrl = other.Url }, ct));

            // Ein Server ohne Einstellung ändert nichts.
            book.Learn(new("0.112.0", "schlüssel"));
            Assert.Equal(2, store.Load()!.Addresses!.Count);
        }
        finally { folder.Delete(true); }
    }
}

public class CommunityPaceTests
{
    /// <summary>Ohne Token erlaubt GitHub 60 Anfragen je Stunde. Je Liste und Durchgang ist es eine.</summary>
    [Theory]
    [InlineData(5, 1, 5)]
    [InlineData(5, 2, 5)]
    [InlineData(5, 20, 40)]
    [InlineData(60, 20, 60)]
    [InlineData(5, 0, 5)]
    public void ManyCollectionsSlowDown(int minutes, int free, int wanted) => Assert.Equal(TimeSpan.FromMinutes(wanted), Bastion.Server.Community.CommunitySettings.Pace(minutes, free));
}
