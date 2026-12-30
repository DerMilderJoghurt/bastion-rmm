using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string TagMessages = "Nachrichten", TagChat = "Chat";

    private static IEnumerable<Operation> ForMessages() =>
    [
        Route("GET", "/devices/{id}/people", "message_recipients", TagMessages, "Wer an einem Gerät angemeldet ist und eine Nachricht bekommen kann", "/api/notices/device/{id:guid}/people").Needs(P.DevicesMessageOne),
        Route("GET", "/devices/{id}/messages", "list_device_messages", TagMessages, "Nachrichten an ein Gerät mit Antworten", "/api/notices/device/{id:guid}").Needs(P.DevicesMessageView),
        Route("POST", "/devices/{id}/messages", "send_device_message", TagMessages, "Nachricht auf den Bildschirm eines Geräts schicken", "/api/notices/device/{id:guid}").Needs(P.DevicesMessageOne).Hint(NoticeHint),
        Route("GET", "/devices/messages", "list_bulk_messages", TagMessages, "Nachrichten, die an ausgewählte Geräte gingen", "/api/notices/list/{id:guid}").Needs(P.DevicesMessageView).With("id", Guid.Empty.ToString()),
        Route("POST", "/devices/messages", "send_bulk_message", TagMessages, "Nachricht an mehrere ausgewählte Geräte schicken", "/api/notices/list/{id:guid}").Needs(P.DevicesMessageMany).With("id", Guid.Empty.ToString()).Require("devices").Hint(NoticeHint).About("devices", "Ids der Geräte."),
        Route("GET", "/customers/{id}/messages", "list_customer_messages", TagMessages, "Nachrichten an die Geräte eines Kunden", "/api/notices/customer/{id:guid}").Needs(P.DevicesMessageView),
        Route("POST", "/customers/{id}/messages", "send_customer_message", TagMessages, "Nachricht an alle Geräte eines Kunden oder Standorts schicken", "/api/notices/customer/{id:guid}").Needs(P.DevicesMessageMany).Hint(NoticeHint),
        Route("GET", "/messages/texts", "list_message_texts", TagMessages, "Fertige Texte für Nachrichten an Benutzer", "/api/notices/texts").Needs(P.DevicesMessageOne),
        Route("POST", "/messages/texts", "save_message_text", TagMessages, "Fertigen Text für Nachrichten anlegen oder ändern", "/api/notices/texts").Needs(P.DevicesMessageOne).Hint("Ohne „id“ entsteht ein neuer Text."),
        Route("DELETE", "/messages/texts/{id}", "delete_message_text", TagMessages, "Fertigen Text für Nachrichten löschen", "/api/notices/texts/{id:guid}/delete").Needs(P.DevicesMessageOne),

        Route("GET", "/chats", "list_chats", TagChat, "Chats mit Benutzern", "/api/chat/list").Needs(P.ChatView).About("tab", "open, mine oder done."),
        Route("GET", "/chats/unread", "unread_chats", TagChat, "Zahl der ungelesenen Nachrichten", "/api/chat/count").Needs(P.ChatView),
        Route("GET", "/chats/targets", "find_chat_partner", TagChat, "Mit wem sich ein neuer Chat beginnen lässt, gesucht nach Kunde, Standort, Gerät, Benutzer, Ansprechpartner oder Telefonnummer", "/api/chat/targets").Needs(P.ChatWriteSend)
            .Hint("Mit „device“ und „account“ aus einer Zeile beginnt „send_chat_message“ den Chat. Gibt es schon einen, steht seine Id in „chat“.").About("q", "Suchtext. Jedes Wort muss passen, auch Tag, Notiz, Seriennummer und IP zählen.").About("online", "true = nur wer gerade am Gerät angemeldet ist.").About("lists", "true = dazu alle Kunden und Standorte für die Auswahl."),
        Route("GET", "/chats/{id}", "get_chat", TagChat, "Ein Chat mit seinen Nachrichten", "/api/chat/{id:guid}").Needs(P.ChatView).Hide("open").About("before", "Ältere Nachrichten vor dieser Id."),
        Route("GET", "/devices/{id}/chat", "device_chat", TagChat, "Mit wem sich an einem Gerät schreiben lässt", "/api/chat/device/{id:guid}").Needs(P.ChatView),
        Route("POST", "/chats/messages", "send_chat_message", TagChat, "Chat-Nachricht schreiben", "/api/chat/send").Needs(P.ChatWriteSend).Hint("Entweder „chat“ oder „device“ mit „account“. „id“ ist eine selbst gewählte neue GUID, damit dieselbe Nachricht nicht zweimal ankommt."),
        Route("POST", "/chats/files", "send_chat_file", TagChat, "Bild oder Datei in einen Chat schicken", "/api/chat/file").Needs(P.ChatWriteFiles).Raw().About("file", "Name der Datei.").About("id", "Selbst gewählte neue GUID."),
        Route("GET", "/chats/files/{id}", "get_chat_file", TagChat, "Datei aus einem Chat herunterladen", "/api/chat/file/{id:guid}").Needs(P.ChatView).File(),
        Route("POST", "/chats/{id}/read", "read_chat", TagChat, "Chat bis zu einer Nachricht als gelesen markieren", "/api/chat/{id:guid}/read").Needs(P.ChatView).Require("message").Into<long>("message", "id").About("message", "Nummer der letzten gelesenen Nachricht."),
        Route("POST", "/chats/{id}/take", "take_chat", TagChat, "Chat übernehmen", "/api/chat/{id:guid}/take").Needs(P.ChatWriteTake),
        Route("POST", "/chats/{id}/done", "finish_chat", TagChat, "Chat abschließen", "/api/chat/{id:guid}/done").Needs(P.ChatWriteTake),
        Route("POST", "/chats/{id}/reopen", "reopen_chat", TagChat, "Abgeschlossenen Chat wieder öffnen", "/api/chat/{id:guid}/reopen").Needs(P.ChatWriteTake),
        Route("DELETE", "/chats/{id}", "delete_chat", TagChat, "Chat samt Bildern und Dateien löschen, in Bastion und am Gerät", "/api/chat/{id:guid}/delete").Needs(P.ChatDelete),
    ];

    private const string NoticeHint = "„timeout“ in Sekunden, 0 = bis jemand sie schließt. Mit „reply“ kann der Benutzer antworten. „later“ stellt sie zu, sobald das Gerät wieder da ist. „urgent“ zeigt sie auch, wenn der Benutzer „Bitte nicht stören“ gewählt hat (ab Agent 0.108.0).";
}
