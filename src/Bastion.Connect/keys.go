package main

import (
	"errors"
	"net/url"
	"strings"
)

// Tastenkombinationen für die Fernwartung im Browser: Windows wertet Tasten wie die Windows-Taste oder Alt+Tab selbst aus,
// Strg+W und Ähnliches der Browser. Solange die Fernwartung die Tastatur hat, bekommt der Browser sie hier unter einer
// Tastennummer, die niemand auswertet. Die Position der Taste bleibt, und nur die liest die Webseite. So verlässt keine
// Taste diesen Weg, das Programm liest nicht mit und schickt nichts.
//
// Ob die Fernwartung die Tastatur hat, zeigt sie im Fenstertitel mit einem unsichtbaren Kennzeichen. Es kommt aus dem
// Link und ist je Browser ein anderes, fremde Webseiten kennen es nicht.

// KeysRequest ist der Inhalt eines Links der Form bastion-connect://keys?server=…&code=…
type KeysRequest struct{ Server, Code string }

func parseKeysLink(link string) (KeysRequest, bool) {
	u, err := url.Parse(link)
	if err != nil || u.Scheme != urlScheme || strings.Trim(u.Host+u.Path, "/") != "keys" {
		return KeysRequest{}, false
	}
	return KeysRequest{u.Query().Get("server"), u.Query().Get("code")}, true
}

func validKeysCode(code string) error {
	if len(code) != 8 || strings.Trim(code, "0123456789abcdef") != "" {
		return errors.New("Unbekannter Link.")
	}
	return nil
}

// keysMarker schreibt den Code mit zwei Zeichen ohne Breite, wie remote-keys.js: ein Zeichen je Bit, das höchste zuerst.
func keysMarker(code string) string {
	var out strings.Builder
	for _, c := range code {
		digit := strings.IndexRune("0123456789abcdef", c)
		for bit := 3; bit >= 0; bit-- {
			out.WriteRune('\u200b' + rune(digit>>bit&1))
		}
	}
	return out.String()
}

const (
	vkTab, vkEscape, vkSpace, vkPageUp, vkPageDown, vkPrint = 0x09, 0x1b, 0x20, 0x21, 0x22, 0x2c
	vkLeftWin, vkRightWin, vkF4                             = 0x5b, 0x5c, 0x73
	vkFree                                                  = 0x97 // bis 0x9f von Windows nicht vergeben
)

// keyAlias nennt die unbenutzte Tastennummer für eine Taste, die sonst Windows oder der Browser selbst auswertet.
// AltGr meldet Windows als Strg und Alt zugleich, @ und € bleiben deshalb unberührt.
func keyAlias(vk uint32, ctrl, alt bool) (uint16, bool) {
	switch vk {
	case vkLeftWin:
		return vkFree, true
	case vkRightWin:
		return vkFree + 1, true
	case vkPrint:
		return vkFree + 2, true
	case vkTab:
		return vkFree + 3, ctrl || alt
	case vkEscape:
		return vkFree + 4, ctrl || alt
	case vkF4:
		return vkFree + 5, ctrl || alt
	case vkSpace:
		return vkFree + 6, alt
	case 'W', 'T', 'N', vkPageUp, vkPageDown:
		return vkFree + 7, ctrl && !alt
	}
	return 0, false
}

const vkHello = vkFree + 8
