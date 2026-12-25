//go:build unix

// Package autostart zeigt, was auf dem Gerät von selbst startet: Timer von systemd, cron, launchd und der Autostart der Oberfläche. Es schaltet,
// startet, ändert und löscht diese Einträge und legt neue Aufgaben an.
package autostart

import (
	"fmt"
	"slices"
	"strconv"
	"strings"
	"time"
)

// Expression ist ein Zeitplan in der Schreibweise von cron.
type Expression struct {
	minutes, hours, days, months, weekdays []bool
	// Sind Tag und Wochentag beide eingeschränkt, reicht cron eines von beiden.
	anyDay, anyWeekday bool
}

var (
	monthNames   = []string{"jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"}
	weekdayNames = []string{"sun", "mon", "tue", "wed", "thu", "fri", "sat"}
	shortForms   = map[string]string{"@hourly": "0 * * * *", "@daily": "0 0 * * *", "@midnight": "0 0 * * *", "@weekly": "0 0 * * 0", "@monthly": "0 0 1 * *", "@yearly": "0 0 1 1 *", "@annually": "0 0 1 1 *"}
	cronFields   = []struct {
		name     string
		from, to int
		names    []string
	}{{"Minute", 0, 59, nil}, {"Stunde", 0, 23, nil}, {"Tag", 1, 31, nil}, {"Monat", 1, 12, monthNames}, {"Wochentag", 0, 7, weekdayNames}}
)

// ParseExpression ergibt nil, wenn cron den Zeitplan nicht verstünde. @reboot hat keinen Zeitpunkt und ergibt ebenfalls nil.
func ParseExpression(when string) *Expression {
	when = strings.ToLower(strings.TrimSpace(when))
	if long, ok := shortForms[when]; ok {
		when = long
	}
	f := strings.Fields(when)
	if len(f) != 5 {
		return nil
	}
	var sets [5][]bool
	for i, x := range cronFields {
		if sets[i] = cronField(f[i], x.from, x.to, x.names); sets[i] == nil {
			return nil
		}
	}
	sets[4][0] = sets[4][0] || sets[4][7]
	return &Expression{sets[0], sets[1], sets[2], sets[3], sets[4], f[2][0] == '*', f[4][0] == '*'}
}

// ExpressionProblem sagt, was am Zeitplan nicht stimmt, leer = in Ordnung.
func ExpressionProblem(when string) string {
	when = strings.TrimSpace(when)
	if strings.EqualFold(when, "@reboot") {
		return ""
	}
	if e := ParseExpression(when); e != nil && !e.Next(time.Date(2027, 1, 1, 0, 0, 0, 0, time.UTC)).IsZero() {
		return ""
	}
	f := strings.Fields(when)
	if strings.HasPrefix(when, "@") {
		return "Diese Kurzform kennt cron nicht. Es gibt @reboot, @hourly, @daily, @weekly, @monthly und @yearly."
	}
	if len(f) != 5 {
		return "Der Zeitplan braucht fünf Angaben: Minute, Stunde, Tag, Monat, Wochentag."
	}
	for i, x := range cronFields {
		if cronField(f[i], x.from, x.to, x.names) == nil {
			return fmt.Sprintf("%s „%s“ geht nicht, erlaubt ist %d bis %d.", x.name, f[i], x.from, x.to)
		}
	}
	return "Diesen Tag gibt es nie."
}

func number(s string) (int, bool) {
	if s == "" || strings.Trim(s, "0123456789") != "" {
		return -1, false
	}
	n, err := strconv.Atoi(s)
	return n, err == nil
}

func cronField(text string, from, to int, names []string) []bool {
	value := func(s string) int {
		if n, ok := number(s); ok {
			return n
		}
		if i := slices.Index(names, strings.ToLower(s)); i >= 0 {
			return i + from
		}
		return -1
	}
	set := make([]bool, to+1)
	for part := range strings.SplitSeq(text, ",") {
		span, by, stepped := strings.Cut(part, "/")
		step := 1
		if stepped {
			if step, _ = number(by); step <= 0 {
				return nil
			}
		}
		var low, high int
		if a, b, isRange := strings.Cut(span, "-"); span == "*" {
			low, high = from, to
			if to == 7 {
				high = 6
			}
		} else if isRange {
			low, high = value(a), value(b)
		} else {
			low = value(span)
			if high = low; stepped {
				high = to
			}
		}
		if low < from || high > to || low > high {
			return nil
		}
		for i := low; i <= high; i += step {
			set[i] = true
		}
	}
	return set
}

// Next ist der nächste Zeitpunkt nach after auf der Uhr des Geräts, Null, wenn es in den nächsten acht Jahren keinen gibt.
func (e *Expression) Next(after time.Time) time.Time {
	if e == nil {
		return time.Time{}
	}
	// Gerechnet wird mit der Uhrzeit allein: cron springt bei der Zeitumstellung nicht mit.
	at := time.Date(after.Year(), after.Month(), after.Day(), after.Hour(), after.Minute()+1, 0, 0, time.UTC)
	for end := at.AddDate(8, 0, 0); at.Before(end); {
		y, m, d := at.Date()
		day, weekday := e.days[d], e.weekdays[at.Weekday()]
		fits := day || weekday
		if e.anyDay || e.anyWeekday {
			fits = day && weekday
		}
		switch {
		case !e.months[m]:
			at = time.Date(y, m+1, 1, 0, 0, 0, 0, time.UTC)
		case !fits:
			at = time.Date(y, m, d+1, 0, 0, 0, 0, time.UTC)
		case !e.hours[at.Hour()]:
			at = time.Date(y, m, d, at.Hour()+1, 0, 0, 0, time.UTC)
		case !e.minutes[at.Minute()]:
			at = at.Add(time.Minute)
		default:
			return time.Date(y, m, d, at.Hour(), at.Minute(), 0, 0, after.Location())
		}
	}
	return time.Time{}
}

var dayNames = []string{"So", "Mo", "Di", "Mi", "Do", "Fr", "Sa", "So"}

// Describe macht aus üblichen Zeitplänen Text, alles andere bleibt in der Schreibweise von cron.
func Describe(when string) string {
	switch when {
	case "@reboot":
		return "Beim Start des Geräts"
	case "@hourly":
		return "Stündlich"
	case "@daily", "@midnight":
		return "Täglich um 00:00"
	case "@weekly":
		return "Wöchentlich: So um 00:00"
	case "@monthly":
		return "Monatlich am 1. um 00:00"
	case "@yearly", "@annually":
		return "Jährlich am 1. Januar"
	}
	f := strings.Split(when, " ")
	if len(f) != 5 || f[3] != "*" {
		return when
	}
	minute, hour, day, weekday := f[0], f[1], f[2], f[4]
	every := func(field string) int {
		if n, ok := number(strings.TrimPrefix(field, "*/")); ok && strings.HasPrefix(field, "*/") && n > 1 {
			return n
		}
		return 0
	}
	at, plain := number(minute)
	always := day == "*" && weekday == "*"
	if always && hour == "*" {
		switch {
		case minute == "*":
			return "Jede Minute"
		case every(minute) > 0:
			return fmt.Sprintf("Alle %d Minuten", every(minute))
		case plain && at == 0:
			return "Stündlich"
		case plain:
			return fmt.Sprintf("Stündlich, Minute %d", at)
		}
	}
	if h := every(hour); always && h > 0 && plain {
		return fmt.Sprintf("Alle %d Stunden, Minute %s", h, minute)
	}
	hours, ok := numbers(hour)
	if !plain || !ok {
		return when
	}
	var times []string
	for _, h := range hours {
		times = append(times, fmt.Sprintf("%02d:%02d", h, at))
	}
	clock := "um " + strings.Join(times, ", ")
	switch {
	case always:
		return "Täglich " + clock
	case day == "*" && weekday == "1-5":
		return "Mo–Fr " + clock
	case day == "*":
		if on, ok := numbers(weekday); ok && slices.Max(on) <= 7 {
			var names []string
			for _, d := range on {
				names = append(names, dayNames[d])
			}
			return "Wöchentlich: " + strings.Join(names, ", ") + " " + clock
		}
	case weekday == "*":
		if on, ok := numbers(day); ok {
			return "Monatlich am " + dots(on) + " " + clock
		}
	}
	return when
}

// numbers liest eine Aufzählung wie „1,15“.
func numbers(text string) ([]int, bool) {
	var list []int
	for part := range strings.SplitSeq(text, ",") {
		n, ok := number(part)
		if !ok {
			return nil, false
		}
		list = append(list, n)
	}
	return list, true
}

// dots schreibt Tage als „1., 15.“.
func dots(days []int) string {
	var list []string
	for _, d := range days {
		list = append(list, strconv.Itoa(d)+".")
	}
	return strings.Join(list, ", ")
}
