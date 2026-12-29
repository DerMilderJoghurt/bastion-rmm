using System.Text.Json;
using Bastion.Server.Customers;
using Bastion.Server.Languages;

namespace Bastion.Server.Community;

/// <summary>Fertiger Text für eine Nachricht an Benutzer (ab 0.111.0). Er steht als Vorlage neben denen für Zuweisungen und Check-Pakete.</summary>
public sealed record MessageText([property: AsIs] string Title, [property: AsIs] string Text)
{
    public string Json() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);
}

public static class MessageTexts
{
    /// <summary>Art in <see cref="Data.TemplateEntity"/>.</summary>
    public const string Kind = "message";
    public const int MaxTitle = 100, MaxText = 1000, Max = 200;

    public static (MessageText? Text, string? Problem) Clean(string? title, string? text)
    {
        var (head, body) = (Validation.Clean(title, MaxTitle), ShareEntry.Block(text, MaxText));
        return body.Length == 0 ? (null, "Bitte einen Text eingeben.") : (new(head, body), null);
    }
    public static MessageText Parse(string json)
    {
        try { return JsonSerializer.Deserialize<MessageText>(json, JsonSerializerOptions.Web) ?? new("", ""); }
        catch (JsonException) { return new("", ""); }
    }
}
