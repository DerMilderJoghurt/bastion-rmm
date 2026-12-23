using Bastion.Server.AdminPasswords;
using Bastion.Server.Assignments;

namespace Bastion.Server.Pages.Shared;

/// <summary>Dialog für die eigene Regel zu Admin-Kennwörtern (ab 0.70.0).</summary>
/// <param name="Own">Eigene Regel, null = erbt.</param>
public sealed record PasswordRuleDialog(string Scope, Guid Id, string Name, PasswordRule? Own, ScopedRule<PasswordRule> Inherited, string Back);
