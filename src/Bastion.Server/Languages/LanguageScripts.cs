using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace Bastion.Server.Languages;

/// <summary>Hängt die Übersetzung in die Weboberfläche ein (ab 0.73.0): Sprache je Anfrage, Skripte in dieser Sprache und JSON.</summary>
public static class LanguageScripts
{
    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static void AddLanguages(this IServiceCollection services)
    {
        services.AddSingleton<LanguageStore>();
        // Skripte bekommen in der Adresse die Sprache dazu, damit der Browser sie getrennt merkt.
        var inner = services.Last(s => s.ServiceType == typeof(IFileVersionProvider));
        services.AddSingleton<IFileVersionProvider>(sp => new Versions((IFileVersionProvider)(inner.ImplementationInstance ?? inner.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, inner.ImplementationType!))));
        static void Add(JsonSerializerOptions o) => o.TypeInfoResolver = (o.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver()).WithAddedModifier(Texts.Translate);
        services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(o => Add(o.JsonSerializerOptions));
        services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(o => Add(o.SerializerOptions));
    }

    private sealed class Versions(IFileVersionProvider inner) : IFileVersionProvider
    {
        public string AddFileVersionToPath(PathString requestPathBase, string path)
        {
            var result = inner.AddFileVersionToPath(requestPathBase, path);
            var language = Texts.Current.Language;
            return language.IsGerman || !path.Split('?')[0].EndsWith(".js", StringComparison.Ordinal) ? result : $"{result}{(result.Contains('?') ? '&' : '?')}l={language.Code}-{language.Stamp}";
        }
    }

    /// <summary>Muss vor den statischen Dateien stehen.</summary>
    public static void UseLanguageScripts(this WebApplication app)
    {
        var store = app.Services.GetRequiredService<LanguageStore>();
        var versions = app.Services.GetRequiredService<IFileVersionProvider>();
        var done = new ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Query["l"] is not [{ Length: > 0 } wish] || !ctx.Request.Path.StartsWithSegments("/js", out var rest) || !HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)
                || store.Find(wish[..Math.Max(0, wish.LastIndexOf('-'))]) is not { IsGerman: false } language || app.Environment.WebRootFileProvider.GetFileInfo("/js" + rest) is not { Exists: true, IsDirectory: false } file) { await next(); return; }
            var tag = $"\"{language.Code}-{language.Stamp}-{file.LastModified.ToUnixTimeSeconds():x}-{file.Length:x}\"";
            ctx.Response.Headers.ETag = tag;
            ctx.Response.Headers.CacheControl = wish == $"{language.Code}-{language.Stamp}" && Web.PageDelivery.IsCurrent(ctx.Request, versions) ? Web.PageDelivery.Forever : "public, max-age=604800";
            if (ctx.Request.Headers.IfNoneMatch.ToString().Contains(tag, StringComparison.Ordinal)) { ctx.Response.StatusCode = StatusCodes.Status304NotModified; return; }
            if (!done.TryGetValue(rest + tag, out var body))
            {
                string source;
                using (var reader = new StreamReader(file.CreateReadStream())) source = await reader.ReadToEndAsync(ctx.RequestAborted);
                body = System.Text.Encoding.UTF8.GetBytes(Script(language, rest.Value!, source));
                // Nach einer neuen Sprachdatei braucht niemand mehr die alten Fassungen.
                if (done.Count > 2000) done.Clear();
                done[rest + tag] = body;
            }
            ctx.Response.ContentType = "text/javascript; charset=utf-8";
            ctx.Response.ContentLength = body.Length;
            if (HttpMethods.IsGet(ctx.Request.Method)) await ctx.Response.Body.WriteAsync(body, ctx.RequestAborted);
        });
    }

    public static string Script(Language language, string path, string source)
        => path == "/language.js" ? $"{source}\nbastionWords({JsonSerializer.Serialize(language.Entries, Relaxed)});\n" : ScriptTexts.Replace(source, language.Find);

    /// <summary>Muss nach der Anmeldung stehen. Agents und Bastion Connect bekommen weiter Deutsch, sie übersetzen selbst.</summary>
    public static void UseLanguage(this WebApplication app, bool demo)
    {
        var store = app.Services.GetRequiredService<LanguageStore>();
        app.Use((ctx, next) =>
        {
            var browser = ctx.User.Identity is { IsAuthenticated: true, AuthenticationType: Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme }
                || ctx.User.Identity?.IsAuthenticated != true && (ctx.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.Ordinal) || ctx.Request.Path.StartsWithSegments("/login") || ctx.Request.Path.StartsWithSegments("/setup"));
            // Auswahl unter dem Anmeldefenster.
            if (browser && ctx.Request.Path.Equals("/login", StringComparison.OrdinalIgnoreCase) && store.Find(ctx.Request.Query["lang"]) is { } wish)
            {
                LanguageStore.Remember(ctx, wish);
                ctx.Response.Redirect("/login" + (ctx.Request.Query["returnUrl"] is [{ Length: > 0 } back] ? "?returnUrl=" + Uri.EscapeDataString(back) : ""));
                return Task.CompletedTask;
            }
            Texts.Current = browser ? store.For(ctx, demo) : Texts.Plain;
            return next(ctx);
        });
    }
}
