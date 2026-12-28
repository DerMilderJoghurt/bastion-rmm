using System.Net;
using System.Security.Claims;
using Bastion.Server.Errors;
using Bastion.Server.Languages;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Bastion.Tests;

public class ErrorLogTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 23, 0, 0, TimeSpan.Zero);
    private static ErrorFact Fact(int status = 500, string address = "/cockpit", Exception? ex = null, string who = "tina", string message = "", int minutes = 0, string source = ErrorSources.Request)
        => ErrorFact.Of(source, status, "GET", address, ex, "", message, new(ErrorWho.User, who), Now.AddMinutes(minutes));
    private static PostgresException Postgres(string state) => new("value too long", "ERROR", "ERROR", state);

    [Theory]
    [InlineData("X-Bastion-Agent-Secret: Zm9vYmFyMTIzNDU2")]
    [InlineData("Host=postgres;Username=bastion;Password=Zm9vYmFyMTIzNDU2;Port=5432")]
    [InlineData("{\"password\":\"Zm9vYmFyMTIzNDU2\"}")]
    [InlineData("Kennwort = Zm9vYmFyMTIzNDU2")]
    [InlineData("Authorization: Bearer Zm9vYmFyMTIzNDU2")]
    [InlineData("GET https://rmm.example/download?key=Zm9vYmFyMTIzNDU2")]
    [InlineData("Key bst_Zm9vYmFyMTIzNDU2 abgelehnt")]
    [InlineData("Zugang ghp_Zm9vYmFyMTIzNDU2")]
    [InlineData("Wert Zm9vYmFyMTIzNDU2Zm9vYmFyMTIzNDU2Zm9v war falsch")]
    public void Secrets_never_reach_the_log(string text)
    {
        var masked = ErrorSecrets.Mask(text);
        Assert.DoesNotContain("Zm9vYmFyMTIzNDU2", masked);
        Assert.Contains(ErrorSecrets.Hidden, masked);
        Assert.DoesNotContain("Zm9vYmFyMTIzNDU2", Fact(ex: new InvalidOperationException(text), message: text, address: "/x").ToString());
    }

    [Theory]
    [InlineData("   at Bastion.Server.Agents.AgentHub.ReportInventoryWithAVeryLongMethodName123(InventoryDto inventory)")]
    [InlineData("Gerät 0a1b2c3d-1111-2222-3333-444455556666 gibt es nicht")]
    [InlineData("22001: value too long for type character varying(200)")]
    public void What_helps_to_find_the_error_stays(string text) => Assert.Equal(text, ErrorSecrets.Mask(text));

    [Fact]
    public void Null_characters_and_half_characters_are_dropped()
    {
        Assert.Equal("ab", ErrorSecrets.Clip("a\0b", 10));
        Assert.Equal(5, ErrorSecrets.Clip("0123456789", 5).Length);
        Assert.DoesNotContain(ErrorSecrets.Clip("abc\U0001F600def", 5), char.IsSurrogate);
        Assert.DoesNotContain('\0', Fact(ex: new InvalidOperationException("a\0b")).Detail);
    }

    [Fact]
    public void Same_errors_share_a_line_whoever_ran_into_them()
    {
        var one = Fact(ex: Postgres("22001"), who: "tina");
        Assert.Equal(one.Fingerprint, Fact(ex: Postgres("22001"), who: "jonas", minutes: 5).Fingerprint);
        Assert.NotEqual(one.Fingerprint, Fact(ex: Postgres("23505")).Fingerprint);
        Assert.NotEqual(one.Fingerprint, Fact(ex: Postgres("22001"), address: "/login").Fingerprint);
        Assert.NotEqual(one.Fingerprint, Fact(ex: Postgres("22001"), status: 503).Fingerprint);

        var log = new ErrorLog();
        log.Add(one); log.Add(Fact(ex: Postgres("22001"), who: "jonas", minutes: 5));
        var waiting = Assert.Single(log.Take()).Value;
        Assert.Equal((2, Now, Now.AddMinutes(5)), (waiting.Count, waiting.FirstUtc, waiting.Last.AtUtc));
        Assert.Equal(["jonas", "tina"], waiting.Who.Select(w => w.Name));
        Assert.Empty(log.Take());
    }

    [Fact]
    public void The_log_never_holds_more_than_a_hundred_and_drops_the_oldest()
    {
        Assert.Equal(100, ErrorLog.Max);
        var log = new ErrorLog();
        for (var i = 0; i < 130; i++) log.Add(Fact(address: "/a" + i, minutes: i));
        var all = log.Take();
        Assert.Equal(100, all.Count);
        Assert.Equal("/a30", all.Values.MinBy(w => w.Last.AtUtc)!.Last.Address);
        // Ließ es sich nicht speichern, kommt es wieder dazu und bleibt trotzdem bei hundert.
        log.Add(Fact(address: "/a129", minutes: 200));
        log.Add(Fact(address: "/neu", minutes: 201));
        log.Return(all);
        all = log.Take();
        Assert.Equal((100, 2L), (all.Count, all.Values.Single(w => w.Last.Address == "/a129").Count));
        var off = new ErrorLog(off: true);
        off.Add(Fact());
        Assert.Empty(off.Take());
    }

    [Theory]
    [InlineData(200, "/", false)]
    [InlineData(302, "/", false)]
    [InlineData(400, "/", true)]
    [InlineData(401, "/", false)]
    [InlineData(403, "/", true)]
    [InlineData(404, "/", false)]
    [InlineData(429, "/login", true)]
    [InlineData(500, "/", true)]
    [InlineData(599, "/", true)]
    [InlineData(502, "/tunnel/abc", false)]
    [InlineData(503, "/healthz", false)]
    public void Only_real_errors_count(int status, string path, bool counts) => Assert.Equal(counts, ErrorRequests.Counts(status, path));

    [Theory]
    [InlineData("/devices/{id:guid}", "/devices/0a1b", "/devices/…")]
    [InlineData("api/agent/files/{token:regex(^[[a-z]]{{3}}$)}/get", "/x", "/api/agent/files/…/get")]
    [InlineData(null, "/install/geheimes-token", "/install/…")]
    [InlineData(null, "/Zm9vYmFyMTIzNDU2Zm9vYmFyMTIz", "/…")]
    public void Addresses_carry_no_ids_and_no_tokens(string? pattern, string path, string address) => Assert.Equal(address, ErrorRequests.AddressOf(pattern, path));

    [Fact]
    public void A_request_becomes_an_entry()
    {
        var http = new DefaultHttpContext();
        http.Request.Method = "POST"; http.Request.Path = "/settings/access"; http.Request.QueryString = new("?handler=Block&key=geheim");
        http.Response.StatusCode = 302; http.Response.Headers.Location = "/forbidden?ReturnUrl=%2Fsettings";
        http.User = new(new ClaimsIdentity([new(ClaimTypes.Name, "tina")], "test"));
        var scope = ErrorScope.Begin();
        ErrorScope.Because("Recht „Einstellungen“"); ErrorScope.Because("Zweiter Grund");
        scope.End();
        var fact = ErrorRequests.Read(http, scope, null)!;
        Assert.Equal((403, "POST", "/settings/…?handler=Block", "Recht „Einstellungen“", "tina"), (fact.Status, fact.Method, fact.Address, fact.Message, fact.Who.Name));
        Assert.DoesNotContain("geheim", fact.Detail);

        (http.Response.StatusCode, http.Response.Headers.Location) = (200, default);
        Assert.Null(ErrorRequests.Read(http, ErrorScope.Begin(), null));
        Assert.Null(ErrorRequests.Read(http, ErrorScope.Begin(), new OperationCanceledException()));
        Assert.Equal(500, ErrorRequests.Read(http, ErrorScope.Begin(), new InvalidOperationException("x"))!.Status);
        Assert.Equal(413, ErrorRequests.Read(http, ErrorScope.Begin(), new BadHttpRequestException("x", 413))!.Status);
        // Grund und Ende gehören zur Anfrage, danach sammelt niemand mehr.
        Assert.Null(scope is var done && ErrorScope.Current == done ? done : null);
    }

    [Fact]
    public void Who_it_was_names_key_and_address()
    {
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:203.0.113.24");
        Assert.Equal(new ErrorWho(ErrorWho.Ip, "203.0.113.24"), ErrorRequests.WhoIs(http));
        http.User = new(new ClaimsIdentity([new(ClaimTypes.Name, Bastion.Server.Api.ApiKeys.UserPrefix + "Büro"), new(UserAccess.ApiKeyClaim, Guid.NewGuid().ToString())], "test"));
        Assert.Equal("API-Key „Büro“", ErrorTexts.Who(ErrorRequests.WhoIs(http)));

        var many = Enumerable.Range(0, 50).Select(i => new ErrorWho(ErrorWho.User, "u" + i)).ToList();
        var merged = ErrorWho.Merge([new(ErrorWho.User, "u7")], many);
        Assert.Equal((ErrorWho.Max, "u7", 1), (merged.Count, merged[0].Name, merged.Count(w => w.Name == "u7")));
        Assert.Equal(merged, ErrorWho.Parse(ErrorWho.Json(merged)));
        Assert.Empty(ErrorWho.Parse("kaputt"));
    }

    [Fact]
    public void Server_log_entries_count_only_with_a_reason()
    {
        Assert.True(ErrorLogProvider.Listens("Bastion.Server.Agents.AgentHub"));
        Assert.True(ErrorLogProvider.Listens("Microsoft.Extensions.Hosting.Internal.Host"));
        Assert.False(ErrorLogProvider.Listens("Microsoft.EntityFrameworkCore.Database.Command"));
        Assert.False(ErrorLogProvider.Listens(typeof(ErrorLogWriter).FullName!));

        var log = new ErrorLog();
        using var provider = new ErrorLogProvider(log);
        var logger = provider.CreateLogger("Bastion.Server.Vulnerabilities.VulnFeeds");
        ErrorScope.Begin().End();
        logger.LogInformation(new InvalidOperationException("x"), "nur zur Kenntnis");
        logger.LogWarning("ohne Ausnahme");
        logger.LogWarning(new OperationCanceledException(), "beendet");
        Assert.Empty(log.Take());
        logger.LogWarning(new HttpRequestException("weg"), "Liste {Name} laden", "a");
        logger.LogWarning(new HttpRequestException("weg"), "Liste {Name} laden", "b");
        logger.LogError("Sicherung gescheitert");
        var all = log.Take().Values.ToList();
        Assert.Equal([1L, 2L], all.Select(w => w.Count).Order());
        Assert.All(all, w => Assert.Equal(ErrorSources.Task, w.Last.Source));
    }

    [Fact]
    public async Task Errors_in_agent_messages_name_the_device()
    {
        var (log, device) = (new ErrorLog(), Guid.NewGuid());
        var filter = new ErrorHubFilter(log, Microsoft.Extensions.Logging.Abstractions.NullLogger<ErrorHubFilter>.Instance);
        var caller = new Bastion.Server.Demo.DemoHub.Connection(device);
        await filter.WatchAsync(caller, "ReportSensors", () => Task.CompletedTask);
        await Assert.ThrowsAsync<OperationCanceledException>(() => filter.WatchAsync(caller, "ReportSensors", () => throw new OperationCanceledException()));
        Assert.Empty(log.Take());
        // Wer den Fehler selbst abfängt und protokolliert, steht einmal da und nicht doppelt.
        using var provider = new ErrorLogProvider(log);
        await Assert.ThrowsAsync<PostgresException>(() => filter.WatchAsync(caller, "ReportInventory", async () =>
        {
            await Task.Yield();
            provider.CreateLogger("Bastion.Server.Agents.AgentHub").LogError(Postgres("22001"), "Inventar von {AgentId} abgelehnt", device);
            throw Postgres("22001");
        }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => filter.WatchAsync(caller, "ReportSensors", () => throw new InvalidOperationException("x")));
        var all = log.Take().Values.ToList();
        Assert.Equal(["ReportInventory", "ReportSensors"], all.Select(w => w.Last.Address).Order());
        Assert.All(all, w => Assert.Equal((1L, ErrorSources.Agent, ErrorWho.Device, (Guid?)device), (w.Count, w.Last.Source, w.Last.Who.Kind, w.Last.Who.Id)));
    }

    /// <summary>Beim Aktualisieren der Agents trennen sich viele mitten in einer Meldung. Als Fehler des Servers darf das nicht im Log stehen.</summary>
    [Fact]
    public async Task A_device_that_disconnects_during_a_message_is_no_error()
    {
        var log = new ErrorLog();
        var filter = new ErrorHubFilter(log, Microsoft.Extensions.Logging.Abstractions.NullLogger<ErrorHubFilter>.Instance);
        var caller = new Gone();
        await filter.WatchAsync(caller, "ReportChecks", () => throw new TaskCanceledException());
        await Assert.ThrowsAsync<InvalidOperationException>(() => filter.WatchAsync(caller, "ReportChecks", () => throw new InvalidOperationException("x")));
        Assert.Empty(log.Take());
    }

    private sealed class Gone : Microsoft.AspNetCore.SignalR.HubCallerContext
    {
        public override string ConnectionId => "x";
        public override string? UserIdentifier => null;
        public override System.Security.Claims.ClaimsPrincipal? User => null;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override Microsoft.AspNetCore.Http.Features.IFeatureCollection Features { get; } = new Microsoft.AspNetCore.Http.Features.FeatureCollection();
        public override CancellationToken ConnectionAborted => new(true);
        public override void Abort() { }
    }

    private static ServerErrorEntity Entry(ErrorFact f) => new() { Source = f.Source, Status = f.Status, Method = f.Method, Address = f.Address, Exception = f.Exception, Code = f.Code, Message = f.Message, Detail = f.Detail };

    [Fact]
    public void Every_error_is_explained_in_plain_words_and_both_languages()
    {
        List<ErrorFact> facts = [.. Enumerable.Range(400, 200).Select(s => Fact(s)), Fact(400, "/api/v1/devices"), Fact(source: ErrorSources.Agent), Fact(0, source: ErrorSources.Task), Fact(0, ex: new InvalidOperationException(), source: ErrorSources.Task),
            .. new[] { "22001", "22021", "22P05", "23505", "23503", "40001", "40P01", "53100", "53300", "57014", "57P01", "08006", "42P01", "42703", "XX000" }.Select(c => Fact(ex: Postgres(c))),
            .. new Exception[] { new AntiforgeryValidationException("x"), new DbUpdateConcurrencyException("x"), new NpgsqlException("x"), new NpgsqlException("x", new IOException()), new HttpRequestException("x"), new TimeoutException(), new TaskCanceledException("x", new TimeoutException()),
                new UnauthorizedAccessException(), new IOException(), new System.Text.Json.JsonException(), new BadHttpRequestException("x", 400), new InvalidOperationException() }.Select(ex => Fact(ex is BadHttpRequestException ? 400 : 500, ex: ex))];
        foreach (var said in facts.Select(f => ErrorTexts.Of(Entry(f))).Distinct())
            foreach (var text in new[] { said.Title, said.Text, said.Advice })
            {
                Assert.NotEmpty(text);
                Assert.True(LanguageStore.Known.Contains(text), "Fehlt in en.json: " + text);
            }
        // Ein Gerät ist mitten im Auftrag weggegangen: Mit dem Datenträger des Servers hat das nichts zu tun.
        Assert.Equal("Die Verbindung zu einem Gerät ist abgebrochen", ErrorTexts.Of(Entry(Fact(0, ex: new IOException("Connection 'x1' disconnected.")))).Title);
        Assert.Equal("Die Datenbank war nicht erreichbar", ErrorTexts.Of(Entry(Fact(ex: Postgres("57P01")))).Title);
        // Der Code der Datenbank steht oft in einer Hülle.
        Assert.Equal("Ein Wert ist zu lang für die Datenbank", ErrorTexts.Of(Entry(Fact(ex: new DbUpdateException("x", Postgres("22001"))))).Title);
        Assert.Equal(("500", "bad", "warn", "Absturz"), (ErrorTexts.StatusOf(Entry(Fact())), ErrorTexts.Badge(Entry(Fact())), ErrorTexts.Badge(Entry(Fact(429))), ErrorTexts.StatusOf(Entry(Fact(0, ex: new InvalidOperationException())))));
    }

    [Fact]
    public void The_right_is_its_own_and_deleting_is_logged()
    {
        Assert.Contains(Permissions.All, p => p.Key == Permissions.ErrorsView);
        Assert.False(new EffectiveAccess([(Permissions.DevicesView, null)]).HasGlobal(Permissions.ErrorsView));
        var page = File.ReadAllText(Path.Combine(RepoRoot(), "src/Bastion.Server/Pages/About.cshtml.cs"));
        // Vier Handler lesen oder löschen im Protokoll, jeder prüft selbst.
        Assert.Equal(4, page.Split("HasGlobal(Permissions.ErrorsView").Length - 2);
        Assert.Equal(2, page.Split("HasGlobal(Permissions.ErrorsViewDelete)").Length - 1);
        foreach (var action in new[] { "errors.delete", "errors.clear" }) Assert.Contains($"\"{action}\"", page);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "BastionRmm.slnx"))) dir = dir.Parent;
        return dir.FullName;
    }
}
