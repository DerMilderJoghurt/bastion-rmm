using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace Bastion.Server.Languages;

/// <summary>Grundlage aller Seiten: Texte kommen in der Sprache des Benutzers heraus, ohne dass die Seiten davon wissen. Namen aus Daten stehen in <c>@Data(…)</c>, falls sie wie ein Text aussehen könnten.</summary>
public abstract class TextPage : Page
{
    private readonly PageTexts _texts = new();
    public override void WriteLiteral(string? value) => base.WriteLiteral(_texts.Literal(value));
    public override void WriteLiteral(object? value) => base.WriteLiteral(value is string text ? _texts.Literal(text) : value);
    /// <summary>Was vom letzten langen Stück noch aussteht, falls danach doch kein weiteres kam.</summary>
    private void Rest() { if (_texts.Rest() is { } rest) base.WriteLiteral(rest); }
    public new void StartTagHelperWritingScope(HtmlEncoder encoder) { Rest(); base.StartTagHelperWritingScope(encoder); }
    public override void DefineSection(string name, RenderAsyncDelegate section) { Rest(); base.DefineSection(name, section); }
    public override void Write(string? value) { Rest(); base.Write(PageTexts.Value(value)); }
    public override void Write(object? value) { Rest(); base.Write(PageTexts.Value(value)); }
    public override void BeginWriteAttribute(string name, string prefix, int prefixOffset, string suffix, int suffixOffset, int attributeValuesCount) { Rest(); if (!_texts.Begin(name, prefix, suffix, attributeValuesCount)) base.BeginWriteAttribute(name, prefix, prefixOffset, suffix, suffixOffset, attributeValuesCount); }
    public new void WriteAttributeValue(string prefix, int prefixOffset, object? value, int valueOffset, int valueLength, bool isLiteral) { if (!_texts.Add(prefix, value)) base.WriteAttributeValue(prefix, prefixOffset, value, valueOffset, valueLength, isLiteral); }
    public override void EndWriteAttribute() { if (_texts.End() is { } whole) base.WriteLiteral(whole); else base.EndWriteAttribute(); }
    protected static IHtmlContent Data(string? value) => PageTexts.Data(value);
}

/// <summary>Dasselbe für Layouts und Teile von Seiten.</summary>
public abstract class TextView<TModel> : RazorPage<TModel>
{
    private readonly PageTexts _texts = new();
    public override void WriteLiteral(string? value) => base.WriteLiteral(_texts.Literal(value));
    public override void WriteLiteral(object? value) => base.WriteLiteral(value is string text ? _texts.Literal(text) : value);
    /// <summary>Was vom letzten langen Stück noch aussteht, falls danach doch kein weiteres kam.</summary>
    private void Rest() { if (_texts.Rest() is { } rest) base.WriteLiteral(rest); }
    public new void StartTagHelperWritingScope(HtmlEncoder encoder) { Rest(); base.StartTagHelperWritingScope(encoder); }
    public override void DefineSection(string name, RenderAsyncDelegate section) { Rest(); base.DefineSection(name, section); }
    public override void Write(string? value) { Rest(); base.Write(PageTexts.Value(value)); }
    public override void Write(object? value) { Rest(); base.Write(PageTexts.Value(value)); }
    public override void BeginWriteAttribute(string name, string prefix, int prefixOffset, string suffix, int suffixOffset, int attributeValuesCount) { Rest(); if (!_texts.Begin(name, prefix, suffix, attributeValuesCount)) base.BeginWriteAttribute(name, prefix, prefixOffset, suffix, suffixOffset, attributeValuesCount); }
    public new void WriteAttributeValue(string prefix, int prefixOffset, object? value, int valueOffset, int valueLength, bool isLiteral) { if (!_texts.Add(prefix, value)) base.WriteAttributeValue(prefix, prefixOffset, value, valueOffset, valueLength, isLiteral); }
    public override void EndWriteAttribute() { if (_texts.End() is { } whole) base.WriteLiteral(whole); else base.EndWriteAttribute(); }
    protected static IHtmlContent Data(string? value) => PageTexts.Data(value);
}

internal sealed class PageTexts
{
    private HtmlTexts.State _state;
    /// <summary>Attribut mit eingesetzten Werten: Erst am Stück lässt es sich übersetzen.</summary>
    private StringBuilder? _whole;
    private string _prefix = "", _suffix = "";
    private bool _omit;

    private static bool Off => Texts.Current == Texts.Plain;

    /// <summary>Razor teilt feste Stücke alle 1024 Zeichen, auch mitten im Satz.</summary>
    private const int Piece = 1024;
    private string? _held;

    public string? Literal(string? html)
    {
        if (html is null || Off) return html;
        var split = html.Length is Piece or Piece - 1;
        if (_held is not null) (html, _held) = (_held + html, null);
        if (split)
        {
            // Der angefangene Text wartet auf das nächste Stück. In einem Skript zählt die ganze Zeile.
            var (open, close) = (html.LastIndexOf("<script", StringComparison.OrdinalIgnoreCase), html.LastIndexOf("</script", StringComparison.OrdinalIgnoreCase));
            var script = open > close || open < 0 && close < 0 && _state.Raw == "script";
            var cut = html.LastIndexOf(script ? '\n' : '>') + 1;
            if (!string.IsNullOrWhiteSpace(html[cut..])) (html, _held) = (html[..cut], html[cut..]);
        }
        return Texts.Current.Language.Html(html, ref _state);
    }

    public string? Rest()
    {
        if (_held is not { } held) return null;
        _held = null;
        return Texts.Current.Language.Html(held, ref _state);
    }

    public bool Begin(string name, string prefix, string suffix, int count)
    {
        if (Off || !HtmlTexts.IsReadable(name)) return false;
        (_whole, _prefix, _suffix, _omit) = (new(), prefix, suffix, count == 1);
        return true;
    }

    public bool Add(string? prefix, object? value)
    {
        if (_whole is null) return false;
        if (value is null or false) return true;
        _omit = false;
        _whole.Append(prefix).Append(Plain(value));
        return true;
    }

    public HtmlString? End()
    {
        if (_whole is null) return null;
        var text = _whole.ToString();
        _whole = null;
        return new(_omit ? "" : _prefix + HtmlEncoder.Default.Encode(Texts.Say(text)) + _suffix);
    }

    private static string Plain(object value)
    {
        if (value is not IHtmlContent html) return value.ToString() ?? "";
        using var writer = new StringWriter();
        html.WriteTo(writer, HtmlEncoder.Default);
        return System.Net.WebUtility.HtmlDecode(writer.ToString());
    }

    public static string? Value(string? value) => value is null ? null : Texts.Say(value);

    public static object? Value(object? value)
    {
        switch (value)
        {
            case string text: return Texts.Say(text);
            // Elemente mit Tag Helper: Ihre Attribute gehen nicht einzeln durch die Seite.
            case TagHelperOutput output when !Off:
                for (var i = 0; i < output.Attributes.Count; i++)
                    if (output.Attributes[i] is { Value: { } raw } attribute && HtmlTexts.IsReadable(attribute.Name))
                        output.Attributes[i] = new TagHelperAttribute(attribute.Name, Texts.Say(Plain(raw)), attribute.ValueStyle);
                return output;
            default: return value;
        }
    }

    public static IHtmlContent Data(string? value) => new HtmlString(HtmlEncoder.Default.Encode(value ?? ""));
}
