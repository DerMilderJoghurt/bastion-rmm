//go:build unix

package autostart

import (
	"context"
	"os"
	"reflect"
	"strings"
	"testing"
	"time"

	"bastion-agent/unix/plist"
	"bastion-agent/unix/sys"
)

func eq(t *testing.T, got, want any) {
	t.Helper()
	if !reflect.DeepEqual(got, want) {
		t.Fatalf("ist   %v\nsoll  %v", got, want)
	}
}

// ---- cron ----

const crontab = `# Kommentar
PATH=/usr/bin:/bin
*/5 * * * * root /opt/check.sh --quick
#bastion-aus# 30 2 * * 1-5 backup /opt/backup.sh > /dev/null 2>&1
@reboot root /opt/start.sh
kaputt`

func TestCronLiestUndSchaltetEinzelneZeilen(t *testing.T) {
	jobs := ParseTable(crontab, true)
	var got []string
	for _, j := range jobs {
		got = append(got, Describe(j.When), map[bool]string{true: "an", false: "aus"}[j.Enabled])
	}
	eq(t, got, []string{"Alle 5 Minuten", "an", "Mo–Fr um 02:30", "aus", "Beim Start des Geräts", "an"})
	eq(t, []string{jobs[1].User, jobs[1].Env["PATH"]}, []string{"backup", "/usr/bin:/bin"})
	off, ok := SwitchLine(crontab, jobs[0].Line, false)
	eq(t, ok && strings.Contains(off, "\n#bastion-aus# */5 * * * * root /opt/check.sh --quick\n") && !ParseTable(off, true)[0].Enabled, true)
	// Wieder ein: Datei wie vorher, auch der Rest ist unberührt.
	back, _ := SwitchLine(off, jobs[0].Line, true)
	eq(t, back, crontab)
	_, ok = SwitchLine(crontab, "0 0 * * * root /opt/anders", false)
	eq(t, ok, false)
	_, ok = SwitchLine(crontab, jobs[0].Line, true)
	eq(t, ok, false)
	eq(t, ParseTable(crontab, false)[0].Command, "root /opt/check.sh --quick")
}

func TestCronAlsText(t *testing.T) {
	for when, text := range map[string]string{"0 3 * * *": "Täglich um 03:00", "15 * * * *": "Stündlich, Minute 15", "0 0 1 * *": "Monatlich am 1. um 00:00", "0 6 * * 0,3": "Wöchentlich: So, Mi um 06:00", "0 */6 * * *": "Alle 6 Stunden, Minute 0",
		"1-59/2 3 * 2 *": "1-59/2 3 * 2 *", "0 3 1 * 1": "0 3 1 * 1", "* * * * *": "Jede Minute", "0 3 * * mon": "0 3 * * mon"} {
		eq(t, Describe(when), text)
	}
	plain, ok := ShellCommand(`date +\%F`)
	eq(t, []any{plain, ok}, []any{"date +%F", true})
	_, ok = ShellCommand("mail root%Hallo")
	eq(t, ok, false)
	for command, want := range map[string]string{"test -x /usr/bin/certbot && certbot -q renew": "certbot", "[ -x /usr/lib/php/sessionclean ] && if [ ! -d /run/systemd/system ]; then /usr/lib/php/sessionclean; fi": "sessionclean", "cd /srv && python3 -u /srv/job.py": "python3 job.py"} {
		eq(t, title(command), want)
	}
}

func TestZeitplanVonCron(t *testing.T) {
	at := time.Date(2026, 12, 24, 18, 30, 5, 0, time.Local)
	for when, want := range map[string]string{"*/5 * * * *": "2026-12-24 18:35", "0 3 * * 1-5": "2026-12-25 03:00", "0 0 13 * 5": "2026-12-25 00:00", "0 0 29 feb *": "2028-02-29 00:00", "@monthly": "2027-01-01 00:00", "0 12 * * 7": "2026-12-27 12:00", "30 18 24 12 *": "2027-12-24 18:30"} {
		eq(t, ParseExpression(when).Next(at).Format("2006-01-02 15:04"), want)
	}
	for when, want := range map[string]string{"@reboot": "", "0 3 * * 1-5": "", "@often": "Diese Kurzform", "0 3 *": "Der Zeitplan braucht fünf", "60 * * * *": "Minute „60“ geht nicht, erlaubt ist 0 bis 59.", "0 0 * * 8": "Wochentag „8“", "0 0 30 2 *": "Diesen Tag gibt es nie.", "*/0 * * * *": "Minute", "5-1 * * * *": "Minute", "+5 * * * *": "Minute"} {
		if got := ExpressionProblem(when); !strings.HasPrefix(got, want) || want == "" && got != "" {
			t.Fatalf("%s: %s", when, got)
		}
	}
}

func TestCronZeilenWerdenGenauErsetzt(t *testing.T) {
	const text = "# Erster\n# Block\nPATH=/bin\n\n# Sicherung\n0 3 * * *  /opt/a.sh\n#bastion-aus# 5 4 * * * /opt/b.sh\n"
	const first = "0 3 * * *  /opt/a.sh"
	eq(t, []string{CommentOf(text, first, true), CommentOf(text, "5 4 * * * /opt/b.sh", false)}, []string{"Sicherung", ""})
	order := func(line *string, when, command, comment string, on bool) CronOrder {
		return CronOrder{Line: line, WasOn: true, User: "anna", When: when, Command: command, Comment: comment, Enabled: on}
	}
	save := func(text string, o CronOrder, withUser bool) string {
		s, ok := SaveLine(text, o, withUser)
		if !ok {
			return "fehlt"
		}
		return s
	}
	old := "# Sicherung\n" + first
	eq(t, save(text, order(sys.Ptr(first), "30 2  * * 1-5", "/opt/c.sh ", "Neu", true), false), strings.Replace(text, old, "# Neu\n30 2 * * 1-5 /opt/c.sh", 1))
	eq(t, save(text, order(sys.Ptr(first), "0 3 * * *", "/opt/a.sh", "", false), false), strings.Replace(text, old, "#bastion-aus# 0 3 * * * /opt/a.sh", 1))
	eq(t, save("a", order(nil, "@daily", "/opt/n.sh", "Neu", true), true), "a\n# Neu\n@daily anna /opt/n.sh\n")
	eq(t, save(text, order(sys.Ptr("9 9 * * * /weg"), "@daily", "x", "", true), false), "fehlt")
	got, _ := RemoveLine(text, first, true)
	eq(t, got, "# Erster\n# Block\nPATH=/bin\n\n#bastion-aus# 5 4 * * * /opt/b.sh\n")
	// Steht dieselbe Zeile ausgeschaltet da, ist es eine andere.
	_, ok := RemoveLine(text, first, false)
	eq(t, ok, false)
	// Kommentarblock und Kopf von crontab gehören keinem Job.
	got, _ = RemoveLine("# eins\n# zwei\n@daily x\n", "@daily x", true)
	eq(t, got, "# eins\n# zwei\n")
	eq(t, CommentOf("# (Cron version -- $Id$)\n@daily x\n", "@daily x", true), "")
	eq(t, withoutHead("# DO NOT EDIT THIS FILE - edit the master and reinstall.\n# (/tmp/x installed on Thu Dec 24 10:00:00 2026)\n# (Cron version -- $Id$)\n# mein\n"), "# mein\n")
	for _, bad := range []CronOrder{order(nil, "x", "a", "", true), order(nil, "@daily", " ", "", true), order(nil, "@daily", "a\nb", "", true), order(nil, "@daily", "a", "x\ny", true), {When: "@daily", Command: "a", User: "a b"}} {
		if bad.Problem() == "" {
			t.Fatalf("angenommen: %+v", bad)
		}
	}
}

// ---- systemd ----

func TestTimerVonSystemd(t *testing.T) {
	timers := parseTimers(`Thu 2026-12-24 00:00:00 UTC 6h left       Wed 2026-12-23 00:00:12 UTC 17h ago      logrotate.timer  logrotate.service
-                           -             Tue 2026-12-22 10:00:00 UTC 1 day ago    einmal.timer     einmal.service
-                           -             -                           -            nie.timer        nie.service

3 timers listed.`)
	var got []string
	at := func(x *time.Time) string {
		if x == nil {
			return "-"
		}
		return x.Format(time.DateTime)
	}
	for _, x := range timers {
		got = append(got, x.unit+" "+at(x.next)+" "+at(x.last))
	}
	eq(t, got, []string{"logrotate.timer 2026-12-24 00:00:00 2026-12-23 00:00:12", "einmal.timer - 2026-12-22 10:00:00", "nie.timer - -"})

	show := parseShow(`Id=logrotate.timer
Unit=logrotate.service
Description=Daily rotation of log files
UnitFileState=enabled
ActiveState=active
FragmentPath=/usr/lib/systemd/system/logrotate.timer
TimersCalendar={ OnCalendar=*-*-* 00:00:00 ; next_elapse=Thu 2026-12-24 00:00:00 UTC }

Id=logrotate.service
ActiveState=inactive
Result=exit-code
ExecMainStatus=1
ExecStart={ path=/usr/sbin/logrotate ; argv[]=/usr/sbin/logrotate /etc/logrotate.conf ; ignore_errors=no ; status=1/FAILURE }`)
	e := timerItem("logrotate.timer", show["logrotate.timer"], timers[0], show).entry()
	eq(t, []any{e.Name, e.Enabled, e.System, e.CanToggle, e.Schedule, e.Command, e.Failed, e.Result}, []any{"logrotate", true, true, true, "Täglich um 00:00", "/usr/sbin/logrotate /etc/logrotate.conf", true, "Fehlgeschlagen (exit-code, Code 1)"})
	e = timerItem("x.timer", properties{"UnitFileState": "masked"}, timerTimes{}, nil).entry()
	eq(t, []bool{e.CanToggle, e.CanRun}, []bool{false, false})
}

func TestZeitplaeneVonSystemd(t *testing.T) {
	for text, want := range map[string]string{"*-*-* *:00/15:00": "Alle 15 Minuten", "*-*-* *:00:00": "Stündlich", "*-*-* 00/6:00:00": "Alle 6 Stunden", "Mon..Fri *-*-* 03:00:00": "Mo–Fr um 03:00", "Mon,Sat..Sun *-*-* 03:00:00": "Wöchentlich: Mo, Sa–So um 03:00",
		"*-*-01,15 06:30:00": "Monatlich am 1., 15. um 06:30", "*-*-* 06,18:00:00": "Täglich um 06:00, 18:00", "2026-12-24 10:00:00": "2026-12-24 10:00:00"} {
		eq(t, calendar(text), want)
	}
	eq(t, timerSchedule(properties{"TimersMonotonic": "{ OnBootUSec=15min ; next_elapse=0 }\n{ OnUnitActiveUSec=1d ; next_elapse=0 }"}), "15 min nach dem Start; Alle 1 Tag")
}

func TestEigeneAufgaben(t *testing.T) {
	p := Plan{Name: "Büro & 100 %", Kind: weekly, Command: sys.Ptr(`echo "$HOME" 5% 'a'`), User: "anna", Time: "03:05", Weekdays: []int{1, 7}}
	timer, err := timerUnit(p)
	eq(t, err, nil)
	eq(t, strings.Contains(timer, "Description=Büro & 100 %%\n") && strings.Contains(timer, "OnCalendar=Mon,Sun *-*-* 03:05:00\nPersistent=true"), true)
	eq(t, strings.Contains(serviceUnit(p), "User=anna\nExecStart=/bin/sh -c \"echo \\\"$$HOME\\\" 5%% 'a'\"\n"), true)
	write := func(p Plan) string { s, _ := timerUnit(p); return s }
	eq(t, decode(timer, unitMark, write), &p)
	// Von Hand geändert gilt die Beschreibung nicht mehr.
	eq(t, decode(strings.Replace(timer, "03:05:00", "04:05:00", 1), unitMark, write), (*Plan)(nil))

	when := func(p Plan) string { s, _ := cronWhen(p); return s }
	eq(t, []string{when(p), when(Plan{Kind: interval, Minutes: 120}), when(Plan{Kind: monthly, Time: "00:00", Days: []int{1, 15}}), when(Plan{Kind: interval, Minutes: 7})}, []string{"5 3 * * 0,1", "0 */2 * * *", "0 0 1,15 * *", ""})
	for _, line := range []string{"@reboot", "*/5 * * * *", "0 3 * * *", "0 6 * * 0,3", "0 0 1,15 * *", "1-5 3 * * *", "0 3 1 * 1"} {
		eq(t, when(cronPlan("x", line, "y", "root")), line)
	}
	eq(t, cronPlan("x", "30 2 * * 1-5", "y", "anna").Weekdays, []int{1, 2, 3, 4, 5})
	eq(t, []string{slug("Büro – Sicherung!"), slug("???")}, []string{"buero-sicherung", "aufgabe"})
}

func TestAngabenZurAufgabe(t *testing.T) {
	for text, want := range map[string]string{
		`{"name":"A","kind":"daily","command":"x","time":"03:00"}`: "", `{"name":"A","kind":"daily","command":"x"}`: "Bitte eine Uhrzeit", `{"name":"a/b","kind":"boot","command":"x"}`: "Bitte einen Namen", `{"name":"A","kind":"boot"}`: "Bitte einen Befehl",
		`{"name":"A","kind":"logon","command":"x"}`: "Diesen Zeitplan gibt es nur unter Windows.", `{"name":"A","kind":"weekly","command":"x","time":"03:00","weekdays":[8]}`: "Bitte mindestens einen Wochentag", `{"name":"A","kind":"cron","command":"x","cron":"@daily"}`: "Der Zeitplan passt nicht",
		`{"name":"A","kind":"boot","command":"x","user":"keep"}`: "Bitte einen gültigen Benutzer", `{"name":"A","kind":"boot","command":"a\nb"}`: "Programm und Befehl", `{"name":"A"}`: "Die Angaben zur Aufgabe sind unlesbar.", `x`: "Die Angaben zur Aufgabe sind unlesbar.",
	} {
		_, err := checked(text, false)
		if (err == nil) != (want == "") || err != nil && !strings.HasPrefix(err.Error(), want) {
			t.Fatalf("%s: %v", text, err)
		}
	}
	p, err := checked(`{"name":"","kind":"keep","user":"keep"}`, true)
	eq(t, err, nil)
	old := Plan{Name: "A", Kind: daily, Command: sys.Ptr("x"), User: asSystem, Time: "01:00"}
	eq(t, old.changed(p), old)
}

func TestAutostartDerOberflaeche(t *testing.T) {
	eq(t, desktopEntry("[Desktop Entry]\nName=Notiz\nExec=/usr/bin/notiz --leise\nName=Zweiter\n[Desktop Action x]\nExec=anders\n"), map[string]string{"Name": "Notiz", "Exec": "/usr/bin/notiz --leise"})
}

// ---- launchd ----

func TestZeitplaeneVonLaunchd(t *testing.T) {
	for _, x := range []struct {
		d    plist.Dict
		kind string
		task bool
		want string
	}{
		{plist.Dict{"StartInterval": int64(21600)}, "agent", true, "Alle 6 Stunden"},
		{plist.Dict{"StartInterval": int64(90)}, "agent", true, "Alle 2 Minuten"},
		{plist.Dict{"StartCalendarInterval": plist.Dict{"Hour": int64(4), "Minute": int64(30)}}, "agent", true, "Täglich um 04:30"},
		{plist.Dict{"StartCalendarInterval": []any{plist.Dict{"Weekday": int64(1), "Hour": int64(4)}}}, "agent", true, "Wöchentlich: Mo um 04:00"},
		{plist.Dict{"RunAtLoad": true}, "agent", false, "Bei der Anmeldung"},
		{plist.Dict{"KeepAlive": true, "RunAtLoad": true}, "daemon", false, "Läuft dauernd"},
		{plist.Dict{}, "daemon", false, "Bei Bedarf"},
	} {
		task, text := macSchedule(x.d, x.kind)
		eq(t, []any{task, text}, []any{x.task, x.want})
	}
	e := fromPlist("/Library/LaunchDaemons/x.plist", plist.Dict{"Label": "com.example.job", "ProgramArguments": []any{"/usr/local/bin/job", "-v"}}, "daemon", "")
	eq(t, []string{e.Name, e.Command, e.User}, []string{"com.example.job", "/usr/local/bin/job -v", "root"})
	eq(t, fromPlist("/x.plist", plist.Dict{"Label": "a;b"}, "daemon", ""), (*Entry)(nil))

	p := Plan{Name: "A", Kind: weekly, Command: sys.Ptr(`echo "a" & b < c`), User: "anna", Time: "03:05", Weekdays: []int{1}}
	text, _ := plistText(p, "de.bastion-rmm.task.a")
	eq(t, decode(text, plistMark, func(p Plan) string { s, _ := plistText(p, "de.bastion-rmm.task.a"); return s }), &p)
	d := plist.Parse([]byte(text)).(plist.Dict)
	eq(t, []any{d.List("ProgramArguments")[2], d.Text("UserName"), calendarText(d.List("StartCalendarInterval")[0].(plist.Dict))}, []any{`echo "a" & b < c`, "anna", "Wöchentlich: Mo um 03:05"})
}

func TestReal(t *testing.T) {
	if os.Getenv("BASTION_TEST_REAL") != "1" {
		t.Skip("nur mit BASTION_TEST_REAL=1")
	}
	all, notes := Entries(context.Background())
	for _, e := range all {
		t.Log(sys.JSON(e))
	}
	t.Log(notes, len(sys.Packed(state{all, notes, 0})))
}

// TestRealChange legt eine Aufgabe an, ändert, schaltet und löscht sie.
func TestRealChange(t *testing.T) {
	if os.Getenv("BASTION_TEST_REAL") != "1" {
		t.Skip("nur mit BASTION_TEST_REAL=1")
	}
	ctx := context.Background()
	do := func(args sys.Args) sys.Result {
		got := act(ctx, sys.Request{Args: args})
		if !got.Ok {
			t.Fatal(got.Message)
		}
		return got
	}
	id := func() string {
		all, _ := Entries(ctx)
		for _, e := range all {
			if e.Name == "Bastion Prüfung" {
				t.Log(sys.JSON(e))
				return e.Id
			}
		}
		return ""
	}
	_ = os.Remove("/tmp/bastion-lauf")
	do(sys.Args{"op": "create", "plan": `{"name":"Bastion Prüfung","kind":"daily","command":"echo 100% > /tmp/bastion-lauf","time":"03:05"}`})
	do(sys.Args{"op": "run", "id": id()})
	time.Sleep(time.Second)
	eq(t, fileText("/tmp/bastion-lauf"), "100%\n")
	eq(t, *do(sys.Args{"op": "plan", "id": id()}).Output, `{"name":"Bastion Prüfung","kind":"daily","command":"echo 100% > /tmp/bastion-lauf","user":"system","time":"03:05"}`)
	do(sys.Args{"op": "edit", "id": id(), "plan": `{"name":"x","kind":"interval","command":"true","minutes":30,"user":"keep"}`})
	do(sys.Args{"op": "toggle", "id": id(), "on": "0"})
	do(sys.Args{"op": "delete", "id": id()})
	eq(t, id(), "")
}

// TestWieDerNetAgent vergleicht mit Dateien, die der .NET-Agent zu denselben Aufgaben geschrieben hat.
func TestWieDerNetAgent(t *testing.T) {
	want, err := os.ReadFile("testdata/dotnet.txt")
	if err != nil {
		t.Fatal(err)
	}
	p := Plan{Name: "Büro & 100 % 😀", Kind: weekly, Command: sys.Ptr("echo \"$HOME\" 5% 'a' `b` <c> + \\d"), User: "anna", Time: "03:05", Weekdays: []int{1, 7}}
	timer, _ := timerUnit(p)
	got := "=T=\n" + timer + "\n=S=\n" + serviceUnit(p) + "\n"
	for _, change := range []func(*Plan){func(*Plan) {}, func(p *Plan) { p.Kind, p.Time, p.Weekdays, p.User = boot, "", nil, asSystem }, func(p *Plan) { p.Kind, p.Time, p.Weekdays, p.Minutes = interval, "", nil, 5 },
		func(p *Plan) { p.Kind, p.Weekdays = daily, nil }, func(p *Plan) { p.Kind, p.Weekdays, p.Days = monthly, nil, []int{1, 15} }} {
		q := p
		change(&q)
		text, _ := plistText(q, "de.bastion-rmm.task.a")
		got += "=M=\n" + text + "\n"
	}
	a, b := strings.Split(got, "\n"), strings.Split(string(want), "\n")
	for i := range min(len(a), len(b)) {
		eq(t, a[i], b[i])
	}
	eq(t, len(a), len(b))
}
