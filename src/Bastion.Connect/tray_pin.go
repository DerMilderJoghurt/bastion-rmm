package main

const pinForget = -2

// pinStep entscheidet, was mit dem Symbol neben der Uhr passiert. promoted ist der Stand von Windows (1 = immer sichtbar, 0 = hinter dem
// Pfeil, -1 = noch nie festgelegt, also hinter dem Pfeil), before der gemerkte Stand von vor dem Einschalten (-1 = nichts gemerkt).
// seen heißt, dass diese Fassung das Symbol schon einmal ohne die Einstellung gesehen hat. Fehlt das, kann das Hervorholen noch von
// einer älteren Fassung stammen, die sich nichts gemerkt hat. Dann gilt, was Windows ohne Zutun macht: hinter dem Pfeil.
//
// set ist der neue Stand für Windows, keep der zu merkende (-1 = nichts zu tun, pinForget = vergessen).
func pinStep(pinned bool, promoted, before int, seen bool) (set, keep int) {
	set, keep = -1, -1
	if pinned {
		if before < 0 {
			keep = 0
			if promoted == 1 && seen {
				keep = 1
			}
		}
		if promoted != 1 {
			set = 1
		}
		return
	}
	if before < 0 {
		return
	}
	keep = pinForget
	if promoted == 1 && before == 0 {
		set = 0
	}
	return
}
