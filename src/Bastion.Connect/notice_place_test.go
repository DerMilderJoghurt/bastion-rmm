package main

import (
	"image"
	"testing"
)

func TestChatNoticeMovesAsideForTheRemoteNotice(t *testing.T) {
	screen := image.Rect(0, 0, 1920, 1040)
	chat := image.Rect(1532, 830, 1904, 1024)
	for name, c := range map[string]struct {
		spot, area, want image.Rectangle
		others           []image.Rectangle
		down             bool
	}{
		"allein":              {spot: chat, area: screen, want: chat},
		"Fernwartung daneben": {spot: chat, area: screen, others: []image.Rectangle{image.Rect(1588, 844, 1904, 1024)}, want: chat.Add(image.Pt(0, -190))},
		"eingeklappt am Rand": {spot: chat, area: screen, others: []image.Rectangle{image.Rect(1890, 952, 1920, 1024)}, want: chat.Add(image.Pt(0, -82))},
		"anderer Bildschirm":  {spot: chat, area: screen, others: []image.Rectangle{image.Rect(3508, 844, 3824, 1024)}, want: chat},
		"zwei übereinander":   {spot: chat, area: screen, others: []image.Rectangle{image.Rect(1588, 700, 1904, 834), image.Rect(1588, 844, 1904, 1024)}, want: chat.Add(image.Pt(0, -334))},
		"zu wenig Höhe":       {spot: image.Rect(812, 90, 1184, 284), area: image.Rect(0, 0, 1200, 300), others: []image.Rectangle{image.Rect(868, 104, 1184, 284)}, want: image.Rect(486, 90, 858, 284)},
		"Mac, von oben":       {spot: image.Rect(1100, 38, 1472, 232), area: image.Rect(0, 24, 1486, 900), others: []image.Rectangle{image.Rect(1156, 38, 1472, 218)}, want: image.Rect(1100, 228, 1472, 422), down: true},
	} {
		got := makeRoom(c.spot, c.others, c.area, 10, !c.down)
		if got != c.want {
			t.Errorf("%s: %v statt %v", name, got, c.want)
		}
		for _, o := range c.others {
			if got.Overlaps(o) {
				t.Errorf("%s: verdeckt %v", name, o)
			}
		}
	}
}
