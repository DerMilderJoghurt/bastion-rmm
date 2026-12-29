using System.Text.Json;
using Bastion.Agent.Interface;
using Bastion.Server.Agents;
using Bastion.Server.Chat;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

/// <summary>Chat mit Benutzern (0.70.0): wer was sieht, was als gelesen gilt und wann sich eine Meldung zeigt.</summary>
public class ChatTests
{
    private static readonly InterfaceCaller Erika = new(1, @"PC-01\erika"), Max = new(2, @"PC-01\max");

    private sealed class Device
    {
        public readonly ManualClock Clock = new();
        public readonly Dictionary<string, List<ChatMessageDto>> Stored = [];
        public bool Locked;
        public readonly ChatRooms Rooms;

        public Device(bool selfWrite = true, params ChatRoomDto[] rooms)
        {
            Rooms = new(null!, NullLogger<ChatRooms>.Instance, Clock)
            {
                IsLocked = _ => Locked,
                Load = (account, after) => Task.FromResult<ChatPageDto?>(new(Last(account), Stored[account.ToLowerInvariant()].Where(m => m.Id > after).ToList())),
            };
            Rooms.Configure(new(true, selfWrite, "Beispiel IT-Service", "Muster GmbH", "#0d9488", null, rooms));
        }

        private ChatRoomDto Last(string account)
        {
            var list = Stored[account.ToLowerInvariant()];
            return new(account, list[^1].Id, list.LastOrDefault(m => m.Kind == ChatKinds.Staff)?.Id ?? 0, 0, 0, true);
        }

        public void Staff(InterfaceCaller to, long id, string text)
        {
            var key = to.Account.ToLowerInvariant();
            if (!Stored.TryGetValue(key, out var list)) Stored[key] = list = [];
            list.Add(new(id, ChatKinds.Staff, "Tina Technik", text, Clock.GetUtcNow()));
            Rooms.Changed(Last(to.Account));
        }

        public async Task<T> WaitAsync<T>(Func<T> look, Func<T, bool> done)
        {
            for (var i = 0; i < 100; i++) { if (look() is var x && done(x)) return x; await Task.Delay(10); }
            throw new TimeoutException();
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 23, 20, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task Everyone_sees_only_the_own_conversation()
    {
        var d = new Device();
        d.Staff(Erika, 5, "Nur für Erika");
        var view = await d.WaitAsync(() => d.Rooms.View(Erika, 0, true, true)!, v => v.Messages.Count > 0);
        Assert.Equal("Nur für Erika", Assert.Single(view.Messages).Text);
        Assert.Empty(d.Rooms.View(Max, 0, true, true)!.Messages);
        Assert.Equal((1, 0), (d.Rooms.Unread(Erika.Account), d.Rooms.Unread(Max.Account)));
        Assert.Empty(d.Rooms.View(Erika, 5, true, true)!.Messages); // schon bekannt
        d.Rooms.Seen(Erika, 5, read: true);
        Assert.Equal(0, d.Rooms.Unread(Erika.Account));
    }

    [Fact]
    public async Task Notice_shows_until_later_or_until_the_window_is_open()
    {
        var d = new Device();
        Assert.True(d.Rooms.Notice(Erika).Quit);
        d.Staff(Erika, 5, "Passt es Ihnen gerade?");
        Assert.True(d.Rooms.NeedsNotice(1, Erika.Account));
        Assert.False(d.Rooms.NeedsNotice(2, Max.Account));
        var notice = await d.WaitAsync(() => d.Rooms.Notice(Erika), n => n.Id > 0);
        Assert.Equal(("Tina Technik", "Passt es Ihnen gerade?", 1), (notice.Author, notice.Text, notice.Count));
        Assert.False(d.Rooms.NeedsNotice(1, Erika.Account)); // die Meldung läuft
        d.Rooms.Later(Erika, 5);
        Assert.True(d.Rooms.Notice(Erika).Quit);
        Assert.Equal(1, d.Rooms.Unread(Erika.Account)); // „Später“ heißt nicht gelesen
        d.Clock.Now += TimeSpan.FromMinutes(31);
        Assert.Equal(5, d.Rooms.Notice(Erika).Id); // … und nicht nie
        d.Rooms.Later(Erika, 5);
        d.Clock.Now += TimeSpan.FromSeconds(10);
        d.Staff(Erika, 6, "Noch etwas");
        Assert.True(d.Rooms.NeedsNotice(1, Erika.Account));
        Assert.False(d.Rooms.Open(Erika, window: false).Ok); // kein Fenster offen, die Meldung öffnet eins
        d.Rooms.View(Erika, 0, true, active: false);
        Assert.False(d.Rooms.Notice(Erika).Quit); // offen, aber hinter anderen Fenstern
        Assert.True(d.Rooms.Open(Erika, window: false).Ok);
        Assert.True(d.Rooms.View(Erika, 0, false, true)!.Front);
        Assert.False(d.Rooms.View(Erika, 0, false, true)!.Front); // nur einmal
        Assert.True(d.Rooms.Notice(Erika).Quit); // das Fenster ist vorn
        d.Clock.Now += TimeSpan.FromSeconds(10);
        Assert.False(d.Rooms.Notice(Erika).Quit);
    }

    [Fact]
    public async Task Notice_opens_the_tray_window_and_news_arrive_at_once()
    {
        var d = new Device();
        var known = (await d.Rooms.WaitAsync(Erika, "", panel: true, default)).Stamp;
        // Ohne laufendes Fenster startet die Meldung es, der Wunsch wartet dort.
        d.Clock.Now += TimeSpan.FromSeconds(10);
        Assert.Equal("panel", d.Rooms.Open(Erika, window: true).Error);
        Assert.False((await d.Rooms.WaitAsync(Erika, known, panel: false, default, TimeSpan.Zero)).Open); // nur das Fenster aus dem Tray
        Assert.True((await d.Rooms.WaitAsync(Erika, known, panel: true, default)).Open);
        Assert.False((await d.Rooms.WaitAsync(Erika, known, panel: true, default, TimeSpan.Zero)).Open);
        d.Rooms.Open(Erika, window: true);
        d.Clock.Now += TimeSpan.FromMinutes(5);
        Assert.False((await d.Rooms.WaitAsync(Erika, known, panel: true, default, TimeSpan.Zero)).Open); // längst vergessen

        // Ein wartendes Fenster erfährt sofort von der Nachricht, und nur das des Empfängers.
        var (erika, max) = (d.Rooms.WaitAsync(Erika, known, true, default, TimeSpan.FromMinutes(5)), d.Rooms.WaitAsync(Max, known, true, default, TimeSpan.FromMinutes(5)));
        Assert.True(d.Rooms.Open(Max, window: true).Ok);
        Assert.True((await max.WaitAsync(TimeSpan.FromSeconds(5))).Open);
        Assert.False(erika.IsCompleted);
        d.Staff(Erika, 5, "Hallo");
        Assert.NotEqual(known, (await erika.WaitAsync(TimeSpan.FromSeconds(5))).Stamp);
        var view = await d.WaitAsync(() => d.Rooms.View(Erika, 0, true, true)!, v => v.Messages.Count > 0);
        Assert.Empty(view.Typing!);
        d.Rooms.Typing(new(Erika.Account, ["Tina Technik"]));
        Assert.Equal(["Tina Technik"], d.Rooms.View(Erika, 5, true, true)!.Typing!);
        d.Clock.Now += TimeSpan.FromMinutes(2); // das Ende ging verloren
        Assert.Empty(d.Rooms.View(Erika, 5, true, true)!.Typing!);
    }

    [Theory]
    [InlineData("Bericht.pdf", "Bericht.pdf")]
    [InlineData("..\\..\\Windows\\win.ini", "win.ini")]
    [InlineData("/etc/passwd", "passwd")]
    [InlineData("a<b>:c?.txt", "a_b__c_.txt")]
    [InlineData("Rechnung\u202Egpj.exe", "Rechnunggpj.exe")]
    [InlineData("nul.txt", "_nul.txt")]
    [InlineData("a\0b\r\n.txt", "ab.txt")]
    [InlineData(" .. ", "Datei")]
    [InlineData(null, "Datei")]
    public void File_names_stay_in_their_folder(string? name, string clean) => Assert.Equal(clean, ChatFiles.CleanName(name));

    [Fact]
    public void Done_text_is_never_empty()
    {
        var saved = System.Text.Json.JsonSerializer.Deserialize<Bastion.Server.Chat.ChatRule>("""{"enabled":true}""", System.Text.Json.JsonSerializerOptions.Web)!;
        Assert.True(saved.DoneNotice); // Regeln von vor der 0.71.0 bekommen die Vorgabe
        Assert.Equal(Bastion.Server.Chat.ChatRule.DefaultDoneText, (saved with { DoneText = " \n " }).Clean().DoneText);
        Assert.Equal("Erledigt.", (saved with { DoneText = " Erledigt.\r\n" }).Clean().DoneText);
    }

    [Fact]
    public void Long_names_keep_their_ending()
    {
        var clean = ChatFiles.CleanName(new string('ä', 300) + ".pdf");
        Assert.True(clean.Length <= ChatFiles.MaxName && clean.EndsWith("ä.pdf"));
        Assert.Equal(clean, ChatFiles.CleanName(clean));
    }

    [Theory]
    [InlineData("89504E470D0A1A0A0000", "image/png")]
    [InlineData("FFD8FFE000104A46", "image/jpeg")]
    [InlineData("474946383961", "image/gif")]
    [InlineData("524946460000000057454250", "image/webp")]
    [InlineData("3C73766720", "")] // SVG
    [InlineData("3C68746D6C3E", "")]
    [InlineData("8950", "")]
    [InlineData("", "")]
    public void Only_real_pictures_show_in_the_browser(string head, string type) => Assert.Equal(type, ChatStore.ImageType(Convert.FromHexString(head)));

    [Fact]
    public async Task Typing_ends_by_itself_and_never_shows_oneself()
    {
        var live = new ChatLive(new AgentConnectionTracker(), null!, TimeProvider.System);
        var (room, anna, bert) = (new ChatLive.Room(Guid.NewGuid(), Guid.NewGuid(), Erika.Account, false), Guid.NewGuid(), Guid.NewGuid());
        var page = live.Subscribe();
        await live.TypesAsync(room, anna, "Anna");
        await live.TypesAsync(room, anna, "Anna"); // tippt weiter, das ist nichts Neues
        await live.TypesAsync(room, bert, "Bert");
        await live.TypesAsync(room, Guid.Empty, "Erika");
        Assert.Equal(["Bert"], live.Names(room.Chat, staff: true, anna));
        Assert.Equal(["Anna", "Bert"], live.Names(room.Chat, staff: true, null));
        Assert.Equal(["Erika"], live.Names(room.Chat, staff: false, null));
        await live.StopsAsync(room, bert);
        await live.StopsAsync(room, bert);
        var events = 0;
        while (page.Reader.TryRead(out var e)) { events++; Assert.True(e.Typing); }
        Assert.Equal(4, events);
        Assert.False(live.Watched(room.Chat));
        live.Views(room.Chat, anna);
        Assert.True(live.Watched(room.Chat));
        Assert.True(await page.Reader.WaitToReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Empty(live.Names(room.Chat, staff: true, null));
    }

    [Fact]
    public async Task Locked_screen_reads_nothing_and_shows_no_text()
    {
        var d = new Device { Locked = true };
        d.Staff(Erika, 5, "Vertraulich");
        await d.WaitAsync(() => d.Rooms.View(Erika, 0, true, true)!, v => v.Messages.Count > 0);
        d.Rooms.Seen(Erika, 5, read: true);
        Assert.Equal(1, d.Rooms.Unread(Erika.Account));
        Assert.True(d.Rooms.NeedsLockNotice(1, Erika.Account));
        var notice = d.Rooms.LockNotice(Erika);
        Assert.Equal((false, "", "", 0), (notice.Quit, notice.Text, notice.Author, notice.Count));
        Assert.DoesNotContain("Vertraulich", JsonSerializer.Serialize(notice));
        d.Locked = false;
        Assert.True(d.Rooms.LockNotice(Erika).Quit);
    }

    [Theory]
    [InlineData(true, true, false, true)]   // darf selbst schreiben und hat das Agent-Fenster
    [InlineData(true, false, false, false)] // ohne Agent-Fenster gibt es den Chat erst nach einer Nachricht
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, true)]
    public void Writing_needs_the_rule_or_a_message_from_a_technician(bool selfWrite, bool window, bool room, bool expected)
    {
        var d = room ? new Device(selfWrite, new ChatRoomDto(Erika.Account, 0, 0, 0, 0, true)) : new Device(selfWrite);
        Assert.Equal(expected, d.Rooms.Shows(Erika.Account, window));
        Assert.Equal(expected, d.Rooms.View(Erika, 0, window, true)!.CanWrite);
    }

    [Fact]
    public async Task Sending_checks_text_and_right_before_the_connection()
    {
        var d = new Device(selfWrite: false);
        async Task<string?> Send(string? id, string? text) => (await d.Rooms.SendAsync(Erika, id, text, true, default)).Error;
        Assert.Equal("denied", await Send(Guid.NewGuid().ToString(), "Hallo"));
        d.Rooms.Changed(new(Erika.Account, 0, 0, 0, 0, true));
        Assert.Equal("denied", await Send("keine-kennung", "Hallo"));
        Assert.Equal("denied", await Send(Guid.NewGuid().ToString(), " \n "));
        Assert.Equal("offline", await Send(Guid.NewGuid().ToString(), "Hallo"));
    }

    /// <summary>Gelöscht (ab 0.111.0): Die nächste Liste nennt sie nicht mehr. Ein offenes Fenster erfährt, dass auch das schon Gezeigte weg ist.</summary>
    [Fact]
    public async Task Deleted_conversation_disappears_from_an_open_window()
    {
        var device = new Device();
        device.Staff(Erika, 5, "Hallo");
        device.Staff(Max, 6, "Hallo");
        Assert.Equal(5, (await device.WaitAsync(() => device.Rooms.View(Erika, 0, true, false)!, v => v.Messages.Count == 1)).Start);
        await device.WaitAsync(() => device.Rooms.View(Max, 0, true, false)!, v => v.Messages.Count == 1);
        device.Rooms.Configure(new(true, true, "Beispiel IT-Service", "Muster GmbH", "#0d9488", null, [new(Max.Account, 6, 6, 0, 0, true)]));
        var gone = device.Rooms.View(Erika, 5, true, false)!;
        Assert.Empty(gone.Messages);
        Assert.Equal(long.MaxValue, gone.Start);
        Assert.Equal(6, device.Rooms.View(Max, 6, true, false)!.Start);
        // Danach beginnt ein neuer Chat, ohne das Alte.
        device.Stored.Remove(Erika.Account.ToLowerInvariant());
        device.Staff(Erika, 9, "Neu");
        var fresh = await device.WaitAsync(() => device.Rooms.View(Erika, 5, true, false)!, v => v.Messages.Count == 1);
        Assert.Equal((9, "Neu"), (fresh.Start, fresh.Messages[0].Text));
    }

    [Fact]
    public void Switched_off_forgets_everything()
    {
        var d = new Device();
        d.Staff(Erika, 5, "x");
        d.Rooms.Configure(new(false, false, "", "", "", null, []));
        Assert.Null(d.Rooms.View(Erika, 0, true, true));
        Assert.False(d.Rooms.AnyWaiting);
        Assert.False(d.Rooms.Shows(Erika.Account, true));
    }

    [Theory]
    [InlineData(" Hallo\r\nWelt\t! ", "Hallo\nWelt !")]
    [InlineData("a\0b\u0007c", "abc")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void Text_is_cleaned(string? text, string? expected) => Assert.Equal(expected, ChatLimits.Clean(text));

    [Fact]
    public void Text_has_a_limit()
    {
        Assert.NotNull(ChatLimits.Clean(new string('x', ChatLimits.Text)));
        Assert.Null(ChatLimits.Clean(new string('x', ChatLimits.Text + 1)));
    }

    [Fact]
    public void Rule_starts_switched_off_and_keeps_only_known_values()
    {
        var rule = new ChatRule();
        Assert.False(rule.Enabled);
        var clean = (rule with { Days = 12345, Provider = "  Beispiel\nIT  ", Reply = new string('a', 900) }).Clean();
        Assert.Equal((ChatRule.DefaultDays, "Beispiel IT", ChatRule.MaxReply), (clean.Days, clean.Provider, clean.Reply.Length));
        var old = new AgentEntity { OsPlatform = "windows", Architecture = "x64", AgentVersion = "0.73.0" };
        Assert.False((rule with { Enabled = true }).AppliesTo(old));
        Assert.True((rule with { Enabled = true }).AppliesTo(new AgentEntity { OsPlatform = "windows", Architecture = "x64", AgentVersion = "0.74.0" }));
    }

    [Theory]
    [InlineData("erika:x:1000:1000:Erika Beispiel,Raum 1,,:/home/erika:/bin/bash", "Erika Beispiel")]
    [InlineData("erika:x:1000:1000::/home/erika:/bin/bash", "")]
    [InlineData("", "")]
    public void Full_name_on_linux(string line, string expected) => Assert.Equal(expected, SessionPeople.Gecos(line));

    [Fact]
    public void Waiting_says_why_a_message_has_not_arrived()
    {
        var now = DateTimeOffset.UtcNow;
        var chat = new ChatEntity { LastStaffId = 5, DeliveredId = 4, LastUtc = now.AddMinutes(-1) };
        Assert.Equal("Wartet auf Anmeldung", ChatViews.Waiting(chat, true, now));
        Assert.Equal("Gerät offline", ChatViews.Waiting(chat, false, now));
        chat.LastUtc = now;
        Assert.Null(ChatViews.Waiting(chat, true, now));
        chat.DeliveredId = 5;
        Assert.Null(ChatViews.Waiting(chat, false, now.AddHours(1)));
    }
}
