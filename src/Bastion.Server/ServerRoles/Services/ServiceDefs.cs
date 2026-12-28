using System.Text.Json.Nodes;
using Bastion.Server.Languages;
using Bastion.Shared.Contracts;

namespace Bastion.Server.ServerRoles.Services;

/// <summary>Beschreibung eines Dienstes für den Browser, schon in der Sprache des Benutzers. Aktionen, die er nicht darf, fehlen darin.</summary>
public static class ServiceDefs
{
    public static string Json(ServerService s, Func<ServiceOp, bool> may) => new JsonObject
    {
        ["key"] = s.Key, ["title"] = Texts.Say(s.Title), ["instances"] = s.Instances, ["alone"] = s.Alone,
        ["tables"] = new JsonArray([.. s.Tables.Concat(ServerServices.Common).Select(t => new JsonObject
        {
            ["key"] = t.Key, ["title"] = Texts.Say(t.Title), ["none"] = Texts.Say(t.None), ["filter"] = new JsonArray([.. (t.Filter ?? []).Select(f => JsonValue.Create(f))]), ["columns"] = Columns(t.Columns),
        })]),
        ["ops"] = new JsonArray([.. s.AllOps.Where(o => (!o.Inner || o.Query) && may(o)).Select(Op)]),
    }.ToJsonString();

    private static JsonArray Columns(IEnumerable<AreaColumn> columns) => new([.. columns.Select(c => new JsonObject { ["key"] = c.Key, ["title"] = Texts.Say(c.Title), ["type"] = c.Type, ["detail"] = c.Detail })]);

    private static JsonObject Op(ServiceOp o)
    {
        var one = new JsonObject
        {
            ["key"] = o.Key, ["title"] = Texts.Say(o.Title), ["icon"] = o.Icon, ["table"] = o.Table, ["text"] = Texts.Say(o.Text), ["warn"] = Texts.Say(o.Warn), ["when"] = o.When, ["why"] = Texts.Say(o.Why), ["ok"] = Texts.Say(o.Ok), ["check"] = o.Check,
            ["query"] = o.Query, ["inner"] = o.Inner, ["danger"] = o.Danger, ["many"] = o.Many, ["create"] = o.Create, ["quick"] = o.Quick, ["later"] = o.Later, ["long"] = o.Long, ["columns"] = Columns(o.Columns), ["fields"] = new JsonArray([.. o.Fields.Select(Field)]),
        };
        // Ohne Punkte am Ende geht es sofort los, mit ihnen öffnet sich ein Fenster.
        one["opens"] = o.Title.EndsWith('…') || o.Fields.Count > 0 || o.Danger;
        return one;
    }

    private static JsonObject Field(ServiceField f) => new()
    {
        ["key"] = f.Key, ["title"] = Texts.Say(f.Title), ["type"] = f.Type, ["hint"] = Texts.Say(f.Hint), ["required"] = f.Required, ["default"] = f.Default, ["from"] = f.From, ["rows"] = f.Rows, ["min"] = f.Min, ["max"] = f.Max, ["when"] = f.When,
        ["choices"] = f.Choices is null ? null : new JsonArray([.. f.Choices.Select(c => new JsonObject { ["key"] = c.Key, ["title"] = Texts.Say(c.Title) })]),
    };
}
