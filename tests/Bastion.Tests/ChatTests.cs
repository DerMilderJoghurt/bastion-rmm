using System.Text.Json;
using Bastion.Agent.Interface;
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
        Assert.False(d.Rooms.Open(Erika).Ok); // kein Fenster offen, die Meldung öffnet eins
        d.Rooms.View(Erika, 0, true, active: false);
        Assert.False(d.Rooms.Notice(Erika).Quit); // offen, aber hinter anderen Fenstern
        Assert.True(d.Rooms.Open(Erika).Ok);
        Assert.True(d.Rooms.View(Erika, 0, true, true)!.Front);
        Assert.False(d.Rooms.View(Erika, 0, true, true)!.Front); // nur einmal
        Assert.True(d.Rooms.Notice(Erika).Quit); // das Fenster ist vorn
        d.Clock.Now += TimeSpan.FromSeconds(10);
        Assert.False(d.Rooms.Notice(Erika).Quit);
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
