using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages;

/// <summary>Unterhaltungen mit Benutzern aller Kunden, die der Techniker sehen darf (ab 0.70.0). Den Inhalt lädt chat.js.</summary>
[RequirePermission(Permissions.ChatView)]
public sealed class ChatModel : PageModel;
