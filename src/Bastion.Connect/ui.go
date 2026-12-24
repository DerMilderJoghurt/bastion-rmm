package main

// Fenster von Bastion Connect im Aussehen von Bastion. Gezeichnet wird alles hier, ohne Windows: So kommt das Programm
// ohne Zusatzpakete aus, sieht überall gleich aus und die Bilder lassen sich ohne Windows prüfen.

import (
	_ "embed"
	"image"
	"image/color"
	"image/draw"
	"math"
	"strings"
	"sync"

	xdraw "golang.org/x/image/draw"
	"golang.org/x/image/font"
	"golang.org/x/image/font/opentype"
	"golang.org/x/image/font/sfnt"
	"golang.org/x/image/math/fixed"
	"golang.org/x/image/vector"
)

// Schrift Inter (SIL Open Font License), verkleinert auf lateinische Zeichen.
//
//go:embed assets/inter-400.ttf
var interRegular []byte

//go:embed assets/inter-600.ttf
var interSemibold []byte

//go:embed assets/inter-LICENSE.txt
var interLicense []byte

// Farben aus dem dunklen Design von Bastion (site.css).
var (
	colApp     = color.RGBA{0x0b, 0x0e, 0x10, 0xff}
	colCard    = color.RGBA{0x14, 0x1a, 0x1e, 0xff}
	colHover   = color.RGBA{0x1e, 0x27, 0x2c, 0xff}
	colLine    = color.RGBA{0x23, 0x2c, 0x32, 0xff}
	colInk     = color.RGBA{0xe6, 0xec, 0xee, 0xff}
	colMuted   = color.RGBA{0x94, 0xa2, 0xa8, 0xff}
	colBrand   = color.RGBA{0x14, 0xb8, 0xa6, 0xff}
	colBrandHi = color.RGBA{0x2d, 0xd4, 0xbf, 0xff}
	colOnBrand = color.RGBA{0x04, 0x2f, 0x2b, 0xff}
	colLogo    = color.RGBA{0x0d, 0x94, 0x88, 0xff}
	colLogoInk = color.RGBA{0xf0, 0xfd, 0xfa, 0xff}
	colBad     = color.RGBA{0xf8, 0x71, 0x71, 0xff}
)

type Row struct{ Label, Value string }

type Button struct {
	Label   string
	Primary bool
}

// View ist ein Zustand des Fensters.
type View struct {
	Icon     string // logo, ok, error, ask
	Heading  string
	Text     string
	Rows     []Row
	Note     string
	Progress float64 // 0 bis 1, negativ = kein Balken
	Step     string
	Buttons  []Button
	Focus    int // Knopf für die Eingabetaste
	Cancel   int // Knopf für Esc und das Kreuz, negativ = Fenster bleibt offen

	// Nur wenn das Fenster im Namen der Firma fragt.
	Title string // statt „Bastion Connect“
	Logo  image.Image
	Look  *palette
	Small bool // nur so hoch wie nötig

	Lines int  // ab so vielen Zeilen lässt sich der Text scrollen, 0 = alle zeigen
	Open  bool // Ohne Bildschirm gilt keiner der Knöpfe
}

// careful ist der Knopf, der gilt, wenn niemand mehr antworten kann.
func (v View) careful() int {
	if v.Open {
		return hitNone
	}
	return max(0, v.Cancel)
}

func (v View) look() palette {
	if v.Look != nil {
		return *v.Look
	}
	l := darkLook
	l.onBrand = colOnBrand
	return l
}

const (
	uiWidth, uiBar, uiPad = 460.0, 44.0, 28.0
	uiMinHeight           = 368.0 // bleibt gleich, damit das Fenster zwischen den Schritten nicht springt
	hitNone               = -1
	hitClose              = -2
	hitThumb              = -3
	uiLine                = 21.0 // Zeile im Text
)

// Pointer ist, was sich ohne neuen Inhalt ändert.
type Pointer struct {
	Hover, Focus int
	Pressed      bool
	Keyboard     bool // Rahmen um den Knopf erst zeigen, wenn jemand die Tastatur benutzt
	Progress     float64
	Scroll       float64 // wie weit der Text hochgeschoben ist
}

type Picture struct {
	Image   *image.RGBA
	Buttons []image.Rectangle
	Close   image.Rectangle
	Bar     int // Höhe der Leiste zum Verschieben

	Thumb  image.Rectangle // Griff, wenn der Text länger ist als das Fenster
	Hidden float64         // so weit lässt er sich schieben
	Travel float64         // so weit bewegt sich dabei der Griff
}

func (p Picture) hit(x, y int) int {
	at := image.Pt(x, y)
	if at.In(p.Close) {
		return hitClose
	}
	if at.In(p.Thumb) {
		return hitThumb
	}
	for i, r := range p.Buttons {
		if at.In(r) {
			return i
		}
	}
	return hitNone
}

type canvas struct {
	img   *image.RGBA
	scale float64
}

var parseFonts = sync.OnceValue(func() [2]*opentype.Font {
	var out [2]*opentype.Font
	for i, data := range [][]byte{interRegular, interSemibold} {
		f, err := opentype.Parse(data)
		if err != nil {
			panic(err) // eingebettet, kann nur beim Bauen kaputtgehen
		}
		out[i] = f
	}
	return out
})

type faceKey struct {
	bold bool
	size float64
}

var faces sync.Map

func face(bold bool, size float64) font.Face {
	key := faceKey{bold, size}
	if f, ok := faces.Load(key); ok {
		return f.(font.Face)
	}
	index := 0
	if bold {
		index = 1
	}
	f, err := opentype.NewFace(parseFonts()[index], &opentype.FaceOptions{Size: size, DPI: 72, Hinting: font.HintingNone})
	if err != nil {
		panic(err)
	}
	wide := plainDigits{&wideFace{Face: f, own: parseFonts()[index], size: size, buf: &sfnt.Buffer{}, more: map[rune]font.Face{}, sub: map[*opentype.Font]font.Face{}}}
	faces.Store(key, wide)
	return wide
}

// plainDigits rückt Ziffern und Punkte nicht zusammen: In kleiner Schrift verschwände sonst der Punkt einer Adresse.
type plainDigits struct{ font.Face }

func (f plainDigits) Kern(a, b rune) fixed.Int26_6 {
	if strings.ContainsRune("0123456789.", a) && strings.ContainsRune("0123456789.", b) {
		return 0
	}
	return f.Face.Kern(a, b)
}

func (c *canvas) width(text string, bold bool, size float64) float64 {
	return float64(font.MeasureString(face(bold, size*c.scale), text)) / 64 / c.scale
}

// text schreibt eine Zeile, y ist die Grundlinie.
func (c *canvas) text(x, y float64, text string, bold bool, size float64, col color.Color) {
	d := font.Drawer{Dst: c.img, Src: image.NewUniform(col), Face: face(bold, size*c.scale),
		Dot: fixed.Point26_6{X: fixed.Int26_6(x * c.scale * 64), Y: fixed.I(int(math.Round(y * c.scale)))}}
	d.DrawString(text)
}

// wrap bricht um. Ein zu langes Wort, etwa eine Adresse, wird geteilt, damit nichts aus dem Fenster ragt.
func (c *canvas) wrap(text string, bold bool, size, max float64) (lines []string) {
	for _, paragraph := range strings.Split(text, "\n") {
		line := ""
		for _, word := range strings.Fields(paragraph) {
			if line != "" && c.width(line+" "+word, bold, size) <= max {
				line += " " + word
				continue
			}
			if line != "" {
				lines = append(lines, line)
			}
			line = ""
			for _, r := range word {
				if c.width(line+string(r), bold, size) > max {
					lines = append(lines, line)
					line = ""
				}
				line += string(r)
			}
		}
		lines = append(lines, line)
	}
	return lines
}

func (c *canvas) fill(col color.Color, x, y, w, h float64, build func(*vector.Rasterizer, func(x, y float64) (float32, float32))) {
	x0, y0 := math.Floor(x*c.scale), math.Floor(y*c.scale)
	x1, y1 := math.Ceil((x+w)*c.scale), math.Ceil((y+h)*c.scale)
	area := image.Rect(int(x0), int(y0), int(x1), int(y1))
	if w <= 0 || h <= 0 || !area.Overlaps(c.img.Bounds()) {
		return
	}
	r := vector.NewRasterizer(int(x1-x0), int(y1-y0))
	build(r, func(px, py float64) (float32, float32) { return float32(px*c.scale - x0), float32(py*c.scale - y0) })
	if area.In(c.img.Bounds()) {
		r.Draw(c.img, area, image.NewUniform(col), image.Point{})
		return
	}
	// Am Rand abgeschnitten, das kann der Rasterizer nicht selbst.
	mask := image.NewAlpha(image.Rect(0, 0, area.Dx(), area.Dy()))
	r.Draw(mask, mask.Rect, image.Opaque, image.Point{})
	draw.DrawMask(c.img, area, image.NewUniform(col), image.Point{}, mask, image.Point{}, draw.Over)
}

func roundRect(r *vector.Rasterizer, at func(x, y float64) (float32, float32), x, y, w, h, rad float64) {
	rad = min(rad, w/2, h/2)
	k := rad * 0.5523 // Viertelkreis als Bézierkurve
	move := func(px, py float64) { a, b := at(px, py); r.MoveTo(a, b) }
	line := func(px, py float64) { a, b := at(px, py); r.LineTo(a, b) }
	cube := func(ax, ay, bx, by, cx, cy float64) {
		a0, a1 := at(ax, ay)
		b0, b1 := at(bx, by)
		c0, c1 := at(cx, cy)
		r.CubeTo(a0, a1, b0, b1, c0, c1)
	}
	move(x+rad, y)
	line(x+w-rad, y)
	cube(x+w-rad+k, y, x+w, y+rad-k, x+w, y+rad)
	line(x+w, y+h-rad)
	cube(x+w, y+h-rad+k, x+w-rad+k, y+h, x+w-rad, y+h)
	line(x+rad, y+h)
	cube(x+rad-k, y+h, x, y+h-rad+k, x, y+h-rad)
	line(x, y+rad)
	cube(x, y+rad-k, x+rad-k, y, x+rad, y)
	r.ClosePath()
}

func (c *canvas) box(col color.Color, x, y, w, h, rad float64) {
	c.fill(col, x, y, w, h, func(r *vector.Rasterizer, at func(x, y float64) (float32, float32)) {
		roundRect(r, at, x, y, w, h, rad)
	})
}

// framed ist eine Fläche mit Rand.
func (c *canvas) framed(col, border color.Color, x, y, w, h, rad, width float64) {
	c.box(border, x, y, w, h, rad)
	c.box(col, x+width, y+width, w-2*width, h-2*width, rad-width)
}

// stroke zeichnet einen Linienzug mit runden Enden.
func (c *canvas) stroke(col color.Color, width float64, points ...[2]float64) {
	for i := 1; i < len(points); i++ {
		a, b := points[i-1], points[i]
		dx, dy := b[0]-a[0], b[1]-a[1]
		n := math.Hypot(dx, dy)
		nx, ny := -dy/n*width/2, dx/n*width/2
		x0, y0 := min(a[0], b[0])-width, min(a[1], b[1])-width
		c.fill(col, x0, y0, math.Abs(dx)+2*width, math.Abs(dy)+2*width, func(r *vector.Rasterizer, at func(x, y float64) (float32, float32)) {
			r.MoveTo(at(a[0]+nx, a[1]+ny))
			r.LineTo(at(b[0]+nx, b[1]+ny))
			r.LineTo(at(b[0]-nx, b[1]-ny))
			r.LineTo(at(a[0]-nx, a[1]-ny))
			r.ClosePath()
		})
	}
	for _, p := range points {
		c.box(col, p[0]-width/2, p[1]-width/2, width, width, width/2)
	}
}

func polygon(points ...[2]float64) func(*vector.Rasterizer, func(x, y float64) (float32, float32)) {
	return func(r *vector.Rasterizer, at func(x, y float64) (float32, float32)) {
		r.MoveTo(at(points[0][0], points[0][1]))
		for _, p := range points[1:] {
			r.LineTo(at(p[0], p[1]))
		}
		r.ClosePath()
	}
}

// logo entspricht wwwroot/img/logo.svg (32 × 32).
func (c *canvas) logo(x, y, size float64) {
	u := size / 32
	p := func(px, py float64) [2]float64 { return [2]float64{x + px*u, y + py*u} }
	c.box(colLogo, x, y, size, size, 8*u)
	c.fill(colLogoInk, x, y, size, size, polygon(p(7, 25), p(7, 9), p(10.5, 9), p(10.5, 12.5), p(14.25, 12.5), p(14.25, 9),
		p(17.75, 9), p(17.75, 12.5), p(21.5, 12.5), p(21.5, 9), p(25, 9), p(25, 25)))
	c.box(colLogo, x+13.5*u, y+18*u, 5*u, 5*u, 2.5*u)
	c.fill(colLogo, x, y, size, size, polygon(p(13.5, 20.5), p(18.5, 20.5), p(18.5, 25), p(13.5, 25)))
}

func mix(a, b color.RGBA, t float64) color.RGBA {
	f := func(x, y uint8) uint8 { return uint8(math.Round(float64(x) + (float64(y)-float64(x))*t)) }
	return color.RGBA{f(a.R, b.R), f(a.G, b.G), f(a.B, b.B), 0xff}
}

func (c *canvas) icon(kind string, x, y float64) {
	const size = 48.0
	at := func(px, py float64) [2]float64 { return [2]float64{x + px*2, y + py*2} } // Zeichenfläche 24 × 24
	badge := func(col color.RGBA) { c.box(mix(colApp, col, .16), x, y, size, size, size/2) }
	switch kind {
	case "ok":
		badge(colBrand)
		c.stroke(colBrandHi, 3.4, at(7.5, 12.4), at(10.8, 15.6), at(16.6, 9))
	case "error":
		badge(colBad)
		c.stroke(colBad, 3.4, at(12, 7), at(12, 12.8))
		c.box(colBad, x+24-2.1, y+33-2.1, 4.2, 4.2, 2.1)
	default:
		c.logo(x, y, size)
	}
}

// companyLogo zeichnet das Firmenlogo auf Weiß, damit auch dunkle Logos zu sehen sind, sonst das von Bastion.
func (c *canvas) companyLogo(logo image.Image, x, y, size float64) {
	if logo == nil {
		c.logo(x, y, size)
		return
	}
	c.box(color.RGBA{0xff, 0xff, 0xff, 0xff}, x, y, size, size, size/6)
	b, room := logo.Bounds(), size*.84
	f := min(room/float64(b.Dx()), room/float64(b.Dy()))
	w, h := f*float64(b.Dx()), f*float64(b.Dy())
	left, top := x+(size-w)/2, y+(size-h)/2
	xdraw.CatmullRom.Scale(c.img, image.Rect(int(left*c.scale), int(top*c.scale), int((left+w)*c.scale), int((top+h)*c.scale)), logo, b, xdraw.Over, nil)
}

// cross ist der Knopf zum Schließen.
func (c *canvas) cross(l palette, x, y, w, h float64, hover bool) {
	col := l.muted
	if hover {
		c.box(l.hover, x, y, w, h, 7)
		col = l.ink
	}
	mx, my := x+w/2, y+h/2
	c.stroke(col, 1.4, [2]float64{mx - 4.5, my - 4.5}, [2]float64{mx + 4.5, my + 4.5})
	c.stroke(col, 1.4, [2]float64{mx - 4.5, my + 4.5}, [2]float64{mx + 4.5, my - 4.5})
}

// render zeichnet das Fenster in der Vergrößerung des Bildschirms.
func render(v View, p Pointer, scale float64, border bool) Picture {
	const inner = uiWidth - 2*uiPad
	l := v.look()
	brandHi, brandLow := mix(l.brand, color.RGBA{0xff, 0xff, 0xff, 0xff}, .15), mix(l.brand, color.RGBA{0, 0, 0, 0xff}, .15)
	if v.Look == nil {
		brandHi, brandLow = colBrandHi, colLogo
	}
	measure := &canvas{scale: scale}
	textX := uiPad + 48 + 16
	heading := measure.wrap(v.Heading, true, 19, uiWidth-uiPad-textX)
	body, long := []string{}, false
	if v.Text != "" {
		body = measure.wrap(v.Text, false, 13.5, inner)
	}
	if v.Lines > 0 && len(body) > v.Lines {
		body, long = measure.wrap(v.Text, false, 13.5, inner-16), true
	}
	shown := len(body)
	if long {
		shown = v.Lines
	}
	note := []string{}
	if v.Note != "" {
		note = measure.wrap(v.Note, false, 12, inner)
	}
	labelWidth := 0.0
	for _, r := range v.Rows {
		labelWidth = max(labelWidth, measure.width(r.Label, false, 13))
	}
	values, rowsHeight := [][]string{}, 0.0
	for _, r := range v.Rows {
		lines := measure.wrap(r.Value, true, 13, inner-32-labelWidth-20)
		values = append(values, lines)
		rowsHeight += 22 + 18*float64(len(lines)-1) + 16
	}

	y := uiBar + 14
	headingTop := y
	y += max(48, 26*float64(len(heading))) + 20
	bodyTop := y
	if len(body) > 0 {
		y += uiLine*float64(shown) + 14
	}
	rowsTop := y
	if len(v.Rows) > 0 {
		y += rowsHeight + 16
	}
	barTop := y
	if v.Progress >= 0 {
		y += 44
	}
	noteTop := y
	if len(note) > 0 {
		y += 18*float64(len(note)) + 12
	}
	if len(v.Buttons) > 0 {
		y += 36 + 12
	}
	height := y + uiPad - 12
	if !v.Small {
		height = max(height, uiMinHeight)
	}

	c := &canvas{image.NewRGBA(image.Rect(0, 0, int(math.Round(uiWidth*scale)), int(math.Round(height*scale)))), scale}
	draw.Draw(c.img, c.img.Bounds(), image.NewUniform(l.app), image.Point{}, draw.Src)
	if border {
		draw.Draw(c.img, c.img.Bounds(), image.NewUniform(l.line), image.Point{}, draw.Src)
		draw.Draw(c.img, c.img.Bounds().Inset(1), image.NewUniform(l.app), image.Point{}, draw.Src)
	}
	area := func(x, y, w, h float64) image.Rectangle {
		return image.Rect(int(x*scale), int(y*scale), int((x+w)*scale), int((y+h)*scale))
	}
	pic := Picture{Image: c.img, Bar: int(uiBar * scale)}

	title := appName
	if v.Title != "" {
		title = v.Title
	}
	c.companyLogo(v.Logo, 16, 13, 18)
	c.text(42, 26.5, title, false, 12.5, l.muted)
	if v.Cancel >= 0 {
		const w, h = 34.0, 28.0
		x, top := uiWidth-w-8, 8.0
		pic.Close = area(x, top, w, h)
		c.cross(l, x, top, w, h, p.Hover == hitClose)
	}

	if v.Logo != nil {
		c.companyLogo(v.Logo, uiPad, headingTop, 48)
	} else {
		c.icon(v.Icon, uiPad, headingTop)
	}
	first := headingTop + 24 - 13*float64(len(heading)) + 20
	if len(heading) > 1 {
		first = headingTop + 19
	}
	for i, line := range heading {
		c.text(textX, first+26*float64(i), line, true, 19, l.ink)
	}
	text, ink := c, l.muted
	if v.Lines > 0 {
		ink = l.ink
	}
	offset, room := 0.0, uiLine*float64(shown)
	if long {
		pic.Hidden = uiLine*float64(len(body)) - room
		offset = max(0, min(p.Scroll, pic.Hidden))
		size := max(28, room*room/(room+pic.Hidden))
		pic.Travel = room - size
		top, right := bodyTop+pic.Travel*offset/pic.Hidden, uiWidth-uiPad
		c.box(l.line, right-5, bodyTop, 5, room, 2.5)
		col := l.muted
		if p.Hover == hitThumb {
			col = l.ink
		}
		c.box(col, right-5, top, 5, size, 2.5)
		pic.Thumb = area(right-12, top, 19, size)
		text = &canvas{sub(c.img, area(uiPad, bodyTop, inner-10, room)), scale}
	}
	for i, line := range body {
		if at := uiLine*float64(i) - offset; at > -uiLine && at < room {
			text.text(uiPad, bodyTop+14+at, line, false, 13.5, ink)
		}
	}
	if len(v.Rows) > 0 {
		c.framed(l.card, l.line, uiPad, rowsTop, inner, rowsHeight, 10, 1)
		top := rowsTop
		for i, r := range v.Rows {
			if i > 0 {
				c.box(l.line, uiPad+1, top, inner-2, 1, 0)
			}
			c.text(uiPad+16, top+23.5, r.Label, false, 13, l.muted)
			for j, line := range values[i] {
				c.text(uiPad+16+labelWidth+20, top+23.5+18*float64(j), line, true, 13, l.ink)
			}
			top += 22 + 18*float64(len(values[i])-1) + 16
		}
	}
	if v.Progress >= 0 {
		c.text(uiPad, barTop+11, v.Step, false, 12.5, l.muted)
		c.box(l.line, uiPad, barTop+22, inner, 6, 3)
		if done := inner * min(1, p.Progress); done >= 1 {
			c.box(l.brand, uiPad, barTop+22, max(6, done), 6, 3)
		}
	}
	for i, line := range note {
		c.text(uiPad, noteTop+12+18*float64(i), line, false, 12, l.muted)
	}

	right := uiWidth - uiPad
	top := height - uiPad - 36
	pic.Buttons = make([]image.Rectangle, len(v.Buttons))
	for i := len(v.Buttons) - 1; i >= 0; i-- {
		b := v.Buttons[i]
		w := max(96, measure.width(b.Label, true, 13.5)+36)
		x := right - w
		if p.Keyboard && p.Focus == i {
			c.framed(l.app, brandHi, x-3.5, top-3.5, w+7, 43, 12, 1.5)
		}
		hover, down := p.Hover == i, p.Hover == i && p.Pressed
		if b.Primary {
			col := l.brand
			if down {
				col = brandLow
			} else if hover {
				col = brandHi
			}
			c.box(col, x, top, w, 36, 9)
			c.text(x+(w-measure.width(b.Label, true, 13.5))/2, top+23, b.Label, true, 13.5, l.onBrand)
		} else {
			col := l.card
			if hover && !down {
				col = l.hover
			}
			c.framed(col, l.line, x, top, w, 36, 9, 1)
			c.text(x+(w-measure.width(b.Label, true, 13.5))/2, top+23, b.Label, true, 13.5, l.ink)
		}
		pic.Buttons[i] = area(x, top, w, 36)
		right = x - 10
	}
	return pic
}

// toBGRA: Windows und X11 erwarten Blau zuerst.
func toBGRA(dst, src []byte) {
	for i := 0; i+3 < len(src); i += 4 {
		dst[i], dst[i+1], dst[i+2], dst[i+3] = src[i+2], src[i+1], src[i], 0xff
	}
}

// logoImage ist das Logo allein, für Symbole.
func logoImage(size int) *image.RGBA {
	c := &canvas{image.NewRGBA(image.Rect(0, 0, size, size)), float64(size) / 32}
	c.logo(0, 0, 32)
	return c.img
}
