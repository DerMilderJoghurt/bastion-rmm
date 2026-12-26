using System.Collections.Concurrent;
using System.Security.Cryptography;
using Bastion.Server.Auth;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Http.Features;

namespace Bastion.Server.Agents;

/// <summary>
/// Dateien, die ein Agent per SSH von einem Netzwerkgerät holt oder dorthin schickt (ab 0.83.0), etwa Sicherungen und Firmware. Sie liegen nur im Arbeitsspeicher und nur kurz.
/// Jede hat eine eigene Kennung, und nur der Agent, der den Auftrag bekommt, kommt an sie heran.
/// </summary>
public sealed class SshFiles(TimeProvider time)
{
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(10);

    private sealed record Ticket(Guid Agent, byte[]? Send, DateTimeOffset Until) { public byte[]? Received { get; set; } }

    private readonly ConcurrentDictionary<Guid, Ticket> _tickets = new();

    /// <summary>Schritt, der diese Datei zum Gerät schickt. Derselbe Inhalt darf für mehrere Geräte dienen.</summary>
    public SshStep Put(Guid agent, string path, byte[] content, int seconds = 120)
    {
        if (content.LongLength > SshSteps.MaxFile) throw new ArgumentException("Die Datei ist zu groß.", nameof(content));
        return new(SshSteps.Put, path, seconds, File: Open(agent, content), Sha256: Convert.ToHexStringLower(SHA256.HashData(content)));
    }

    /// <summary>Schritt, der eine Datei vom Gerät holt. Danach liefert <see cref="Take"/> den Inhalt.</summary>
    public SshStep Get(Guid agent, string path, int seconds = 120) => new(SshSteps.Get, path, seconds, File: Open(agent, null));

    /// <summary>Geholte Datei, null = nicht oder nicht vollständig angekommen. Gibt den Speicher frei, auch bei einem Schritt aus <see cref="Put"/>.</summary>
    public byte[]? Take(SshStep step, SshStepResult? result)
        => step.File is { } id && _tickets.TryRemove(id, out var ticket) && ticket.Received is { } content && result is { Error: null, Sha256: { } hash } && hash.Equals(Convert.ToHexStringLower(SHA256.HashData(content)), StringComparison.OrdinalIgnoreCase) ? content : null;

    private Guid Open(Guid agent, byte[]? send)
    {
        var now = time.GetUtcNow();
        foreach (var (old, ticket) in _tickets) if (ticket.Until < now) _tickets.TryRemove(old, out _);
        var id = Guid.NewGuid();
        _tickets[id] = new(agent, send, now + Keep);
        return id;
    }

    private Ticket? For(HttpContext http, Guid id) => _tickets.TryGetValue(id, out var ticket) && ticket.Until > time.GetUtcNow()
        && Guid.TryParse(http.User.FindFirst(AgentAuthenticationHandler.AgentIdClaim)?.Value, out var agent) && agent == ticket.Agent ? ticket : null;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(SshSteps.FilePath).RequireAuthorization(new Microsoft.AspNetCore.Authorization.AuthorizeAttribute { AuthenticationSchemes = AgentAuthenticationHandler.SchemeName });
        group.MapGet("{id:guid}", (Guid id, HttpContext http, SshFiles files) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return files.For(http, id)?.Send is { } content ? Results.Bytes(content, "application/octet-stream") : Results.NotFound();
        });
        group.MapPost("{id:guid}", (Delegate)ReceiveAsync);
    }

    private static async Task<IResult> ReceiveAsync(Guid id, HttpContext http, SshFiles files)
    {
        if (files.For(http, id) is not { Send: null, Received: null } ticket) return Results.NotFound();
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = SshSteps.MaxFile;
        using var content = new MemoryStream();
        await http.Request.Body.CopyToAsync(content, http.RequestAborted);
        if (content.Length > SshSteps.MaxFile) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        ticket.Received = content.ToArray();
        return Results.NoContent();
    }
}
