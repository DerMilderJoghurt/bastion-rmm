using System.Linq.Expressions;
using System.Reflection;

namespace Bastion.Server.Data;

/// <summary>
/// Geräte für Listen und Übersichten (ab 0.76.2): alle Spalten außer dem Inventar. Software, Dienste, Hardware und Benutzer
/// sind je Gerät schnell einige hundert KB groß, und keine Liste zeigt sie an.
/// </summary>
public static class AgentRows
{
    internal static readonly string[] Inventory =
    [
        nameof(AgentEntity.SoftwareJson), nameof(AgentEntity.ServicesJson), nameof(AgentEntity.RolesJson), nameof(AgentEntity.HardwareJson),
        nameof(AgentEntity.UsersJson), nameof(AgentEntity.InventorySumsJson), nameof(AgentEntity.InventoryErrorsJson), nameof(AgentEntity.LiveSectionsJson),
    ];

    private static readonly Expression<Func<AgentEntity, AgentEntity>> Light = Build();

    /// <summary>
    /// Nur zum Lesen: Das Ergebnis hängt nicht am Kontext, die Inventarfelder sind leer. Der Standort kommt mit, sein Kunde nur mit
    /// <c>Include(a => a.Site!.Customer)</c> davor. Wer das Inventar braucht, nimmt diese Abfrage nicht.
    /// </summary>
    public static IQueryable<AgentEntity> WithoutInventory(this IQueryable<AgentEntity> agents) => agents.Select(Light);

    private static Expression<Func<AgentEntity, AgentEntity>> Build()
    {
        var agent = Expression.Parameter(typeof(AgentEntity), "a");
        var columns = typeof(AgentEntity).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite && p.Name != nameof(AgentEntity.ContactUser) && !Inventory.Contains(p.Name));
        return Expression.Lambda<Func<AgentEntity, AgentEntity>>(
            Expression.MemberInit(Expression.New(typeof(AgentEntity)), columns.Select(p => Expression.Bind(p, Expression.Property(agent, p)))), agent);
    }
}
