using Bastion.Server.Checks;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using static Bastion.Server.Customers.MaintenanceWindows;

namespace Bastion.Tests;

/// <summary>Neu in 0.97.2: Wartungen als Fenster, einmalig, wiederkehrend und bis ein Gerät wieder online ist.</summary>
public class MaintenanceWindowTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"), NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    private static readonly DateTimeOffset At = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Customer = Guid.NewGuid(), Site = Guid.NewGuid();

    private static MaintenanceWindowEntity Window(string kind, int days = 0, int start = 0, int minutes = 60, int day = 0) => new() { Id = Guid.NewGuid(), Name = "Neustart", Kind = kind, Days = days, StartMinute = start, Minutes = minutes, MonthDay = day };
    private static MaintenanceWindowEntity Now(double hours) => new() { Id = Guid.NewGuid(), Name = "Umbau", Kind = Once, StartUtc = At, EndUtc = At.AddHours(hours) };
    private static Device Pc(TimeZoneInfo? zone = null, bool? online = true, DateTimeOffset? seen = null, bool rebooted = true) => new(Guid.NewGuid(), false, "PC", Site, "Büro", Customer, "Beispiel GmbH", zone ?? Berlin, online, seen, rebooted);
    private static MaintenanceWindowEntity For(MaintenanceWindowEntity w, params Device[] devices) { foreach (var d in devices) MaintenanceService.RowOf(w, d); return w; }
    private static Dictionary<Target, Wanted> PlanOf(DateTimeOffset now, IReadOnlyCollection<Device> devices, params MaintenanceWindowEntity[] windows) => Plan(windows, devices, _ => Berlin, now, TimeSpan.Zero);

    /// <summary>„Wartungsmodus setzen“ im Rechtsklickmenü öffnet das Fenster an Ort und Stelle, und kein Eintrag dort zeigt auf ein Fenster, das es am Gerät nicht mehr gibt.</summary>
    [Fact]
    public void The_device_menu_opens_only_dialogs_that_exist()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "CHANGELOG.md"))) root = root.Parent!;
        var server = Path.Combine(root.FullName, "src", "Bastion.Server");
        var menu = File.ReadAllText(Path.Combine(server, "wwwroot", "js", "device-menu.js"));
        Assert.Contains("bastionMaintain(", menu);
        Assert.Contains("window.bastionMaintain = ", File.ReadAllText(Path.Combine(server, "wwwroot", "js", "maintenances.js")));
        var pages = string.Concat(Directory.EnumerateFiles(Path.Combine(server, "Pages"), "*.cshtml", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.All(System.Text.RegularExpressions.Regex.Matches(menu, @"\?open=([\w-]+)").Select(m => m.Groups[1].Value), id => Assert.Contains($"id=\"{id}\"", pages));
    }

    // ---- Zeiten ----

    [Fact]
    public void A_window_goes_past_midnight()
    {
        // Dienstag, 23 Uhr bis Mittwoch 1 Uhr in Berlin
        var w = Window(Weekly, 1 << 1, 23 * 60, 120);
        var start = new DateTimeOffset(2026, 12, 15, 22, 0, 0, TimeSpan.Zero);
        Assert.Null(Running(w, Berlin, start.AddMinutes(-1)));
        Assert.Equal(new Slot(start, start.AddHours(2)), Running(w, Berlin, start.AddMinutes(110)));
        Assert.Null(Running(w, Berlin, start.AddHours(2)));
        Assert.Equal(start.AddDays(7), Next(w, Berlin, start.AddMinutes(1)));
        Assert.Equal("Di 23:00 bis 01:00", Text(w));
    }

    [Fact]
    public void The_time_stays_the_same_in_summer()
    {
        var w = Window(Daily, start: 180);
        Assert.Equal(new DateTimeOffset(2026, 7, 2, 1, 0, 0, TimeSpan.Zero), Next(w, Berlin, new(2026, 7, 1, 12, 0, 0, TimeSpan.Zero)));
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 2, 0, 0, TimeSpan.Zero), Next(w, Berlin, new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero)));
        Assert.Equal("Täglich 03:00 bis 04:00", Text(w));
    }

    [Fact]
    public void A_monthly_window_finds_the_next_month()
    {
        var w = Window(Monthly, start: 60, day: 28);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero), Next(w, Berlin, At));
        Assert.Equal(new DateTimeOffset(2027, 1, 28, 0, 0, 0, TimeSpan.Zero), Next(w, Berlin, new(2026, 12, 28, 0, 30, 0, TimeSpan.Zero)));
        Assert.Equal("Am 28. im Monat 01:00 bis 02:00", Text(w));
    }

    [Fact]
    public void Ending_early_skips_only_this_time()
    {
        var w = Window(Daily, start: 11 * 60);
        Assert.NotNull(Current(w, Berlin, At));
        w.SkipUntilUtc = At.AddHours(1);
        Assert.Null(Current(w, Berlin, At.AddMinutes(5)));
        Assert.NotNull(Current(w, Berlin, At.AddDays(1)));
        Assert.Equal(Recurring, State(w, Berlin, At.AddMinutes(5)));
    }

    [Fact]
    public void States_follow_the_clock()
    {
        var once = Now(2);
        Assert.Equal([Planned, Active, Ended], new[] { -1, 1, 3 }.Select(h => State(once, Berlin, At.AddHours(h))));
        once.EndUtc = null;
        Assert.Equal(Active, State(once, Berlin, At.AddYears(5)));
        Assert.Equal("Bis auf Weiteres", Text(once));
        once.EndedUtc = At.AddHours(1);
        Assert.Equal(Ended, State(once, Berlin, At.AddHours(2)));
        Assert.Equal(Off, State(new() { Kind = Daily, Minutes = 60, Enabled = false }, Berlin, At));
        Assert.Equal(Standby, State(new() { Kind = Standby, StartUtc = At }, Berlin, At));
    }

    [Theory]
    [InlineData(Daily, 0, 0, 60, 0, true)]
    [InlineData(Daily, 0, 0, 4, 0, false)]
    [InlineData(Daily, 0, -1, 60, 0, false)]
    [InlineData(Weekly, 0, 0, 60, 0, false)]
    [InlineData(Weekly, 31, 0, 1440, 0, true)]
    [InlineData(Monthly, 0, 0, 60, 28, true)]
    [InlineData(Monthly, 0, 0, 60, 29, false)]
    [InlineData(Once, 0, 0, 0, 0, false)]
    [InlineData("job", 0, 0, 60, 0, false)]
    public void Wrong_entries_are_refused(string kind, int days, int start, int minutes, int day, bool fine) => Assert.Equal(fine, Problem(Window(kind, days, start, minutes, day)) is null);

    [Fact]
    public void Rules_need_a_name_and_repeat()
    {
        Assert.NotNull(MaintenanceRule.Fresh.Problem);
        var rule = (MaintenanceRule.Fresh with { Name = " Nachts " }).Clean();
        Assert.Null(rule.Problem);
        Assert.Equal("Nachts: Montag bis Freitag 22:00 bis 23:00", rule.Text);
        Assert.NotNull((rule with { Kind = Standby }).Problem);
        Assert.Equal(rule, MaintenanceRule.Of(rule.Fill(new())));
    }

    // ---- Für wen ----

    [Fact]
    public void A_customer_is_set_as_a_whole_until_something_differs()
    {
        Device a = Pc(), b = Pc();
        var w = Now(2); w.CustomerId = Customer;
        Assert.Equal([new Target(Level.Customer, Customer)], PlanOf(At, [a, b], w).Keys);
        MaintenanceService.TakeOut(w, a, [a, b], At, "Dana");
        Assert.Equal([new Target(Level.Agent, b.Id)], PlanOf(At, [a, b], w).Keys);
        Assert.Null(w.EndedUtc);
        MaintenanceService.TakeOut(w, b, [a, b], At, "Dana");
        Assert.Equal(At, w.EndedUtc);
        Assert.Empty(PlanOf(At, [a, b], w));
    }

    [Fact]
    public void Each_device_follows_its_own_clock()
    {
        Device here = Pc(), there = Pc(NewYork);
        var w = Window(Daily, start: 11 * 60); w.SiteId = Site;
        Assert.Equal([new Target(Level.Agent, here.Id)], PlanOf(At, [here, there], w).Keys);
        Assert.Equal([new Target(Level.Agent, there.Id)], PlanOf(At.AddHours(6), [here, there], w).Keys);
        Assert.Equal([new Target(Level.Site, Site)], PlanOf(At, [here], w).Keys);
    }

    [Fact]
    public void The_latest_end_wins_and_one_pause_is_enough()
    {
        var d = Pc();
        MaintenanceWindowEntity first = For(Now(1), d), second = For(Now(5), d), off = For(Now(9), d);
        (first.PauseChecks, off.Enabled) = (true, false);
        var wanted = Assert.Single(PlanOf(At, [d], first, second, off)).Value;
        Assert.Equal((At.AddHours(5), true, second), (wanted.Until, wanted.Paused, wanted.Window));
        Assert.False(Assert.Single(PlanOf(At.AddHours(2), [d], first, second, off)).Value.Paused);
    }

    // ---- Bis das Gerät wieder da ist ----

    private static MaintenanceWindowEntity Waiting(Device d) => For(new() { Id = Guid.NewGuid(), Kind = Standby, Name = "Lager", StartUtc = At }, d);

    [Fact]
    public void Hot_standby_ends_after_an_absence_but_not_after_a_restart()
    {
        var d = Pc();
        var w = Waiting(d);
        var row = w.Devices[0];
        bool Step(double minutes, bool online) => Track(w, row, d with { Online = online, LastSeen = online ? At.AddMinutes(minutes) : row.AwayUtc ?? At.AddMinutes(minutes) }, At.AddMinutes(minutes), At.AddDays(-1));
        Assert.False(Step(1, true));
        // Fünf Minuten weg, das war nur ein Neustart.
        Assert.False(Step(10, false)); Assert.False(Step(15, true)); Assert.False(Step(60, true));
        Assert.Null(row.AwayUtc);
        // Zwei Stunden weg, dann wieder da. Bis alles läuft, dauert es noch etwas.
        Assert.False(Step(100, false)); Assert.False(Step(220, false)); Assert.False(Step(221, true));
        Assert.False(Step(223, true));
        Assert.True(Step(226, true));
        Assert.Equal((At.AddMinutes(226), null), (row.LeftUtc, row.LeftBy));
        Assert.Empty(PlanOf(At.AddMinutes(227), [d], w));
    }

    [Fact]
    public void A_restarted_server_knows_nothing_about_the_time_before()
    {
        var d = Pc(online: false, seen: At.AddMinutes(1));
        var w = Waiting(d);
        // Bastion selbst lief bis eben nicht, also war vielleicht nur Bastion weg.
        Assert.False(Track(w, w.Devices[0], d, At.AddHours(5), At.AddHours(5)));
        Assert.False(Track(w, w.Devices[0], d with { Online = true }, At.AddHours(5).AddMinutes(1), At.AddHours(5)));
        Assert.False(Track(w, w.Devices[0], d with { Online = true }, At.AddHours(5).AddMinutes(10), At.AddHours(5)));
        Assert.Null(w.Devices[0].LeftUtc);
        // Weiß Bastion es nicht, ändert sich nichts.
        Assert.False(Track(w, w.Devices[0], d with { Online = null }, At.AddHours(9), At));
    }

    [Fact]
    public void An_update_restart_ends_when_the_device_has_really_restarted()
    {
        var d = Pc(rebooted: false);
        var w = For(Now(1), d);
        w.UntilBack = true;
        Assert.False(Track(w, w.Devices[0], d, At.AddMinutes(10), At));
        // Der Neustart ging so schnell, dass Bastion das Gerät nie vermisst hat.
        Assert.False(Track(w, w.Devices[0], d with { Rebooted = true }, At.AddMinutes(11), At));
        Assert.True(Track(w, w.Devices[0], d with { Rebooted = true }, At.AddMinutes(16), At));
        Assert.True(UpdateLimit <= TimeSpan.FromHours(1));
    }

    /// <summary>Über die API gibt man nur an, was zur Art der Wartung gehört. Eine Zahl ohne „?“ wäre dort Pflicht.</summary>
    [Theory, InlineData("OnPostCreateAsync"), InlineData("OnPostSaveAsync")]
    public void Times_that_do_not_belong_to_the_kind_can_be_left_out(string handler)
    {
        var needed = typeof(Bastion.Server.Pages.Maintenances.IndexModel).GetMethod(handler)!.GetParameters()
            .Where(p => p.ParameterType.IsValueType && Nullable.GetUnderlyingType(p.ParameterType) is null && p.ParameterType != typeof(CancellationToken)).Select(p => p.Name);
        Assert.Subset(new HashSet<string?> { "id", "window" }, needed.ToHashSet());
    }
}
