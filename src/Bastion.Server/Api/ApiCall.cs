using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Api;

/// <summary>Eine Datei, die mitkommt oder zurückgeht.</summary>
public sealed record ApiFile(string Name, string ContentType, Stream Content);

/// <summary>Antwort der API, noch unabhängig davon, ob sie über REST oder über MCP hinausgeht.</summary>
public sealed record ApiResult(int Status, JsonNode? Json, ApiFile? File = null)
{
    public bool Ok => Status is >= 200 and < 300;
    public static ApiResult Fail(int status, string error) => new(status, new JsonObject { ["ok"] = false, ["error"] = Languages.Texts.Say(error) });
}

/// <summary>Was ein Aufruf ändern würde, ohne ihn auszuführen (ab 0.94.0, für den Plan des MCP-Servers). Nur bei Funktionen, die Fehlendes aus dem jetzigen Stand ergänzen.</summary>
public sealed class ApiPreview
{
    public sealed record Change(string Field, JsonNode? Before, JsonNode? After);
    public List<Change> Changes { get; } = [];
    internal void Add(string field, JsonNode? before, JsonNode? after) => Changes.Add(new(field, before?.DeepClone(), after?.DeepClone()));
}

/// <summary>Merkt sich, dass eine Anfrage aus Bastion selbst kommt, und nimmt auf, was die Seite geantwortet hat.</summary>
public sealed class InnerCall
{
    private static readonly object Key = new();

    /// <summary>Die Seite auch zeichnen, um ihre Formulare zu lesen.</summary>
    public bool Render { get; init; }
    public IActionResult? Result { get; set; }
    public PageModel? Page { get; set; }
    public ModelStateDictionary? State { get; set; }

    public void Attach(HttpContext http) => http.Items[Key] = this;
    /// <summary>Nur Bastion selbst kann das setzen, von außen kommt niemand an die Items einer Anfrage.</summary>
    public static InnerCall? Of(HttpContext http) => http.Items.TryGetValue(Key, out var call) ? call as InnerCall : null;
}

/// <summary>Statt eine Seite zu zeichnen oder weiterzuleiten, reicht dieser Filter das Ergebnis an die API zurück.</summary>
public sealed class InnerResultFilter : IAsyncAlwaysRunResultFilter
{
    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        if (InnerCall.Of(context.HttpContext) is not { } call) { await next(); return; }
        (call.Result, call.Page, call.State) = (context.Result, context.Controller as PageModel, context.ModelState);
        if (context.Result is JsonResult or FileResult or ObjectResult or ContentResult || context.Result is PageResult && call.Render) await next();
        else context.Cancel = true;
    }
}

/// <summary>
/// Prüft das Formular-Token wie immer, außer bei Aufrufen, die Bastion selbst gebaut hat. Wer die API benutzt, hat sich mit einem Key ausgewiesen, den kein Browser von
/// sich aus mitschickt. Bei einer Anmeldung über das Cookie prüft die API das Token vorher selbst (<see cref="ApiEndpoints"/>).
/// </summary>
public sealed class InnerAntiforgery(IAntiforgery inner) : IAntiforgery
{
    public AntiforgeryTokenSet GetAndStoreTokens(HttpContext http) => inner.GetAndStoreTokens(http);
    public AntiforgeryTokenSet GetTokens(HttpContext http) => inner.GetTokens(http);
    public void SetCookieTokenAndHeader(HttpContext http) => inner.SetCookieTokenAndHeader(http);
    public Task<bool> IsRequestValidAsync(HttpContext http) => InnerCall.Of(http) is null ? inner.IsRequestValidAsync(http) : Task.FromResult(true);
    public async Task ValidateRequestAsync(HttpContext http)
    {
        if (InnerCall.Of(http) is not null) return;
        try { await inner.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { Errors.ErrorScope.Because("Das Formular-Token passt nicht mehr.", Errors.ErrorFact.OldForm); throw; }
    }
}

/// <summary>Nimmt eine Antwort auf. Große Dateien liegen auf der Platte statt im Speicher.</summary>
internal sealed class SpoolStream : Stream
{
    private const int InMemory = 1024 * 1024;
    private Stream _inner = new MemoryStream();

    private Stream For(int more)
    {
        if (_inner is not MemoryStream small || small.Length + more <= InMemory) return _inner;
        _inner = new FileStream(Path.Combine(Path.GetTempPath(), "bastion-api-" + Guid.NewGuid().ToString("N")), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        small.Position = 0;
        small.CopyTo(_inner);
        small.Dispose();
        return _inner;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => true;
    public override long Length => _inner.Length;
    public override long Position { get => _inner.Position; set => _inner.Position = value; }
    public override void Flush() => _inner.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);
    public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _inner.ReadAsync(buffer, cancellationToken);
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => _inner.ReadAsync(buffer, offset, count, cancellationToken);
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    public override void SetLength(long value) => _inner.SetLength(value);
    public override void Write(byte[] buffer, int offset, int count) => For(count).Write(buffer, offset, count);
    public override void Write(ReadOnlySpan<byte> buffer) => For(buffer.Length).Write(buffer);
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => For(buffer.Length).WriteAsync(buffer, cancellationToken);
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => For(count).WriteAsync(buffer, offset, count, cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing) _inner.Dispose();
        base.Dispose(disposing);
    }
}
