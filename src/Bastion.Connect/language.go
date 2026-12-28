package main

import (
	"regexp"
	"strings"
)

// Sprache eines Textes, den der Server schickt: Nachrichten und Chat schreibt ein Mensch oder die Vorlage aus den Einstellungen.
// Die Knöpfe darunter sollen dieselbe Sprache haben, auch wenn das Agent-Fenster auf der anderen steht (ab 1.20.1).

var (
	textWord = regexp.MustCompile(`\p{L}+`)
	// Nur Wörter, die es in der anderen Sprache nicht gibt: „in“, „was“, „so“ oder „will“ verraten nichts.
	germanWords  = wordSet("der das den dem ein eine einen einem einer und oder aber ist sind nicht kein keine wir sie ihr ihre ihren ihnen ihrem ich du es uns mit für auf von zu zum zur bei nach noch haben habe wird werden wurde wurden kann können bitte danke vielen dank guten hallo moin tag morgen heute jetzt gleich schon auch wenn dass gerät rechner neu wieder als um uhr geht ja nein")
	englishWords = wordSet("the and or but is are not we you your yours our it its this that these with for of to from on by at after have has been would could should can please thanks thank hello hi dear good today tomorrow now if when device computer restart again as yes no my me how what be do does")
)

func wordSet(words string) map[string]bool {
	set := map[string]bool{}
	for _, w := range strings.Fields(words) {
		set[w] = true
	}
	return set
}

// englishText sagt, ob ein Text englisch ist. Lässt er es nicht erkennen, gilt die Sprache des Geräts.
func englishText(text string, device bool) bool {
	german, foreign := 0, 0
	for _, w := range textWord.FindAllString(strings.ToLower(text), 400) {
		switch {
		case germanWords[w]:
			german++
		case englishWords[w]:
			foreign++
		case strings.ContainsAny(w, "äöüß"):
			german++
		}
	}
	if german == foreign {
		return device
	}
	return foreign > german
}
