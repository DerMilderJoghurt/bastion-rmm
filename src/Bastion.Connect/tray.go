package main

import (
	"fmt"
	"image"
	"image/draw"
	"math"
)

// Die kleine Liste, die ein Klick auf das Symbol neben der Uhr öffnet.

const (
	trayWidth, trayPad = 340.0, 14.0
	trayRoutes         = 3 // je Verbindung, der Rest steht in Bastion
)

// Knöpfe in der Liste: je Verbindung Adresse kopieren und Trennen, am Ende alle trennen.
func trayCopy(i int) int    { return 2 * i }
func trayStop(i int) int    { return 2*i + 1 }
func trayStopAll(n int) int { return 2 * n }

func trayTip(list []OpenVPN) string {
	if len(list) == 0 {
		return tr("Bastion VPN: keine Verbindung")
	}
	if len(list) == 1 {
		tip := "Bastion VPN: " + list[0].Device
		if list[0].Address != "" {
			tip += ", " + list[0].Address
		}
		return tip
	}
	return tr(fmt.Sprintf("Bastion VPN: %d Verbindungen", len(list)))
}

// cut kürzt eine Zeile auf die Breite.
func (c *canvas) cut(text string, bold bool, size, max float64) string {
	if c.width(text, bold, size) <= max {
		return text
	}
	r := []rune(text)
	for len(r) > 0 && c.width(string(r)+"…", bold, size) > max {
		r = r[:len(r)-1]
	}
	return string(r) + "…"
}

func trayRouteLines(s OpenVPN, count int) (out []string) {
	if s.Mode != "network" || count > 4 { // sonst passt die Liste nicht mehr auf kleine Bildschirme
		return nil
	}
	for i, r := range s.Routes {
		if i == trayRoutes {
			return append(out, tr(fmt.Sprintf("und %d weitere", len(s.Routes)-i)))
		}
		if r.Local == r.Remote {
			out = append(out, tr("Netz "+r.Remote))
		} else {
			out = append(out, tr(r.Remote+" hier als "+r.Local))
		}
	}
	return out
}

// renderTray zeichnet die Liste. copied ist der Eintrag, dessen Adresse gerade kopiert wurde, sonst -1.
// window: ein eigenes Fenster, das sich verschieben und schließen lässt, statt einer Liste am Symbol.
func renderTray(list []OpenVPN, copied int, p Pointer, scale float64, border, window bool) Picture {
	const inner = trayWidth - 2*trayPad
	heights, height := make([]float64, len(list)), 48.0
	card, gap := 78.0, 8.0
	if len(list) > 4 {
		card, gap = 74, 5
	}
	compact := len(list) > 8 // nur Name und Adresse, 15 VPNs passen so gerade noch auf den Bildschirm
	if compact {
		card, gap = 40, 4
	}
	for i, s := range list {
		heights[i] = card + 17*float64(len(trayRouteLines(s, len(list))))
		height += heights[i] + gap
	}
	if len(list) > 1 {
		height += 32 + gap
	}
	if len(list) == 0 {
		height += 56 + gap
	}
	height += trayPad - gap

	c := &canvas{image.NewRGBA(image.Rect(0, 0, int(math.Round(trayWidth*scale)), int(math.Round(height*scale)))), scale}
	draw.Draw(c.img, c.img.Bounds(), image.NewUniform(colLine), image.Point{}, draw.Src)
	inset := 0
	if border {
		inset = 1
	}
	draw.Draw(c.img, c.img.Bounds().Inset(inset), image.NewUniform(colApp), image.Point{}, draw.Src)
	area := func(x, y, w, h float64) image.Rectangle {
		return image.Rect(int(x*scale), int(y*scale), int((x+w)*scale), int((y+h)*scale))
	}
	pic := Picture{Image: c.img, Buttons: make([]image.Rectangle, 2*len(list), 2*len(list)+1)}
	ring := func(i int, x, y, w, h, rad float64) {
		if p.Keyboard && p.Focus == i {
			c.framed(colApp, colBrandHi, x-2.5, y-2.5, w+5, h+5, rad+2.5, 1.5)
		}
	}
	button := func(i int, x, y, w, h float64, label string) {
		ring(i, x, y, w, h, 7)
		col := colApp
		if p.Hover == i {
			col = colHover
		}
		c.framed(col, colLine, x, y, w, h, 7, 1)
		c.text(x+(w-c.width(label, true, 12))/2, y+h/2+4.3, label, true, 12, colInk)
	}

	c.logo(trayPad, 14, 20)
	c.text(trayPad+30, 28.5, "Bastion VPN", true, 13.5, colInk)
	if window {
		pic.Bar = int(48 * scale)
		pic.Close = area(trayWidth-42, 10, 32, 28)
		c.cross(darkLook, trayWidth-42, 10, 32, 28, p.Hover == hitClose)
	}
	if len(list) == 0 {
		c.text(trayPad, 70, tr("Gerade ist kein VPN offen."), false, 13, colInk)
		c.text(trayPad, 90, tr("In Bastion öffnest du es am Gerät im Menü „VPN“."), false, 11.5, colMuted)
	}
	y := 48.0
	for i, s := range list {
		c.framed(colCard, colLine, trayPad, y, inner, heights[i], 10, 1)
		const stopWidth = 74.0
		x := trayPad + 14
		// Punkt, Name, Knopf und Adresse von oben
		dot, name, stop, address := 15.0, 23.5, 9.0, 48.0
		if compact {
			dot, name, stop, address = 8, 16.5, 7, 19
		}
		c.box(colBrand, x, y+dot, 8, 8, 4)
		c.text(x+16, y+name, c.cut(s.Device, true, 13, inner-28-16-stopWidth-10), true, 13, colInk)
		if !compact {
			label := s.label()
			if !s.Since.IsZero() {
				label += ", seit " + s.Since.Local().Format("15:04")
			}
			c.text(x+16, y+40.5, c.cut(tr(label), false, 11.5, inner-28-16), false, 11.5, colMuted)
		}
		button(trayStop(i), trayPad+inner-stopWidth-10, y+stop, stopWidth, 26, tr("Trennen"))
		pic.Buttons[trayStop(i)] = area(trayPad+inner-stopWidth-10, y+stop, stopWidth, 26)

		if s.Address != "" {
			hint := tr("Kopieren")
			if copied == i {
				hint = tr("Kopiert")
			}
			w, line := c.width(s.Address, true, 13), 22.0
			if compact {
				line = 19
			}
			ring(trayCopy(i), x+10, y+address, w+12, line, 6)
			if p.Hover == trayCopy(i) {
				c.box(colHover, x+10, y+address, w+12, line, 6)
			}
			c.text(x+16, y+address+line-6.5, s.Address, true, 13, colBrandHi)
			if p.Hover == trayCopy(i) || copied == i {
				c.text(x+16+w+14, y+address+line-6.5, hint, false, 11.5, colMuted)
			}
			pic.Buttons[trayCopy(i)] = area(x+10, y+address, w+12, line)
		}
		for j, l := range trayRouteLines(s, len(list)) {
			c.text(x+16, y+83+17*float64(j), c.cut(l, false, 11.5, inner-28-16), false, 11.5, colMuted)
		}
		y += heights[i] + gap
	}
	if len(list) > 1 {
		all := trayStopAll(len(list))
		button(all, trayPad, y+2, inner, 30, tr("Alle trennen"))
		pic.Buttons = append(pic.Buttons, area(trayPad, y+2, inner, 30))
	}
	return pic
}
