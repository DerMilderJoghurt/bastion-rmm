using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <summary>
    /// Seit 0.82.2 sind OPNsense, NAS und Router mit Agent eine eigene Geräteklasse. Bis dahin schloss „Server“ in Zuweisungen sie ein, bei eigenen
    /// Feldern und Alarmen zählten sie zu „Linux“. Was schon festgelegt ist, nennt sie hier ausdrücklich und gilt damit weiter für dieselben Geräte.
    /// </summary>
    public partial class DeviceClasses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                create function bastion_split_class(j jsonb) returns jsonb language plpgsql immutable as $f$
                begin
                    if jsonb_typeof(j) = 'array' then
                        return coalesce((select jsonb_agg(bastion_split_class(e) order by n) from jsonb_array_elements(j) with ordinality t(e, n)), '[]');
                    elsif jsonb_typeof(j) = 'object' then
                        if j->>'field' = 'class' and j->>'value' = 'Server' and coalesce(j->>'cmp', 'eq') in ('eq', 'neq') then
                            return j || jsonb_build_object('cmp', case when j->>'cmp' = 'neq' then 'notin' else 'in' end, 'value', 'Server, Netzwerkgerät mit Agent');
                        end if;
                        return coalesce((select jsonb_object_agg(k, bastion_split_class(v)) from jsonb_each(j) t(k, v)), '{}');
                    end if;
                    return j;
                end $f$;
                """);
            // Text, der kein gültiges JSON ist, bleibt, wie er ist. Der Start darf daran nicht scheitern.
            migrationBuilder.Sql("""
                create function bastion_split_class_text(t text) returns text language plpgsql immutable as $f$
                begin
                    return bastion_split_class(t::jsonb)::text;
                exception when others then
                    return t;
                end $f$;
                """);
            migrationBuilder.Sql("""
                create function bastion_split_kinds(t text) returns text language plpgsql immutable as $f$
                declare j jsonb;
                begin
                    j := t::jsonb;
                    if j->'kinds' ? 'linux' then j := jsonb_set(j, '{kinds}', (j->'kinds') || '["netagent"]'); end if;
                    if j->'kinds' ? '!linux' then j := jsonb_set(j, '{kinds}', (j->'kinds') || '["!netagent"]'); end if;
                    return j::text;
                exception when others then
                    return t;
                end $f$;
                """);
            migrationBuilder.Sql("update assignment_rules set filter_json = bastion_split_class(filter_json), rules_json = bastion_split_class(rules_json) where filter_json::text like '%\"class\"%' or rules_json::text like '%\"class\"%'");
            migrationBuilder.Sql("update assignment_versions set json = bastion_split_class_text(json) where json like '%\"class\"%'");
            migrationBuilder.Sql("update check_packages set branches_json = bastion_split_class(branches_json) where branches_json::text like '%\"class\"%'");
            migrationBuilder.Sql("update users set alarm_card_json = bastion_split_kinds(alarm_card_json) where alarm_card_json like '%linux\"%'");
            migrationBuilder.Sql("update custom_fields set targets = array_append(targets, 'netagent') where 'linux' = any(targets) and not 'netagent' = any(targets)");
            migrationBuilder.Sql("update custom_fields set inherit_to = array_append(inherit_to, 'netagent') where 'linux' = any(inherit_to) and not 'netagent' = any(inherit_to)");
            migrationBuilder.Sql("drop function bastion_split_class_text(text); drop function bastion_split_class(jsonb); drop function bastion_split_kinds(text)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Die Bedingungen bleiben: „ist eines von Server, Netzwerkgerät mit Agent“ trifft auch vorher dieselben Geräte.
            migrationBuilder.Sql("update custom_fields set targets = array_remove(targets, 'netagent'), inherit_to = array_remove(inherit_to, 'netagent')");
        }
    }
}
