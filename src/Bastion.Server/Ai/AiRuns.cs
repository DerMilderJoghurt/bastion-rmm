using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Json;
using Bastion.Server.Api;

namespace Bastion.Server.Ai;

/// <summary>Eine Antwort, die gerade entsteht. Sie läuft auf dem Server, egal ob noch jemand zusieht.</summary>
public sealed class AiRun(Guid chat, Guid user, CancellationToken stopping, TimeProvider time)
{
    private readonly Lock _lock = new();
    private readonly List<(long After, string Line)> _events = [];
    private TaskCompletionSource _more = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(stopping);

    public Guid Chat => chat;
    public Guid User => user;
    public CancellationToken Token => _stop.Token;
    public DateTimeOffset? EndedUtc { get; private set; }
    /// <summary>Die zuletzt gespeicherte Nachricht. Wer die Unterhaltung danach öffnet, braucht nur, was seitdem kam.</summary>
    public long Saved { get; set; }

    public void Stop() { try { _stop.Cancel(); } catch (ObjectDisposedException) { } }

    public void Tell(object one)
    {
        var line = JsonSerializer.Serialize(one, JsonSerializerOptions.Web);
        lock (_lock) { _events.Add((Saved, line)); Wake(); }
    }

    public void End()
    {
        lock (_lock) { EndedUtc = time.GetUtcNow(); Wake(); }
    }

    private void Wake() { var old = _more; _more = new(TaskCreationOptions.RunContinuationsAsynchronously); old.TrySetResult(); }

    /// <summary>Alles, was nach dieser Nachricht passiert ist, und danach alles Neue bis zum Ende.</summary>
    public async IAsyncEnumerable<string> FollowAsync(long after, [EnumeratorCancellation] CancellationToken ct)
    {
        for (var at = 0; ;)
        {
            List<(long After, string Line)> fresh;
            Task more;
            bool done;
            lock (_lock) { fresh = _events.GetRange(at, _events.Count - at); at = _events.Count; more = _more.Task; done = EndedUtc is not null; }
            foreach (var (seen, line) in fresh) if (seen >= after) yield return line;
            if (done) yield break;
            await more.WaitAsync(ct);
        }
    }
}

/// <summary>Was die Seitenleiste meldet: Eine Antwort ist fertig, wartet auf eine Entscheidung oder ist gescheitert.</summary>
/// <param name="Kind">done, plan oder error</param>
public sealed record AiNews(string Key, Guid Chat, string Title, string Kind, DateTimeOffset At);

/// <summary>Laufende Antworten des KI-Chats (ab 0.113.0). Wer die Seite verlässt, bricht damit nichts ab, das macht nur „Stopp“.</summary>
public sealed class AiRuns(TimeProvider time, IHostApplicationLifetime life)
{
    /// <summary>So lange lässt sich eine fertige Antwort noch nachlesen, falls der Browser gerade dazwischen lädt.</summary>
    private static readonly TimeSpan Kept = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Told = TimeSpan.FromMinutes(15);
    private readonly ConcurrentDictionary<Guid, AiRun> _runs = new();
    private readonly ConcurrentDictionary<Guid, List<AiNews>> _news = new();

    public CancellationToken Stopping => life.ApplicationStopping;

    /// <summary>Zwei Antworten gleichzeitig brächten das Gespräch durcheinander.</summary>
    public AiRun Begin(Guid chat, Guid user)
    {
        foreach (var old in _runs.Values.Where(r => r.EndedUtc < time.GetUtcNow() - Kept)) _runs.TryRemove(KeyValuePair.Create(old.Chat, old));
        var run = new AiRun(chat, user, life.ApplicationStopping, time);
        while (!_runs.TryAdd(chat, run))
            if (_runs.TryGetValue(chat, out var other))
            {
                if (other.EndedUtc is null) throw new AiException("Hier läuft noch eine Antwort.");
                _runs.TryRemove(KeyValuePair.Create(chat, other));
            }
        return run;
    }

    public AiRun? Find(Guid chat) => _runs.TryGetValue(chat, out var run) && (run.EndedUtc is null || run.EndedUtc > time.GetUtcNow() - Kept) ? run : null;
    public bool Running(Guid chat) => _runs.TryGetValue(chat, out var run) && run.EndedUtc is null;
    public bool Busy(Guid user) => _runs.Values.Any(r => r.User == user && r.EndedUtc is null);

    public void Report(Guid user, AiNews news)
    {
        var list = _news.GetOrAdd(user, _ => []);
        lock (list) { list.RemoveAll(n => n.At < time.GetUtcNow() - Told); list.Add(news); }
    }

    public IReadOnlyList<AiNews> News(Guid user)
    {
        if (!_news.TryGetValue(user, out var list)) return [];
        lock (list) return [.. list.Where(n => n.At > time.GetUtcNow() - Told)];
    }

    /// <summary>
    /// Dieselbe Anmeldung ohne die Anfrage: Die ist weg, sobald der Browser weiterzieht. Rechte und Protokoll bleiben die des Benutzers.
    /// </summary>
    /// <param name="direct">Der Schalter „Änderungen ohne Rückfrage“ ist an.</param>
    internal static HttpContext Detached(HttpContext outer, IServiceProvider services, bool direct, CancellationToken ct)
    {
        var user = direct ? new ClaimsPrincipal(outer.User.Identities.Append(new ClaimsIdentity([new Claim(McpDirect.Claim, "1")]))) : outer.User;
        var http = new DefaultHttpContext { RequestServices = services, User = user, RequestAborted = ct, TraceIdentifier = outer.TraceIdentifier };
        (http.Connection.RemoteIpAddress, http.Connection.RemotePort, http.Connection.LocalIpAddress, http.Connection.LocalPort) = (outer.Connection.RemoteIpAddress, outer.Connection.RemotePort, outer.Connection.LocalIpAddress, outer.Connection.LocalPort);
        (http.Request.Scheme, http.Request.Host, http.Request.PathBase, http.Request.Protocol) = (outer.Request.Scheme, outer.Request.Host, outer.Request.PathBase, outer.Request.Protocol);
        http.Request.Headers.UserAgent = outer.Request.Headers.UserAgent.ToString();
        if (!direct) http.Items[McpTools.InChatKey] = true;
        return http;
    }
}
