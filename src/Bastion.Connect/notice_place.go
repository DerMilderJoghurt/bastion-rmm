package main

import "image"

// Die Meldungen zur Fernwartung und zum Chat laufen in getrennten Prozessen, wollen aber in dieselbe Ecke (ab 1.17.1): Die
// Fernwartung bleibt dort, der Chat rückt daneben. Damit er sie findet, trägt jedes der Fenster einen festen Namen.
const (
	remoteNoticeName = "BastionConnectRemote"
	chatNoticeName   = "BastionConnectChat"
	noticeSpace      = 10.0 // Abstand zwischen zwei Meldungen
)

// makeRoom rückt eine Meldung so weit, dass sie keine der anderen verdeckt: von der Ecke weg nach oben (up) oder unten. Reicht
// die Höhe dort nicht, kommt sie links daneben. y zählt nach unten.
func makeRoom(spot image.Rectangle, others []image.Rectangle, area image.Rectangle, space int, up bool) image.Rectangle {
	at := spot
	for range others { // hinter jeder kann die nächste liegen
		for _, o := range others {
			if !at.Overlaps(o.Inset(-space)) {
				continue
			}
			if up {
				at = at.Add(image.Pt(0, o.Min.Y-space-at.Max.Y))
			} else {
				at = at.Add(image.Pt(0, o.Max.Y+space-at.Min.Y))
			}
		}
	}
	if at.Min.Y >= area.Min.Y && at.Max.Y <= area.Max.Y {
		return at
	}
	left := spot.Max.X
	for _, o := range others {
		if spot.Overlaps(image.Rect(area.Min.X, o.Min.Y-space, area.Max.X, o.Max.Y+space)) {
			left = min(left, o.Min.X-space)
		}
	}
	return spot.Add(image.Pt(max(area.Min.X, left-spot.Dx())-spot.Min.X, 0))
}
