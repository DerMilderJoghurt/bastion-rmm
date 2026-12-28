using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure;
using Microsoft.Extensions.Primitives;

namespace Bastion.Server.Api;

/// <summary>Woher ein Handler eine Angabe nimmt.</summary>
public enum ParameterKind { Simple, Body, File }

/// <param name="Name">Name in der API.</param>
/// <param name="Handler">Name, den der Handler erwartet.</param>
public sealed record ApiParameter(string Name, string Handler, Type Type, ParameterKind Kind, bool Required, object? Default, bool InPath)
{
    /// <summary>Mehrere Werte, die der Handler als einen Text mit Kommas erwartet.</summary>
    public bool Joined { get; init; }
    /// <summary>Steht dann zwischen den Werten.</summary>
    public char Separator { get; init; } = ',';
    /// <summary>Felder je Eintrag, wenn die Liste aus Objekten besteht.</summary>
    public string[]? Entry { get; init; }
    /// <summary>Ohne diese Angabe nähme der Handler still einen Wert an.</summary>
    public bool Sure { get; init; }
}

/// <summary>Ein aufgelöstes Ziel: Was es braucht und wie man es aufruft.</summary>
public sealed record ResolvedOperation(Operation Operation, IReadOnlyList<ApiParameter> Parameters, Endpoint Endpoint, string Template, string InnerVerb, string? Handler)
{
    public ApiParameter? Body => Parameters.FirstOrDefault(p => p.Kind == ParameterKind.Body);
    public ApiParameter? File => Parameters.FirstOrDefault(p => p.Kind == ParameterKind.File);
}

/// <summary>Liest aus Seiten und Wegen, welche Angaben sie erwarten. So stimmt die Beschreibung der API immer mit dem Programm überein.</summary>
public sealed class ApiParameters(PageLoader loader, Microsoft.AspNetCore.Mvc.Infrastructure.IActionDescriptorCollectionProvider pages, IEnumerable<EndpointDataSource> sources, IServiceProvider services, IServiceProviderIsService isService)
{
    private readonly ConcurrentDictionary<string, Task<ResolvedOperation>> _known = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task<CompiledPageActionDescriptor>> _pages = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Angaben, die ein Handler als einen Text mit Kommas liest. In der API sind es Listen.</summary>
    private static readonly HashSet<string> Lists = new(StringComparer.OrdinalIgnoreCase) { "ids", "items", "cves", "jobs", "groups", "nets", "tools", "tags", "inherited", "add", "remove" };

    public Task<ResolvedOperation> ResolveAsync(Operation op) => _known.GetOrAdd($"{op.Method} {op.Path}", _ => FindAsync(op));

    public Task<CompiledPageActionDescriptor> PageAsync(string path) => _pages.GetOrAdd(path, async p =>
        // Manche Seiten haben mehrere Wege, die Handler sind dieselben.
        await loader.LoadAsync(pages.ActionDescriptors.Items.OfType<PageActionDescriptor>().FirstOrDefault(d => d.ViewEnginePath.Equals(p, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Die Seite {p} gibt es nicht."), EndpointMetadataCollection.Empty));

    /// <summary>Vorab übersetzte Seiten haben keinen eigenen Endpunkt, er steht in den Wegen der Anwendung.</summary>
    public Endpoint EndpointOf(CompiledPageActionDescriptor page) => page.Endpoint
        ?? sources.SelectMany(s => s.Endpoints).FirstOrDefault(e => e.RequestDelegate is not null && e.Metadata.GetMetadata<PageActionDescriptor>()?.ViewEnginePath == page.ViewEnginePath)
        ?? throw new InvalidOperationException($"Für die Seite {page.ViewEnginePath} fehlt der Weg.");

    private async Task<ResolvedOperation> FindAsync(Operation op)
    {
        switch (op.Target)
        {
            case PageTarget target:
                var page = await PageAsync(target.Page);
                var handler = page.HandlerMethods.FirstOrDefault(h => h.HttpMethod.Equals(target.Verb, StringComparison.OrdinalIgnoreCase) && (h.Name ?? "").Equals(target.Handler, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"{target.Page} hat keinen Handler {target.Verb} „{target.Handler}“ ({op.Id}).");
                return new(op, Finish(op, FromPage(page, handler, target.Verb, op.BoundNames)), EndpointOf(page), page.AttributeRouteInfo?.Template ?? "", target.Verb, target.Handler);
            case FormsTarget forms:
                var shown = await PageAsync(forms.Page);
                return new(op, Finish(op, shown.HandlerMethods.FirstOrDefault(h => h.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(h.Name)) is { } read ? FromPage(shown, read, "GET", null) : []), EndpointOf(shown), shown.AttributeRouteInfo?.Template ?? "", "GET", "");
            case RouteTarget route:
                var endpoint = sources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().FirstOrDefault(e => Same(e.RoutePattern.RawText, route.Pattern) && e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(route.Verb) == true)
                    ?? throw new InvalidOperationException($"Den Weg {route.Verb} {route.Pattern} gibt es nicht ({op.Id}).");
                return new(op, Finish(op, FromMethod(endpoint.Metadata.GetMetadata<MethodInfo>()!, Slots(route.Pattern))), endpoint, route.Pattern, route.Verb, null);
            case QueryTarget query:
                var made = RequestDelegateFactory.Create(query.Run, new() { ServiceProvider = services, RouteParameterNames = op.PathNames });
                return new(op, Finish(op, FromMethod(query.Run.Method, op.PathNames)), new Endpoint(made.RequestDelegate, new(made.EndpointMetadata), op.Id), "/api/v1" + op.Path, op.Method, null);
            default: throw new InvalidOperationException(op.Id);
        }
    }

    private static bool Same(string? a, string b) => a is not null && a.Trim('/').Equals(b.Trim('/'), StringComparison.OrdinalIgnoreCase);
    internal static IReadOnlyList<string> Slots(string template) => [.. System.Text.RegularExpressions.Regex.Matches(template, @"\{\*{0,2}(\w+)").Select(m => m.Groups[1].Value)];

    private sealed record Found(string Name, Type Type, ParameterKind Kind, bool HasDefault, object? Default, bool Loose)
    {
        /// <summary>Der Handler rechnet fest mit einem Wert.</summary>
        public bool Sure { get; init; }
    }

    private static bool IsSure(ParameterInfo p)
    {
        if (p.HasDefaultValue) return false;
        if (p.ParameterType.IsValueType) return Nullable.GetUnderlyingType(p.ParameterType) is null;
        // Leere Listen liefert ASP.NET von selbst, ein fehlender Text wäre null.
        lock (Nullability) return p.ParameterType == typeof(string) && Nullability.Create(p).WriteState == NullabilityState.NotNull;
    }
    private static readonly NullabilityInfoContext Nullability = new();

    private static IEnumerable<Found> FromPage(CompiledPageActionDescriptor page, HandlerMethodDescriptor handler, string verb, string[]? bindings)
    {
        foreach (var p in handler.Parameters)
        {
            var source = p.BindingInfo?.BindingSource;
            if (p.ParameterType == typeof(CancellationToken) || source == BindingSource.Services) continue;
            foreach (var found in Describe(p.BindingInfo?.BinderModelName ?? p.Name, p.ParameterType, source == BindingSource.Body, p.ParameterInfo.HasDefaultValue ? p.ParameterInfo.DefaultValue : null, p.ParameterInfo.HasDefaultValue)) yield return found with { Sure = !found.Loose && IsSure(p.ParameterInfo) };
        }
        foreach (var bound in page.BoundProperties.OfType<PageBoundPropertyDescriptor>())
        {
            var supportsGet = bound.Property.GetCustomAttribute<BindPropertyAttribute>()?.SupportsGet == true;
            if (verb == "GET" && !supportsGet) continue;
            // Die Eigenschaften gelten für alle Handler der Seite, gelesen werden sie nur von einzelnen.
            if (verb != "GET" && (supportsGet || bindings is null || bindings.Length > 0 && !bindings.Contains(bound.Name, StringComparer.OrdinalIgnoreCase))) continue;
            foreach (var found in Describe(bound.Name, bound.ParameterType, false, null, false)) yield return found with { Loose = true };
        }
    }

    private IEnumerable<Found> FromMethod(MethodInfo method, IReadOnlyList<string> slots)
    {
        foreach (var p in method.GetParameters())
        {
            if (p.ParameterType == typeof(CancellationToken) || p.ParameterType == typeof(HttpContext) || isService.IsService(p.ParameterType)) continue;
            var simple = slots.Contains(p.Name!, StringComparer.OrdinalIgnoreCase) || IsSimple(p.ParameterType);
            yield return new(p.Name!, p.ParameterType, simple ? ParameterKind.Simple : ParameterKind.Body, p.HasDefaultValue, p.HasDefaultValue ? p.DefaultValue : null, false) { Sure = IsSure(p) };
        }
    }

    private static IEnumerable<Found> Describe(string name, Type type, bool body, object? value, bool hasDefault)
    {
        if (body) yield return new(name, type, ParameterKind.Body, false, null, false);
        else if (typeof(IFormFile).IsAssignableFrom(type) || typeof(IEnumerable<IFormFile>).IsAssignableFrom(type)) yield return new(name, type, ParameterKind.File, false, null, false);
        else if (IsSimple(type)) yield return new(name, type, ParameterKind.Simple, hasDefault, value, false);
        // Ein ganzes Objekt aus einem Formular: Jede Eigenschaft ist ein eigenes Feld.
        else foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.SetMethod is not null && p.GetIndexParameters().Length == 0))
                foreach (var inner in Describe(property.Name, property.PropertyType, false, null, false)) yield return inner with { Loose = true };
    }

    internal static bool IsSimple(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(Guid) || type == typeof(decimal) || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly) || type == typeof(TimeOnly)
            || ItemOf(type) is { } item && IsSimple(item) || typeof(System.Collections.IDictionary).IsAssignableFrom(type);
    }

    internal static Type? ItemOf(Type type) => type.IsArray ? type.GetElementType()
        : type.IsGenericType && type.GetGenericTypeDefinition() is var g && (g == typeof(List<>) || g == typeof(IReadOnlyList<>) || g == typeof(IEnumerable<>) || g == typeof(IList<>)) ? type.GetGenericArguments()[0] : null;

    private static List<ApiParameter> Finish(Operation op, IEnumerable<Found> found)
    {
        var names = op.Renamed.ToDictionary(r => r.Value, r => r.Key, StringComparer.OrdinalIgnoreCase);
        var list = new List<ApiParameter>();
        foreach (var f in found.Concat(op.Fields.Select(f => new Found(f.Name, f.Type, ParameterKind.Simple, !f.Required, null, !f.Required) { Sure = f.Required })).DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            var name = names.GetValueOrDefault(f.Name, JsonNamingPolicy.CamelCase.ConvertName(f.Name));
            if (op.Fixed.ContainsKey(f.Name) || op.Hidden.Contains(f.Name) && !op.PathNames.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            var inPath = op.PathNames.Contains(name, StringComparer.OrdinalIgnoreCase);
            // Fehlt ein Schalter oder eine Zahl, nähme der Handler still „aus“ oder 0. Das soll niemand aus Versehen auslösen.
            var required = inPath || op.Needed.Contains(name) || f.Kind == ParameterKind.File && !op.NotRequired.Contains(name)
                || !op.NotRequired.Contains(name) && !op.Merges && op.State is null && f.Sure && f.Kind == ParameterKind.Simple;
            list.Add(new(name, f.Name, f.Type, f.Kind, required, f.Default, inPath) { Sure = f.Sure, Joined = f.Type == typeof(string) && Lists.Contains(name), Separator = op.ByLine.Contains(name) ? '\n' : ',', Entry = op.Entries.GetValueOrDefault(name) });
        }
        if (op.PathNames.FirstOrDefault(n => list.TrueForAll(p => !p.Name.Equals(n, StringComparison.OrdinalIgnoreCase))) is { } missing)
            throw new InvalidOperationException($"{op.Id}: „{missing}“ aus dem Weg {op.Path} kennt der Handler nicht.");
        return list;
    }

    // ---- Werte umwandeln ----
    /// <summary>Ein JSON-Wert als Formularfeld.</summary>
    /// <returns>Der Fehler, wenn der Wert nicht zur Angabe passt.</returns>
    public static string? Write(Dictionary<string, StringValues> form, ApiParameter parameter, JsonNode? value)
    {
        if (value is null) return null;
        var type = Nullable.GetUnderlyingType(parameter.Type) ?? parameter.Type;
        if (value is JsonObject map && typeof(System.Collections.IDictionary).IsAssignableFrom(type))
        {
            foreach (var (key, item) in map) form[$"{parameter.Handler}[{key}]"] = Text(item);
            return null;
        }
        if (ItemOf(type) is { } inner)
        {
            var items = value is JsonArray array ? array.ToArray() : [value];
            if (items.FirstOrDefault(i => !Fits(i, inner)) is { } odd) return $"„{parameter.Name}“: „{Text(odd)}“ passt nicht.";
            if (items.Length > 0) form[parameter.Handler] = new(items.Select(Text).ToArray());
            return null;
        }
        if (parameter is { Joined: true, Entry: null } && value is JsonArray many) { form[parameter.Handler] = string.Join(parameter.Separator, many.Select(Text)); return null; }
        // Manche Handler lesen einen ganzen Plan als JSON-Text, in der API darf er ein Objekt sein.
        if (type == typeof(string) && value is JsonObject or JsonArray) { form[parameter.Handler] = value.ToJsonString(); return null; }
        if (!Fits(value, type)) return $"„{parameter.Name}“: „{Text(value)}“ passt nicht.";
        form[parameter.Handler] = Text(value);
        return null;
    }

    private static bool Fits(JsonNode? value, Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (value is null) return true;
        var text = Text(value);
        if (type == typeof(string)) return value is JsonValue;
        if (type == typeof(bool)) return text is "true" or "false";
        if (type == typeof(Guid)) return Guid.TryParse(text, out _);
        if (type == typeof(DateTimeOffset) || type == typeof(DateTime)) return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
        if (type == typeof(DateOnly)) return DateOnly.TryParse(text, CultureInfo.InvariantCulture, out _);
        if (type == typeof(TimeOnly)) return TimeOnly.TryParse(text, CultureInfo.InvariantCulture, out _);
        if (type.IsEnum) return Enum.TryParse(type, text, true, out _);
        if (type == typeof(double) || type == typeof(decimal) || type == typeof(float)) return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
        return type.IsPrimitive && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) && InRange(type, number);
    }

    private static bool InRange(Type type, long number)
    {
        try { _ = Convert.ChangeType(number, type, CultureInfo.InvariantCulture); return true; }
        catch (OverflowException) { return false; }
    }

    private static string Text(JsonNode? value) => value switch
    {
        null => "",
        JsonValue v when v.TryGetValue(out string? text) => text,
        JsonValue v when v.TryGetValue(out bool on) => on ? "true" : "false",
        _ => value.ToJsonString(),
    };

    /// <summary>Werte aus einem Formular der Seite mit dem Typ, den der Handler erwartet.</summary>
    public static JsonNode? Typed(Type type, IReadOnlyList<string>? values)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (ItemOf(type) is { } item) return new JsonArray([.. (values ?? []).Select(v => Typed(item, [v]))]);
        if (type == typeof(bool)) return values?.Any(v => v is "true" or "on" or "True") == true;
        if (values is not { Count: > 0 } || values[0] is not { } text) return null;
        if (type == typeof(string)) return text;
        if (text.Length == 0) return null;
        if (type.IsPrimitive && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)) return number;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) && (type == typeof(double) || type == typeof(decimal))) return real;
        return text;
    }
}
