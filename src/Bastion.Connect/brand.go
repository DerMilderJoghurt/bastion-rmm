package main

import (
	"encoding/binary"
	"image"
	"image/color"

	xdraw "golang.org/x/image/draw"
)

// Name und Symbol der Firma statt derer von Bastion (ab 1.14.0). Beides kommt vom Agent, auf dem PC des Technikers bleibt alles,
// wie es ist.

type brand struct {
	title, icons string // zuletzt gezeigt
	dark, light  image.Image
}

// windowTitle steht im Rahmen des Fensters.
func (p *Panel) windowTitle() string {
	if p.state != nil && p.state.Title != "" {
		return p.state.Title
	}
	return "Bastion Agent"
}

// name steht am Symbol und über seinem Menü.
func (p *Panel) name() string {
	if p.state != nil && p.state.Title == "" && p.state.Company != "" {
		return p.state.Company
	}
	return p.windowTitle()
}

// icon ist das Symbol für einen dunklen oder hellen Hintergrund. Gibt es nur eins, gilt es für beide. nil = das von Bastion.
func (p *Panel) icon(dark bool) image.Image {
	first, second := p.brand.dark, p.brand.light
	if !dark {
		first, second = second, first
	}
	if first == nil {
		return second
	}
	return first
}

// rebrand läuft auf dem Fensterthread, sobald ein neuer Stand vom Agent da ist.
func (p *Panel) rebrand() {
	if title := p.windowTitle(); title != p.brand.title {
		p.brand.title = title
		p.host.branded()
	}
	if p.state.IconID != p.brand.icons {
		p.brand.icons = p.state.IconID
		go p.loadIcons(p.state.IconID)
	}
}

func (p *Panel) loadIcons(id string) {
	var answer struct{ Dark, Light string }
	if id != "" && p.client.call("icons", "", &answer) != nil {
		p.host.post(func() { p.brand.icons = "" }) // beim nächsten Stand noch einmal
		return
	}
	dark, light := decodeLogo(answer.Dark), decodeLogo(answer.Light)
	p.host.post(func() {
		p.brand.dark, p.brand.light = dark, light
		p.host.branded()
		p.host.invalidate()
	})
}

// iconImage bringt ein Symbol auf eine Größe, nil = das Logo von Bastion.
func iconImage(icon image.Image, size int) *image.RGBA {
	if icon == nil {
		return logoImage(size)
	}
	out := image.NewRGBA(image.Rect(0, 0, size, size))
	xdraw.CatmullRom.Scale(out, fit(icon, 0, 0, float64(size), float64(size)), icon, icon.Bounds(), xdraw.Over, nil)
	return out
}

// fit passt ein Bild mittig in eine Fläche ein, ohne es zu verzerren.
func fit(img image.Image, x, y, w, h float64) image.Rectangle {
	b := img.Bounds()
	f := min(w/float64(b.Dx()), h/float64(b.Dy()))
	iw, ih := f*float64(b.Dx()), f*float64(b.Dy())
	left, top := x+(w-iw)/2, y+(h-ih)/2
	return image.Rect(int(left+.5), int(top+.5), int(left+iw+.5), int(top+ih+.5))
}

// iconBits ist ein Symbol, wie es Windows im Speicher erwartet: Kopf, Bildpunkte von unten nach oben und eine leere Maske.
// Die Deckkraft steht in den Bildpunkten.
func iconBits(img *image.RGBA) []byte {
	size := img.Bounds().Dx()
	mask := (size + 31) / 32 * 4 * size
	out := make([]byte, 0, 40+4*size*size+mask)
	put32 := func(v uint32) { out = binary.LittleEndian.AppendUint32(out, v) }
	put32(40)
	put32(uint32(size))
	put32(uint32(2 * size)) // Bild und Maske übereinander
	out = binary.LittleEndian.AppendUint16(out, 1)
	out = binary.LittleEndian.AppendUint16(out, 32)
	for range 6 {
		put32(0)
	}
	for y := size - 1; y >= 0; y-- {
		for x := range size {
			c := color.NRGBAModel.Convert(img.RGBAAt(x, y)).(color.NRGBA)
			out = append(out, c.B, c.G, c.R, c.A)
		}
	}
	return append(out, make([]byte, mask)...)
}

// brandCard steht über „Ihr Gerät“, wenn die Firma einen Titel oder Untertitel festgelegt hat.
func (p *Panel) brandCard(x, y, w float64) float64 {
	if p.state.Title == "" && p.state.Subtitle == "" {
		return y
	}
	const height, side = 72.0, 40.0
	p.c.framed(p.look.card, p.look.line, x, y, w, height, 12, 1)
	if icon := p.icon(!p.light); icon != nil {
		xdraw.CatmullRom.Scale(p.c.img, fit(icon, (x+16)*p.c.scale, (y+16)*p.c.scale, side*p.c.scale, side*p.c.scale), icon, icon.Bounds(), xdraw.Over, nil)
	} else {
		p.c.companyLogo(p.logo, x+16, y+16, side)
	}
	left, room := x+16+side+14, w-side-46
	line := y + 32
	if p.state.Subtitle == "" {
		line = y + 41
	}
	p.c.text(left, line, p.c.cut(p.windowTitle(), true, 15, room), true, 15, p.look.ink)
	p.c.text(left, y+52, p.c.cut(p.state.Subtitle, false, 12.5, room), false, 12.5, p.look.muted)
	return y + height + 18
}
