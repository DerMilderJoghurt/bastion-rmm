using System.Net;
using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Helpers;
using Anthropic.Models.Beta.Messages;

namespace Bastion.Server.Ai;

/// <param name="Extra">Was der Anbieter beim nächsten Mal unverändert zurückhaben will, etwa Gemini.</param>
public sealed record AiCall(string Id, string Name, JsonObject? Args, JsonNode? Extra = null);

/// <summary>Eine Nachricht im Gespräch, für alle Anbieter gleich.</summary>
/// <param name="Role">user, assistant oder tool</param>
/// <param name="Raw">Antwort im Wortlaut des Anbieters. Gilt nur, solange dieselbe Frage läuft, und wird nicht gespeichert.</param>
public sealed record AiMessage(string Role, string Text, IReadOnlyList<AiCall>? Calls = null, string? CallId = null, bool Failed = false)
{
    public object? Raw { get; init; }
    /// <summary>Bilder und PDF-Dateien zu einer Frage. Textdateien stehen schon im Text.</summary>
    public IReadOnlyList<AiAttachment> Files { get; init; } = [];
}

public sealed record AiTool(string Name, string About, JsonObject Schema);
/// <param name="Cut">Die Antwort war zu lang und bricht ab.</param>
public sealed record AiTurn(AiMessage Message, long Input, long Output, bool Cut = false, string? Refused = null)
{
    /// <summary>So viele der gelesenen Tokens kamen aus dem Zwischenspeicher des Anbieters.</summary>
    public long Cached { get; init; }
    /// <summary>Der Anbieter hat zwischendurch angehalten, etwa bei einer langen Suche, und will mit demselben Gespräch weitermachen.</summary>
    public bool Paused { get; init; }
    /// <summary>Seiten, auf die sich die Antwort nach einer Internetsuche beruft.</summary>
    public IReadOnlyList<(string Title, string Url)> Sources { get; init; } = [];
}
public sealed record AiQuestion(string Model, string System, IReadOnlyList<AiMessage> Messages, IReadOnlyList<AiTool> Tools, bool Web = false)
{
    /// <summary>Die Platzhalter des Chats. Fehlen sie, gelten eigene nur für diese Frage.</summary>
    public AiMask? Mask { get; init; }
}

/// <summary>
/// Spricht mit den KI-Anbietern (ab 0.113.0). Claude über das SDK von Anthropic, OpenAI über „Responses“ und alle anderen über „Chat Completions“.
/// Schlüssel und Inhalte stehen nie im Log, deshalb läuft der HttpClient ohne Protokoll.
/// </summary>
public sealed class AiClient(IHttpClientFactory clients, AiStore store, AiNames names)
{
    public const string HttpClientName = "ai";

    /// <summary>Diese Anbieter suchen selbst im Internet, wenn das Modell es für nötig hält.</summary>
    public static bool CanSearch(Data.AiProviderEntity provider) => provider.Template is "claude" or "openai";

    /// <summary>Quellen aus einer Antwort, jede Seite einmal.</summary>
    internal static List<(string, string)> SourcesOf(IEnumerable<JsonNode?> notes) => [.. notes.OfType<JsonObject>().Select(n => (Title: Word(n["title"]), Url: Word(n["url"])))
        .Where(n => Uri.TryCreate(n.Url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps)).DistinctBy(n => n.Url).Take(10).Select(n => (n.Title.Length > 0 ? n.Title : n.Url, n.Url))];
    /// <summary>Lokale Modelle denken auf schwacher Hardware lange nach.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(15);
    private const int MaxAnswer = 32_000;
    private static readonly JsonSerializerOptions Plain = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static void Configure(HttpClient http) => http.Timeout = Timeout.InfiniteTimeSpan;

    /// <param name="said">Bekommt den Text, während er entsteht.</param>
    private const string Hidden = "Namen von Kunden und Personen sowie IP- und E-Mail-Adressen stehen hier als Platzhalter wie Kunde_1, Benutzer_2, IP_3 und Mail_4. Schreib sie genau so, auch in Aufrufen und Skripten. Bastion setzt überall die echten Werte ein, der Benutzer sieht nur diese. Erwähne die Platzhalter nicht und frag nicht nach den echten Werten.";

    /// <summary>Stellt die Frage. Verbirgt der Anbieter Kundendaten, passiert das hier, damit kein Weg daran vorbeiführt.</summary>
    public async Task<AiTurn> AskAsync(Data.AiProviderEntity provider, AiQuestion question, Func<string, Task> said, CancellationToken ct)
    {
        if (!AiStore.Read(provider).Hide) return await SendAsync(provider, question, said, ct);
        var mask = question.Mask ?? new(await names.GetAsync(ct));
        var flow = new AiMask.Flow(mask, said);
        var turn = await SendAsync(provider, question with { System = $"{mask.Hide(question.System)}\n\n{Texts.Say(Hidden)}", Messages = [.. question.Messages.Select(mask.Hide)] }, flow.AddAsync, ct);
        await flow.EndAsync();
        return turn with { Message = mask.Show(turn.Message), Sources = [.. turn.Sources.Select(s => (mask.Show(s.Title), s.Url))] };
    }

    private async Task<AiTurn> SendAsync(Data.AiProviderEntity provider, AiQuestion question, Func<string, Task> said, CancellationToken ct)
    {
        var (config, template) = (AiStore.Read(provider), AiTemplate.Of(provider.Template));
        var key = store.Open(config);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Patience);
        try
        {
            return template.Kind switch
            {
                AiKinds.Claude => await ClaudeAsync(config, key, question, said, limit.Token),
                AiKinds.Responses => await ResponsesAsync(config, key, question, said, limit.Token),
                _ => await ChatAsync(config, key, template.Usage, question, said, limit.Token),
            };
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) { throw new AiException("Der Anbieter hat zu lange nicht geantwortet.", ex); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or AnthropicIOException) { throw new AiException("Der Anbieter ist nicht erreichbar. Prüf die Adresse und ob der Server von Bastion dorthin kommt.", ex); }
        catch (AnthropicApiException ex) { throw Refused((int)ex.StatusCode, ex.ResponseBody, key, ex); }
        catch (Exception ex) when (ex is JsonException or AnthropicException or InvalidOperationException or FormatException) { throw new AiException("Mit der Antwort des Anbieters kann Bastion nichts anfangen. Passt die Adresse zur Art des Anbieters?", ex); }
    }

    /// <summary>Welche Modelle der Anbieter anbietet.</summary>
    public async Task<IReadOnlyList<string>> ModelsAsync(AiTemplate template, string address, string key, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address.TrimEnd('/') + (template.Kind == AiKinds.Claude ? "/v1/models?limit=1000" : "/models"));
            if (template.Kind == AiKinds.Claude) { request.Headers.Add("x-api-key", key); request.Headers.Add("anthropic-version", "2023-06-01"); }
            else if (key.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await clients.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            var text = await ReadAsync(response, 4 * 1024 * 1024, limit.Token);
            if (!response.IsSuccessStatusCode) throw Refused((int)response.StatusCode, text, key);
            var list = (JsonNode.Parse(text) as JsonObject)?["data"] as JsonArray ?? [];
            // Google stellt „models/“ davor, nimmt den Namen aber auch ohne.
            return [.. list.Select(m => Word((m as JsonObject)?["id"])).Select(m => m.StartsWith("models/", StringComparison.Ordinal) ? m[7..] : m).Where(m => m.Length is > 0 and <= 200).Distinct().Order(StringComparer.OrdinalIgnoreCase).Take(1000)];
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) { throw new AiException("Der Anbieter hat zu lange nicht geantwortet.", ex); }
        catch (HttpRequestException ex) { throw new AiException("Der Anbieter ist nicht erreichbar. Prüf die Adresse und ob der Server von Bastion dorthin kommt.", ex); }
        catch (Exception ex) when (ex is JsonException or FormatException) { throw new AiException("Mit der Antwort des Anbieters kann Bastion nichts anfangen. Passt die Adresse zur Art des Anbieters?", ex); }
    }

    // ---- Fehler ----
    internal static AiException Refused(int status, string? body, string key, Exception? inner = null)
    {
        var told = "";
        try
        {
            var error = JsonNode.Parse(body ?? "") is JsonArray { Count: > 0 } list ? list[0]?["error"] : (JsonNode.Parse(body ?? "") as JsonObject)?["error"];
            told = error is JsonObject o ? Word(o["message"]) : Word(error);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        if (key.Length > 0) told = told.Replace(key, "…", StringComparison.Ordinal);
        told = told.ReplaceLineEndings(" ").Trim();
        // Manche Anbieter wiederholen im Fehler einen Teil des Schlüssels.
        if (status is 401 or 403) return new("Der Anbieter lehnt den Schlüssel ab oder erlaubt ihm dieses Modell nicht.", inner);
        var text = status switch
        {
            404 => "Der Anbieter kennt das Modell oder die Adresse nicht.",
            402 => "Beim Anbieter ist kein Guthaben mehr.",
            413 => "Das Gespräch ist für dieses Modell zu lang. Fang ein neues an.",
            429 => "Der Anbieter bremst gerade oder das Guthaben ist verbraucht. Versuch es gleich noch einmal.",
            >= 500 => "Beim Anbieter ist ein Fehler aufgetreten. Versuch es gleich noch einmal.",
            _ => $"Der Anbieter hat die Anfrage abgelehnt ({status}).",
        };
        return new(told.Length == 0 ? text : $"{Texts.Say(text)} {(told.Length > 300 ? told[..300] + "…" : told)}", inner);
    }

    private static string Word(JsonNode? node) => node is JsonValue v ? v.ToString() : "";
    private static long Count(JsonNode? node) => node is JsonValue v && v.TryGetValue(out long n) ? n : 0;

    /// <summary>Angaben eines Aufrufs. null, wenn das Modell kein gültiges JSON geliefert hat.</summary>
    internal static JsonObject? Args(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        try { return JsonNode.Parse(text) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static async Task<string> ReadAsync(HttpResponseMessage response, int max, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[max];
        var n = await stream.ReadAtLeastAsync(buffer, max, false, ct);
        return Encoding.UTF8.GetString(buffer, 0, n);
    }

    private async IAsyncEnumerable<JsonObject> StreamAsync(string address, string key, JsonObject body, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = new StringContent(body.ToJsonString(Plain), Encoding.UTF8, "application/json") };
        if (key.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.Accept.ParseAdd("text/event-stream");
        using var response = await clients.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw Refused((int)response.StatusCode, await ReadAsync(response, 64 * 1024, ct), key);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        await foreach (var item in SseParser.Create(stream).EnumerateAsync(ct))
        {
            if (item.Data is "" or "[DONE]") continue;
            if (JsonNode.Parse(item.Data) is JsonObject one)
            {
                if (one["error"] is JsonObject error) throw Refused(error["code"] is JsonValue c && c.TryGetValue(out int code) ? code : 400, one.ToJsonString(), key);
                yield return one;
            }
        }
    }

    private static string Url(AiAttachment f) => $"data:{f.Type};base64,{Convert.ToBase64String(f.Data)}";

    // ---- Was ein Modell kann ----
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (AiSkills Skills, DateTime At)> _skills = new();

    /// <summary>Ob ein Modell Bilder und PDF-Dateien versteht. Sagt der Anbieter nichts dazu, gilt es als möglich, und seine Antwort zeigt es.</summary>
    public async Task<AiSkills> SkillsAsync(Data.AiProviderEntity provider, string model, CancellationToken ct)
    {
        var (config, template) = (AiStore.Read(provider), AiTemplate.Of(provider.Template));
        if (template.Kind is AiKinds.Claude or AiKinds.Responses) return AiSkills.All;
        if (template.Key == "gemini") return new(true, false);
        var name = $"{config.Address}|{model}";
        if (_skills.TryGetValue(name, out var known) && known.At > DateTime.UtcNow.AddMinutes(-30)) return known.Skills;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        bool? images = null;
        var pdf = false;
        try
        {
            var root = config.Address.TrimEnd('/');
            var bare = root.EndsWith("/v1", StringComparison.Ordinal) ? root[..^3] : root;
            var key = store.Open(config);
            switch (template.Key)
            {
                case "ollama":
                    images = (await JsonAsync(HttpMethod.Post, bare + "/api/show", key, new() { ["model"] = model }, limit.Token))?["capabilities"] is JsonArray can ? can.Any(c => Word(c) == "vision") : null;
                    break;
                case "lmstudio":
                    images = One(await JsonAsync(HttpMethod.Get, bare + "/api/v0/models", key, null, limit.Token), model)?["type"] is JsonValue type ? type.ToString() == "vlm" : null;
                    break;
                case "openrouter":
                    images = One(await JsonAsync(HttpMethod.Get, root + "/models", key, null, limit.Token), model)?["architecture"]?["input_modalities"] is JsonArray takes ? takes.Any(c => Word(c) == "image") : null;
                    // PDF-Dateien liest OpenRouter selbst, egal mit welchem Modell.
                    pdf = true;
                    break;
                case "mistral":
                    images = One(await JsonAsync(HttpMethod.Get, root + "/models", key, null, limit.Token), model)?["capabilities"]?["vision"] is JsonValue sees && sees.TryGetValue(out bool yes) ? yes : null;
                    break;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException or AiException || ex is OperationCanceledException && !ct.IsCancellationRequested) { return new(true, pdf); }
        var skills = new AiSkills(images ?? true, pdf);
        if (_skills.Count > 500) _skills.Clear();
        _skills[name] = (skills, DateTime.UtcNow);
        return skills;
    }

    private static JsonObject? One(JsonObject? list, string model) => (list?["data"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(m => Word(m["id"]) == model);

    private async Task<JsonObject?> JsonAsync(HttpMethod method, string address, string key, JsonObject? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, address);
        if (body is not null) request.Content = new StringContent(body.ToJsonString(Plain), Encoding.UTF8, "application/json");
        if (key.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await clients.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        return response.IsSuccessStatusCode ? JsonNode.Parse(await ReadAsync(response, 8 * 1024 * 1024, ct)) as JsonObject : null;
    }

    // ---- Chat Completions ----
    internal static JsonObject ChatBody(AiQuestion q, bool usage)
    {
        var messages = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = q.System });
        foreach (var m in q.Messages)
        {
            if (m.Role == "tool") { messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = m.CallId, ["content"] = m.Text }); continue; }
            var one = new JsonObject { ["role"] = m.Role, ["content"] = m.Files.Count == 0 ? m.Text : new JsonArray([.. m.Files.Select(f => f.Kind == Data.AiFileEntity.Image
                ? new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = Url(f) } }
                : new JsonObject { ["type"] = "file", ["file"] = new JsonObject { ["filename"] = f.Name, ["file_data"] = Url(f) } }), new JsonObject { ["type"] = "text", ["text"] = m.Text }]) };
            if (m.Calls is { Count: > 0 } calls)
                one["tool_calls"] = new JsonArray([.. calls.Select(c =>
                {
                    var call = new JsonObject { ["id"] = c.Id, ["type"] = "function", ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = (c.Args ?? []).ToJsonString(Plain) } };
                    if (c.Extra is not null) call["extra_content"] = c.Extra.DeepClone();
                    return call;
                })]);
            messages.Add(one);
        }
        var body = new JsonObject { ["model"] = q.Model, ["messages"] = messages, ["stream"] = true };
        if (usage) body["stream_options"] = new JsonObject { ["include_usage"] = true };
        if (q.Tools.Count > 0) body["tools"] = new JsonArray([.. q.Tools.Select(t => new JsonObject { ["type"] = "function", ["function"] = new JsonObject { ["name"] = t.Name, ["description"] = t.About, ["parameters"] = t.Schema.DeepClone() } })]);
        return body;
    }

    private async Task<AiTurn> ChatAsync(AiConfig config, string key, bool usage, AiQuestion q, Func<string, Task> said, CancellationToken ct)
    {
        var text = new StringBuilder();
        var parts = new SortedDictionary<int, (string Id, string Name, StringBuilder Args, JsonNode? Extra)>();
        var (input, cached, output, end) = (0L, 0L, 0L, "");
        await foreach (var piece in StreamAsync(config.Address.TrimEnd('/') + "/chat/completions", key, ChatBody(q, usage), ct))
        {
            if (piece["usage"] is JsonObject used) (input, cached, output) = (Count(used["prompt_tokens"]), Count((used["prompt_tokens_details"] as JsonObject)?["cached_tokens"]), Count(used["completion_tokens"]));
            if ((piece["choices"] as JsonArray)?.FirstOrDefault() is not JsonObject choice) continue;
            if (Word(choice["finish_reason"]) is { Length: > 0 } reason) end = reason;
            if (choice["delta"] is not JsonObject delta) continue;
            if (Word(delta["content"]) is { Length: > 0 } more) { text.Append(more); await said(more); }
            foreach (var call in (delta["tool_calls"] as JsonArray ?? []).OfType<JsonObject>())
            {
                // Manche schicken jeden Aufruf in einem Stück und ohne Nummer.
                var id = Word(call["id"]);
                var at = call["index"] is JsonValue i && i.TryGetValue(out int n) ? n : id.Length > 0 && parts.All(p => p.Value.Id != id) ? parts.Count : Math.Max(0, parts.Count - 1);
                if (id.Length > 0 && parts.TryGetValue(at, out var there) && there.Id.Length > 0 && there.Id != id) at = parts.Keys.Max() + 1;
                var now = parts.GetValueOrDefault(at, ("", "", new(), null));
                if (id.Length > 0) now.Item1 = id;
                if (call["function"] is JsonObject function)
                {
                    if (Word(function["name"]) is { Length: > 0 } name) now.Item2 = name;
                    now.Item3.Append(function["arguments"] is JsonObject whole ? whole.ToJsonString() : Word(function["arguments"]));
                }
                if (call["extra_content"] is { } extra) now.Item4 = extra.DeepClone();
                parts[at] = now;
            }
        }
        var calls = parts.Values.Where(p => p.Name.Length > 0).Select(p => new AiCall(p.Id.Length > 0 ? p.Id : "call_" + Guid.NewGuid().ToString("N")[..12], p.Name, Args(p.Args.ToString()), p.Extra)).ToList();
        return new(new("assistant", text.ToString(), end == "length" ? null : calls), input, output, end == "length", end == "content_filter" ? "" : null) { Cached = cached };
    }

    // ---- Responses ----
    internal static JsonObject ResponsesBody(AiQuestion q)
    {
        var input = new JsonArray();
        foreach (var m in q.Messages)
        {
            // Was das Modell in dieser Frage selbst gesagt hat, geht unverändert zurück, auch seine Überlegungen.
            if (m.Raw is JsonArray raw) { foreach (var item in raw) input.Add(item?.DeepClone()); continue; }
            if (m.Role == "tool") { input.Add(new JsonObject { ["type"] = "function_call_output", ["call_id"] = m.CallId, ["output"] = m.Text }); continue; }
            if (m.Files.Count > 0)
                input.Add(new JsonObject { ["role"] = m.Role, ["content"] = new JsonArray([.. m.Files.Select(f => f.Kind == Data.AiFileEntity.Image
                    ? new JsonObject { ["type"] = "input_image", ["image_url"] = Url(f), ["detail"] = "auto" }
                    : new JsonObject { ["type"] = "input_file", ["filename"] = f.Name, ["file_data"] = Url(f) }), new JsonObject { ["type"] = "input_text", ["text"] = m.Text }]) });
            else if (m.Text.Length > 0) input.Add(new JsonObject { ["role"] = m.Role, ["content"] = m.Text });
            foreach (var c in m.Calls ?? []) input.Add(new JsonObject { ["type"] = "function_call", ["call_id"] = c.Id, ["name"] = c.Name, ["arguments"] = (c.Args ?? []).ToJsonString(Plain) });
        }
        var body = new JsonObject { ["model"] = q.Model, ["instructions"] = q.System, ["input"] = input, ["stream"] = true, ["store"] = false };
        if (q.Tools.Count > 0) body["tools"] = new JsonArray([.. q.Tools.Select(t => new JsonObject { ["type"] = "function", ["name"] = t.Name, ["description"] = t.About, ["parameters"] = t.Schema.DeepClone(), ["strict"] = false })]);
        if (q.Web) (body["tools"] as JsonArray ?? (JsonArray)(body["tools"] = new JsonArray())!).Add(new JsonObject { ["type"] = "web_search" });
        return body;
    }

    private async Task<AiTurn> ResponsesAsync(AiConfig config, string key, AiQuestion q, Func<string, Task> said, CancellationToken ct)
    {
        JsonObject? done = null;
        await foreach (var piece in StreamAsync(config.Address.TrimEnd('/') + "/responses", key, ResponsesBody(q), ct))
            switch (Word(piece["type"]))
            {
                case "response.output_text.delta" or "response.refusal.delta": await said(Word(piece["delta"])); break;
                case "response.completed" or "response.incomplete": done = piece["response"] as JsonObject; break;
                case "response.failed": throw Refused(400, (piece["response"] as JsonObject)?.ToJsonString(), key);
                case "error": throw Refused(400, new JsonObject { ["error"] = new JsonObject { ["message"] = Word(piece["message"]) } }.ToJsonString(), key);
            }
        if (done is null) throw new AiException("Der Anbieter hat mitten in der Antwort aufgehört. Versuch es noch einmal.");
        return FromResponse(done);
    }

    internal static AiTurn FromResponse(JsonObject done)
    {
        var items = done["output"] as JsonArray ?? [];
        var texts = items.OfType<JsonObject>().Where(i => Word(i["type"]) == "message").SelectMany(i => (i["content"] as JsonArray ?? []).OfType<JsonObject>()).Select(c => Word(c["text"] ?? c["refusal"]));
        var calls = items.OfType<JsonObject>().Where(i => Word(i["type"]) == "function_call").Select(i => new AiCall(Word(i["call_id"]), Word(i["name"]), Args(Word(i["arguments"])))).ToList();
        var cut = Word(done["status"]) == "incomplete";
        var used = done["usage"] as JsonObject;
        return new(new("assistant", string.Concat(texts), cut ? null : calls) { Raw = items.DeepClone() }, Count(used?["input_tokens"]), Count(used?["output_tokens"]), cut, cut && Word(done["incomplete_details"]?["reason"]) == "content_filter" ? "" : null) { Sources = SourcesOf(items.OfType<JsonObject>().SelectMany(i => (i["content"] as JsonArray ?? []).OfType<JsonObject>()).SelectMany(c => c["annotations"] as JsonArray ?? [])), Cached = Count((used?["input_tokens_details"] as JsonObject)?["cached_tokens"]) };
    }

    // ---- Claude ----
    /// <summary>Lehnt eines dieser Modelle eine harmlose Frage zur Sicherheit ab, antwortet bei Anthropic gleich ein anderes.</summary>
    private static bool HasFallback(string model) => new[] { "claude-fable-5-1", "claude-fable-5-2", "claude-opus-5", "claude-sonnet-5-5", "claude-sonnet-5-6" }.Any(m => model.StartsWith(m, StringComparison.Ordinal));

    internal static MessageCreateParams ClaudeParams(AiQuestion q)
    {
        var messages = new List<BetaMessageParam>();
        for (var i = 0; i < q.Messages.Count; i++)
        {
            var m = q.Messages[i];
            if (m.Role == "tool")
            {
                // Alle Ergebnisse einer Runde gehören in eine Nachricht.
                var results = new List<BetaContentBlockParam>();
                for (; i < q.Messages.Count && q.Messages[i].Role == "tool"; i++) results.Add(new BetaToolResultBlockParam { ToolUseID = q.Messages[i].CallId!, Content = q.Messages[i].Text.Length > 0 ? q.Messages[i].Text : "–", IsError = q.Messages[i].Failed });
                i--;
                messages.Add(new BetaUserMessageParam { Content = results });
                continue;
            }
            if (m.Role == "user" && m.Files.Count > 0)
            {
                List<BetaContentBlockParam> parts = [.. m.Files.Select(f => f.Kind == Data.AiFileEntity.Image
                    ? new BetaContentBlockParam(new BetaImageBlockParam { Source = new BetaBase64ImageSource { Data = Convert.ToBase64String(f.Data), MediaType = f.Type switch { "image/png" => MediaType.ImagePng, "image/gif" => MediaType.ImageGif, "image/webp" => MediaType.ImageWebP, _ => MediaType.ImageJpeg } } })
                    : new BetaContentBlockParam(new BetaRequestDocumentBlock { Source = new BetaBase64PdfSource { Data = Convert.ToBase64String(f.Data) }, Title = f.Name }))];
                if (m.Text.Trim().Length > 0) parts.Add(new BetaTextBlockParam { Text = m.Text });
                messages.Add(new BetaUserMessageParam { Content = parts });
                continue;
            }
            if (m.Role == "user") { messages.Add(new BetaUserMessageParam { Content = m.Text }); continue; }
            if (m.Raw is IReadOnlyList<BetaContentBlock> blocks) { messages.Add(new BetaAssistantMessageParam { Content = blocks.Select(b => new BetaContentBlockParam(b.Json)).ToList() }); continue; }
            var own = new List<BetaContentBlockParam>();
            if (m.Text.Trim().Length > 0) own.Add(new BetaTextBlockParam { Text = m.Text });
            foreach (var c in m.Calls ?? []) own.Add(new BetaToolUseBlockParam { ID = c.Id, Name = c.Name, Input = Fields(c.Args ?? []) });
            if (own.Count > 0) messages.Add(new BetaAssistantMessageParam { Content = own });
        }
        var fallback = HasFallback(q.Model);
        var tools = q.Tools.Select(t => new BetaToolUnion(new BetaTool { Name = t.Name, Description = t.About, InputSchema = InputSchema.FromRawUnchecked(Fields(t.Schema)) })).ToList();
        // Die einfache Fassung läuft mit allen Modellen und ohne Programmcode beim Anbieter.
        if (q.Web) tools.Add(new BetaToolUnion(new BetaWebSearchTool20250305 { MaxUses = 5 }));
        var ask = new MessageCreateParams
        {
            Model = q.Model, MaxTokens = MaxAnswer, System = q.System, Messages = messages, Tools = tools,
            // Die Anleitung und das Gespräch bis hier kommen bei jeder Runde wieder.
            CacheControl = new BetaCacheControlEphemeral(),
        };
        return fallback ? ask with { Betas = ["server-side-fallback-2026-07-01"], Fallbacks = new Default() } : ask;
    }

    private static Dictionary<string, JsonElement> Fields(JsonObject o) => o.ToDictionary(p => p.Key, p => JsonSerializer.SerializeToElement(p.Value));

    private async Task<AiTurn> ClaudeAsync(AiConfig config, string key, AiQuestion q, Func<string, Task> said, CancellationToken ct)
    {
        using var client = new AnthropicClient { ApiKey = key, BaseUrl = config.Address, HttpClient = clients.CreateClient(HttpClientName), Timeout = Patience };
        var whole = new BetaMessageContentAggregator();
        await foreach (var piece in client.Beta.Messages.CreateStreaming(ClaudeParams(q), ct).CollectAsync(whole).WithCancellation(ct))
            if (piece.TryPickContentBlockDelta(out var delta) && delta.Delta.TryPickText(out var more)) await said(more.Text);
        return FromClaude(whole.Message());
    }

    internal static AiTurn FromClaude(BetaMessage done)
    {
        var text = new StringBuilder();
        var calls = new List<AiCall>();
        foreach (var block in done.Content)
            if (block.TryPickText(out var said)) text.Append(said.Text);
            else if (block.TryPickToolUse(out var use)) calls.Add(new(use.ID, use.Name, JsonNode.Parse(JsonSerializer.Serialize(use.Input)) as JsonObject));
        var stop = done.StopReason?.Raw();
        var used = done.Usage;
        return new(new("assistant", text.ToString(), stop == "tool_use" ? calls : null) { Raw = done.Content }, used.InputTokens + (used.CacheReadInputTokens ?? 0) + (used.CacheCreationInputTokens ?? 0), used.OutputTokens,
            stop is "max_tokens" or "model_context_window_exceeded", stop == "refusal" ? "" : null) { Cached = used.CacheReadInputTokens ?? 0, Paused = stop == "pause_turn", Sources = SourcesOf(done.Content.SelectMany(b => JsonNode.Parse(b.Json.GetRawText())?["citations"] as JsonArray ?? [])) };
    }
}
