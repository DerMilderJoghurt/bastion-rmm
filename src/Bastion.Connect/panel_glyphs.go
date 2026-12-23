package main

import (
	"image/color"
	"math"
	"strconv"
	"strings"
	"sync"
)

// Symbole als Linienzüge auf 24 × 24: Punkte „x,y“, Züge getrennt mit „;“, „o x y r“ ist ein Kreis.
var glyphs = map[string]string{
	"device": "3,5 21,5 21,16 3,16 3,5;8,20 16,20;12,16 12,20", "hardware": "7,7 17,7 17,17 7,17 7,7;10,3 10,7;14,3 14,7;10,17 10,21;14,17 14,21;3,10 7,10;3,14 7,14;17,10 21,10;17,14 21,14",
	"software": "4,8 12,4 20,8 20,16 12,20 4,16 4,8;4,8 12,12 20,8;12,12 12,20", "tools": "14,7 17,4 20,7 17,10 14,7;14.5,9.5 5,19;4,5 8,9;15,15 20,20",
	"updates": "20,12 18,17 13,20 8,19 5,15.5;4,12 6,7 11,4 16,5 19,8.5;19,4 19,8.5 14.5,8.5;5,20 5,15.5 9.5,15.5",
	"remote":  "3,4 21,4 21,15 3,15 3,4;8,20 16,20;12,15 12,20;9,7 9,12 11,10.5 12.5,12.5", "vpn": "12,3 20,6 20,12 17,17 12,21 7,17 4,12 4,6 12,3;9,12 11.2,14.2 15.4,9.6",
	"search": "o 11 11 6;15.5,15.5 20,20", "close": "7,7 17,17;17,7 7,17", "copy": "9,9 20,9 20,20 9,20 9,9;15,5 15,4 4,4 4,15 5,15", "sun": "o 12 12 4;12,2 12,4;12,20 12,22;2,12 4,12;20,12 22,12;5,5 6.4,6.4;17.6,17.6 19,19;5,19 6.4,17.6;17.6,6.4 19,5",
	"file":                "6,3 14,3 19,8 19,21 6,21 6,3;14,3 14,8 19,8",
	"moon":                "20,14 17,15 12,14 9.5,10.5 9.5,7 11,4 7,6 4.5,10 5,15 8.5,19 13.5,20 18,18 20,14",
	"Systeminformationen": "o 12 12 9;12,11 12,16;12,7.6 12,8", "Computerverwaltung": "3,4 21,4 21,15 3,15 3,4;8,20 16,20;12,15 12,20", "Taskmanager": "3,12 7,12 10,5 14,19 17,12 21,12",
	"Ressourcenmonitor": "4,20 20,20;6,20 6,13;11,20 11,8;16,20 16,4", "Ereignisanzeige": "5,3 19,3 19,21 5,21 5,3;9,8 15,8;9,12 15,12;9,16 13,16",
	"Programme und Features": "4,8 12,4 20,8 20,16 12,20 4,16 4,8;4,8 12,12 20,8;12,12 12,20", "Windows Update": "20,12 18,17 13,20 8,19 5,15.5;4,12 6,7 11,4 16,5 19,8.5;19,4 19,8.5 14.5,8.5;5,20 5,15.5 9.5,15.5",
	"Geräte-Manager": "7,7 17,7 17,17 7,17 7,7;10,3 10,7;14,3 14,7;10,17 10,21;14,17 14,21;3,10 7,10;3,14 7,14;17,10 21,10;17,14 21,14", "Drucker und Scanner": "7,8 7,3 17,3 17,8;6,17 3,17 3,8 21,8 21,17 18,17;7,14 17,14 17,21 7,21 7,14",
	"Energieoptionen": "13,3 5,14 11,14 10,21 19,9 13,9 13,3", "Datenträgerbereinigung": "4,7 20,7;9,7 9,4 15,4 15,7;6,7 7,20 17,20 18,7;10,11 10,16;14,11 14,16",
	"Systemsteuerung": "4,7 14,7;18,7 20,7;o 16 7 2;4,17 6,17;10,17 20,17;o 8 17 2;4,12 9,12;13,12 20,12;o 11 12 2", "Dienste": "o 12 12 3.2;12,3 12,6;12,18 12,21;3,12 6,12;18,12 21,12;5.6,5.6 7.8,7.8;16.2,16.2 18.4,18.4;5.6,18.4 7.8,16.2;16.2,7.8 18.4,5.6",
	"Registrierungs-Editor": "4,4 10,4 10,10 4,10 4,4;14,4 20,4 20,10 14,10 14,4;4,14 10,14 10,20 4,20 4,14;14,17 20,17;17,14 17,20", "Eingabeaufforderung": "3,4 21,4 21,20 3,20 3,4;7,9 10,12 7,15;12,15 16,15",
	"PowerShell": "3,4 21,4 21,20 3,20 3,4;7,8 11,12 7,16;13,16 17,16",
	// Werkzeuge von macOS, die es unter Windows ähnlich gibt, sehen gleich aus.
	"Aktivitätsanzeige":         "3,12 7,12 10,5 14,19 17,12 21,12",
	"Konsole":                   "5,3 19,3 19,21 5,21 5,3;9,8 15,8;9,12 15,12;9,16 13,16",
	"Softwareupdate":            "20,12 18,17 13,20 8,19 5,15.5;4,12 6,7 11,4 16,5 19,8.5;19,4 19,8.5 14.5,8.5;5,20 5,15.5 9.5,15.5",
	"App Store":                 "4,8 12,4 20,8 20,16 12,20 4,16 4,8;4,8 12,12 20,8;12,12 12,20",
	"Festplattendienstprogramm": "4,4 20,4 20,20 4,20 4,4;4,14 20,14;7,17 11,17;o 17 17 .6",
	"Systemeinstellungen":       "4,7 14,7;18,7 20,7;o 16 7 2;4,17 6,17;10,17 20,17;o 8 17 2;4,12 9,12;13,12 20,12;o 11 12 2",
	// Linux
	"Systemüberwachung":   "3,12 7,12 10,5 14,19 17,12 21,12",
	"Protokolle":          "5,3 19,3 19,21 5,21 5,3;9,8 15,8;9,12 15,12;9,16 13,16",
	"Softwareverwaltung":  "4,8 12,4 20,8 20,16 12,20 4,16 4,8;4,8 12,12 20,8;12,12 12,20",
	"Aktualisierungen":    "20,12 18,17 13,20 8,19 5,15.5;4,12 6,7 11,4 16,5 19,8.5;19,4 19,8.5 14.5,8.5;5,20 5,15.5 9.5,15.5",
	"Laufwerke verwalten": "4,4 20,4 20,20 4,20 4,4;4,14 20,14;7,17 11,17;o 17 17 .6",
	"Festplattenbelegung": "o 12 12 9;12,12 12,3;12,12 20,16",
	"Drucker":             "7,8 7,3 17,3 17,8;6,17 3,17 3,8 21,8 21,17 18,17;7,14 17,14 17,21 7,21 7,14",
	"Dateien":             "3,19 3,5 9,5 11,8 21,8 21,19 3,19",
	"Terminal":            "3,4 21,4 21,20 3,20 3,4;7,9 10,12 7,15;12,15 16,15",
}

var parseGlyph = sync.OnceValue(func() map[string][][][2]float64 {
	out := map[string][][][2]float64{}
	for name, text := range glyphs {
		for _, part := range strings.Split(text, ";") {
			var line [][2]float64
			fields := strings.Fields(part)
			if fields[0] == "o" {
				var v [3]float64
				for i := range v {
					v[i], _ = strconv.ParseFloat(fields[i+1], 64)
				}
				const steps = 20
				for i := range steps + 1 {
					a := 2 * math.Pi * float64(i) / steps
					line = append(line, [2]float64{v[0] + v[2]*math.Cos(a), v[1] + v[2]*math.Sin(a)})
				}
			} else {
				for _, f := range fields {
					x, y, _ := strings.Cut(f, ",")
					px, _ := strconv.ParseFloat(x, 64)
					py, _ := strconv.ParseFloat(y, 64)
					line = append(line, [2]float64{px, py})
				}
			}
			out[name] = append(out[name], line)
		}
	}
	return out
})

func (c *canvas) glyph(name string, x, y, size float64, col color.Color) {
	u := size / 24
	for _, line := range parseGlyph()[name] {
		points := make([][2]float64, len(line))
		for i, p := range line {
			points[i] = [2]float64{x + p[0]*u, y + p[1]*u}
		}
		c.stroke(col, max(1.3, 1.8*u), points...)
	}
}
