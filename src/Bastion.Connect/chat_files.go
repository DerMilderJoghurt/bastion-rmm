package main

import (
	"bufio"
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"image"
	"image/color"
	_ "image/gif"
	"image/png"
	"io"
	"math"
	"net"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"time"
	"unicode"

	xdraw "golang.org/x/image/draw"
	_ "golang.org/x/image/webp"
)

// Bilder und Dateien im Chat (ab 1.12.0). Der Agent reicht sie zwischen Fenster und Server durch. Nichts öffnet sich von
// selbst: Eine Datei landet auf Klick im Ordner „Downloads“ und trägt dort das Kennzeichen „aus dem Internet“.

type chatFile struct {
	ID    string `json:"id"`
	Name  string `json:"name"`
	Size  int64  `json:"size"`
	Image bool   `json:"image"`
}

// attachment wartet darauf, abgeschickt zu werden.
type attachment struct {
	id, name string
	path     string // Datei auf der Platte
	data     []byte // oder aus der Zwischenablage
	size     int64
	small    image.Image // Vorschau, falls es ein Bild ist
	sent     float64
}

type chatPicture struct {
	img    image.Image // nil, solange es lädt oder wenn es nicht ging
	failed bool
	used   int
}

const (
	pictureWidth, pictureHeight = 320.0, 230.0
	attachRow                   = 58.0
	previewLimit                = 16 << 20 // größere Bilder zeigt das Fenster erst nach dem Speichern
	keepPictures                = 24
	maxAttachments              = 20
)

// ---- Verbindung ----

// transfer öffnet für eine Datei eine eigene Verbindung, damit der Chat solange weiterläuft.
func (c *agentClient) transfer(op, id, text string, size int64) (net.Conn, *bufio.Reader, []byte, error) {
	conn, err := c.dial()
	if err != nil {
		return nil, nil, nil, err
	}
	in := bufio.NewReader(conn)
	_ = conn.SetDeadline(time.Now().Add(time.Minute))
	request, _ := json.Marshal(map[string]any{"op": op, "id": id, "text": text, "size": size})
	if _, err = conn.Write(append(request, '\n')); err == nil {
		var line []byte
		if line, err = in.ReadBytes('\n'); err == nil {
			return conn, in, line, nil
		}
	}
	conn.Close()
	return nil, nil, nil, err
}

func (c *agentClient) upload(id, name string, size int64, data io.Reader, progress func(done int64)) error {
	conn, in, line, err := c.transfer("chatfile", id, name, size)
	if err != nil {
		return errors.New("offline")
	}
	defer conn.Close()
	var r actionResult
	if json.Unmarshal(line, &r) != nil || !r.OK {
		return errors.New(r.Error)
	}
	buffer, done := make([]byte, 64<<10), int64(0)
	for done < size {
		n, err := io.ReadFull(data, buffer[:min(int64(len(buffer)), size-done)])
		if err != nil {
			return errors.New("Die Datei ließ sich nicht lesen.")
		}
		_ = conn.SetDeadline(time.Now().Add(2 * time.Minute))
		if _, err = conn.Write(buffer[:n]); err != nil {
			return errors.New("offline")
		}
		done += int64(n)
		progress(done)
	}
	_ = conn.SetDeadline(time.Now().Add(5 * time.Minute))
	if line, err = in.ReadBytes('\n'); err != nil {
		return errors.New("offline")
	}
	r = actionResult{}
	if json.Unmarshal(line, &r) != nil || !r.OK {
		return errors.New(r.Error)
	}
	return nil
}

func (c *agentClient) download(id string, out io.Writer) error {
	conn, in, line, err := c.transfer("chatget", id, "", 0)
	if err != nil {
		return errors.New("offline")
	}
	defer conn.Close()
	var r struct {
		actionResult
		Size int64 `json:"size"`
	}
	if json.Unmarshal(line, &r) != nil || !r.OK {
		return errors.New("offline")
	}
	buffer := make([]byte, 64<<10)
	for left := r.Size; left > 0; {
		_ = conn.SetDeadline(time.Now().Add(2 * time.Minute))
		n, err := in.Read(buffer[:min(int64(len(buffer)), left)])
		if _, bad := out.Write(buffer[:n]); bad != nil {
			return errors.New("Die Datei ließ sich nicht speichern.")
		}
		if left -= int64(n); err != nil && left > 0 {
			return errors.New("offline")
		}
	}
	return nil
}

// ---- Anhängen ----

func (p *Panel) canAttach() bool {
	return p.section == "chat" && p.chat.view != nil && p.chat.view.CanWrite && p.chat.view.FileMB > 0 && !p.chat.sending
}

func (p *Panel) attachPaths(paths []string) {
	if !p.canAttach() {
		return
	}
	for _, path := range paths {
		info, err := os.Stat(path)
		switch {
		case err != nil:
			p.say(p.t("Die Datei ließ sich nicht lesen."))
		case !info.Mode().IsRegular():
			p.say(p.t("Ordner lassen sich nicht schicken. Packen Sie sie vorher in eine ZIP-Datei."))
		default:
			a := &attachment{id: newID(), name: filepath.Base(path), path: path, size: info.Size()}
			if p.attach(a) && a.size <= previewLimit {
				p.preview(a, func() (io.ReadCloser, error) { return os.Open(path) })
			}
		}
	}
}

// attachImage nimmt ein Bild aus der Zwischenablage, als PNG.
func (p *Panel) attachImage(data []byte) {
	if len(data) == 0 || !p.canAttach() {
		return
	}
	a := &attachment{id: newID(), name: p.t("Bild") + time.Now().Format(" 2006-01-02 15.04.05") + ".png", data: data, size: int64(len(data))}
	if p.attach(a) {
		p.preview(a, func() (io.ReadCloser, error) { return io.NopCloser(bytes.NewReader(data)), nil })
	}
}

func (p *Panel) attach(a *attachment) bool {
	c := &p.chat
	switch {
	case a.size == 0:
		p.say(p.t("Die Datei ist leer."))
	case a.size > int64(c.view.FileMB)<<20:
		p.say(fmt.Sprintf(p.t("Eine Datei darf höchstens %d MB groß sein."), c.view.FileMB))
	case len(c.attached) >= maxAttachments:
		p.say(p.t("Mehr Dateien auf einmal gehen nicht."))
	default:
		c.attached = append(c.attached, a)
		p.host.invalidate()
		return true
	}
	return false
}

func (p *Panel) preview(a *attachment, open func() (io.ReadCloser, error)) {
	go func() {
		f, err := open()
		if err != nil {
			return
		}
		defer f.Close()
		data, err := io.ReadAll(io.LimitReader(f, previewLimit))
		if err != nil {
			return
		}
		if img := decodePicture(data, 80, 80); img != nil {
			p.host.post(func() { a.small = img; p.host.invalidate() })
		}
	}()
}

// decodePicture liest ein Bild und verkleinert es gleich. Riesige Maße in einer kleinen Datei sind eine Falle.
func decodePicture(data []byte, width, height int) image.Image {
	size, _, err := image.DecodeConfig(bytes.NewReader(data))
	if err != nil || size.Width < 1 || size.Height < 1 || size.Width*size.Height > 50_000_000 {
		return nil
	}
	img, _, err := image.Decode(bytes.NewReader(data))
	if err != nil {
		return nil
	}
	f := min(1, float64(width)/float64(size.Width), float64(height)/float64(size.Height))
	small := image.NewRGBA(image.Rect(0, 0, max(1, int(float64(size.Width)*f)), max(1, int(float64(size.Height)*f))))
	xdraw.ApproxBiLinear.Scale(small, small.Rect, img, img.Bounds(), xdraw.Src, nil)
	return small
}

// pasteChat nimmt Dateien und Bilder aus der Zwischenablage, sonst den Text.
func (p *Panel) pasteChat(text func()) {
	if !p.canAttach() {
		text()
		return
	}
	p.host.pasteFiles(func(paths []string, picture []byte) {
		switch {
		case len(paths) > 0:
			p.attachPaths(paths)
		case len(picture) > 0:
			p.attachImage(picture)
		default:
			text()
		}
	})
}

// sendFiles schickt die Anhänge nacheinander. Was nicht ankam, bleibt stehen.
func (p *Panel) sendFiles() {
	c := &p.chat
	if len(c.attached) == 0 {
		return
	}
	a := c.attached[0]
	c.sending = true
	p.host.invalidate()
	go func() {
		err := func() error {
			var in io.Reader = bytes.NewReader(a.data)
			if a.path != "" {
				f, err := os.Open(a.path)
				if err != nil {
					return errors.New("Die Datei ließ sich nicht lesen.")
				}
				defer f.Close()
				if info, err := f.Stat(); err != nil || info.Size() != a.size {
					return errors.New("Die Datei hat sich geändert. Hängen Sie sie bitte noch einmal an.")
				}
				in = f
			}
			shown := time.Now()
			return p.client.upload(a.id, a.name, a.size, in, func(done int64) {
				if time.Since(shown) > 100*time.Millisecond {
					shown = time.Now()
					p.host.post(func() { a.sent = float64(done) / float64(a.size); p.host.invalidate() })
				}
			})
		}()
		p.host.post(func() {
			c.sending, a.sent = false, 0
			if err != nil {
				if err.Error() == "size" {
					err = errors.New("Der Server nimmt eine Datei dieser Größe nicht an.")
				}
				p.say(p.t(p.actionError(err)))
			} else {
				c.away = false
				c.attached = slices.DeleteFunc(c.attached, func(o *attachment) bool { return o == a })
				p.sendFiles()
			}
			p.host.invalidate()
		})
		if err == nil {
			p.loadChat(true)
		}
	}()
}

// ---- Speichern ----

// safeName: Der Name kommt von der Gegenseite und darf nur eine Datei in diesem Ordner bezeichnen.
func safeName(name string) string {
	name = strings.Map(func(r rune) rune {
		if strings.ContainsRune(`/\:*?"<>|`, r) || unicode.IsControl(r) || unicode.Is(unicode.Cf, r) {
			return '_'
		}
		return r
	}, name)
	if name = strings.Trim(name, " ."); name == "" {
		return "Datei"
	}
	return name
}

// createNew legt eine Datei an, ohne eine vorhandene zu überschreiben: „Bericht (2).pdf“.
func createNew(folder, name string) (*os.File, error) {
	ending := filepath.Ext(name)
	for i := 1; ; i++ {
		try := name
		if i > 1 {
			try = fmt.Sprintf("%s (%d)%s", strings.TrimSuffix(name, ending), i, ending)
		}
		f, err := os.OpenFile(filepath.Join(folder, try), os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o600)
		if err == nil || !errors.Is(err, os.ErrExist) || i > 999 {
			return f, err
		}
	}
}

// saveFile speichert unter „Downloads“, beim zweiten Klick zeigt es die Datei dort.
func (p *Panel) saveFile(file chatFile) {
	c := &p.chat
	if path := c.saved[file.ID]; path != "" {
		if _, err := os.Stat(path); err == nil {
			p.reveal(path)
			return
		}
	}
	if c.loading[file.ID] {
		return
	}
	if c.loading == nil {
		c.loading, c.saved = map[string]bool{}, map[string]string{}
	}
	c.loading[file.ID] = true
	p.host.invalidate()
	go func() {
		path := ""
		err := func() error {
			folder := p.downloads()
			if os.MkdirAll(folder, 0o700) != nil {
				return errors.New("Die Datei ließ sich nicht speichern.")
			}
			f, err := createNew(folder, safeName(file.Name))
			if err != nil {
				return errors.New("Die Datei ließ sich nicht speichern.")
			}
			err = p.client.download(file.ID, f)
			if closed := f.Close(); err == nil && closed != nil {
				err = errors.New("Die Datei ließ sich nicht speichern.")
			}
			if err != nil {
				_ = os.Remove(f.Name())
				return err
			}
			markDownloaded(f.Name())
			path = f.Name()
			return nil
		}()
		p.host.post(func() {
			delete(c.loading, file.ID)
			if err != nil {
				p.say(p.t(p.actionError(err)))
			} else {
				c.saved[file.ID] = path
				p.say(p.t("Gespeichert unter Downloads:") + " " + filepath.Base(path))
			}
			p.host.invalidate()
		})
	}()
}

// ---- Zeichnen ----

// picture ist die Vorschau. Geladen wird erst, was zu sehen ist.
func (p *Panel) picture(file chatFile) *chatPicture {
	c := &p.chat
	if c.pictures == nil {
		c.pictures = map[string]*chatPicture{}
	}
	c.clock++
	pic := c.pictures[file.ID]
	if pic == nil {
		pic = &chatPicture{failed: file.Size > previewLimit}
		c.pictures[file.ID] = pic
		if !pic.failed {
			room := func(v float64) int { return int(v * p.scale) }
			width, height := room(pictureWidth), room(pictureHeight)
			go func() {
				var data bytes.Buffer
				var img image.Image
				if p.client.download(file.ID, &data) == nil {
					img = decodePicture(data.Bytes(), width, height)
				}
				p.host.post(func() { pic.img, pic.failed = img, img == nil; p.host.invalidate() })
			}()
		}
		if len(c.pictures) > keepPictures {
			oldest := ""
			for id, o := range c.pictures {
				if o != pic && (oldest == "" || o.used < c.pictures[oldest].used) {
					oldest = id
				}
			}
			delete(c.pictures, oldest)
		}
	}
	pic.used = c.clock
	return pic
}

// fileBubble zeichnet ein Bild oder eine Datei. Die Höhe steht fest, bevor etwas geladen ist, sonst spränge der Verlauf.
func (p *Panel) fileBubble(m chatBubble, x, y, w, height float64, back color.RGBA) (width float64) {
	file, c := *m.File, &p.chat
	id := fmt.Sprintf("chat-%d", m.ID)
	if file.Image {
		pic := p.picture(file)
		if pic.img != nil {
			b := pic.img.Bounds()
			f := min(1/p.scale, min(pictureWidth, w)/float64(b.Dx()), height/float64(b.Dy()))
			pw, ph := float64(b.Dx())*f, float64(b.Dy())*f
			if m.Mine {
				x += w - pw
			}
			over := p.click(id, x, y+height-ph, pw, ph, func() { p.enlarge(file) })
			xdraw.ApproxBiLinear.Scale(p.c.img, p.area(x, y+height-ph, pw, ph), pic.img, b, xdraw.Over, nil)
			if over {
				p.c.box(p.look.brand, x, y+height-ph, pw, 2, 0)
			}
			return pw
		}
		if !pic.failed {
			if m.Mine {
				x += w - 200
			}
			p.c.box(back, x, y, 200, height, 12)
			p.c.text(x+16, y+height/2+4, p.t("Bild wird geladen …"), false, 12.5, p.look.muted)
			return 200
		}
	}
	note := p.fileSize(file.Size) + " · "
	switch {
	case c.loading[file.ID]:
		note += p.t("wird gespeichert …")
	case c.saved[file.ID] != "":
		note += p.t("Im Ordner zeigen")
	default:
		note += p.t("Speichern")
	}
	width = min(w, max(200, 68+max(p.c.width(file.Name, true, 13), p.c.width(note, false, 11.5))))
	if m.Mine {
		x += w - width
	}
	top := y + height - 56
	if p.click(id, x, top, width, 56, func() { p.saveFile(file) }) {
		back = mix(back, p.look.ink, .08)
	}
	p.c.box(back, x, top, width, 56, 12)
	p.c.glyph("file", x+14, top+17, 22, p.look.brandText)
	p.c.text(x+48, top+25, p.c.cut(file.Name, true, 13, width-62), true, 13, p.look.ink)
	p.c.text(x+48, top+43, p.c.cut(note, false, 11.5, width-62), false, 11.5, p.look.muted)
	return width
}

func (p *Panel) fileHeight(file chatFile) float64 {
	if !file.Image || file.Size > previewLimit {
		return 56
	}
	if pic := p.chat.pictures[file.ID]; pic != nil {
		if pic.failed {
			return 56
		}
		if pic.img != nil {
			b := pic.img.Bounds()
			f := min(1/p.scale, pictureWidth/float64(b.Dx()), pictureHeight/float64(b.Dy()))
			return math.Max(24, float64(b.Dy())*f)
		}
	}
	return 160
}

func (p *Panel) attachments(x, y, w float64) {
	c := &p.chat
	width := min(200, (w-8*float64(len(c.attached)-1))/float64(len(c.attached)))
	for i, a := range c.attached {
		left := x + float64(i)*(width+8)
		p.c.framed(p.look.card, p.look.line, left, y, width, 44, 8, 1)
		text := left + 34
		if a.small != nil {
			b := a.small.Bounds()
			f := min(34/float64(b.Dx()), 34/float64(b.Dy()))
			xdraw.ApproxBiLinear.Scale(p.c.img, p.area(left+5+(34-float64(b.Dx())*f)/2, y+5+(34-float64(b.Dy())*f)/2, float64(b.Dx())*f, float64(b.Dy())*f), a.small, b, xdraw.Over, nil)
			text = left + 46
		} else {
			p.c.glyph("file", left+9, y+13, 18, p.look.muted)
		}
		if room := left + width - 28 - text; room > 20 {
			p.c.text(text, y+19, p.c.cut(a.name, true, 12, room), true, 12, p.look.ink)
			p.c.text(text, y+35, p.c.cut(p.fileSize(a.size), false, 11, room), false, 11, p.look.muted)
		}
		if a.sent > 0 {
			p.c.box(p.look.brand, left+2, y+40, (width-4)*a.sent, 3, 1.5)
		}
		if !c.sending {
			if p.click(fmt.Sprintf("attached-%d", i), left+width-28, y+9, 26, 26, func() {
				c.attached = slices.DeleteFunc(c.attached, func(o *attachment) bool { return o == a })
			}) {
				p.c.box(p.look.hover, left+width-28, y+9, 26, 26, 6)
			}
			p.c.glyph("close", left+width-23, y+14, 16, p.look.muted)
		}
	}
}

// ---- Bild groß ansehen ----

type pictureView struct {
	file chatFile
	img  image.Image
}

func (p *Panel) enlarge(file chatFile) {
	v := &pictureView{file: file}
	if pic := p.chat.pictures[file.ID]; pic != nil {
		v.img = pic.img
	}
	p.viewer = v
	p.host.invalidate()
	width, height := int(p.width*p.scale), int(p.height*p.scale)
	go func() {
		var data bytes.Buffer
		if p.client.download(file.ID, &data) != nil {
			return
		}
		if img := decodePicture(data.Bytes(), width, height); img != nil {
			p.host.post(func() { v.img = img; p.host.invalidate() })
		}
	}()
}

func (p *Panel) drawViewer() {
	v := p.viewer
	p.hits = p.hits[:0] // was dahinter liegt, ist nicht mehr anklickbar
	p.c.box(p.look.app, 0, 0, p.width, p.height, 0)
	closeIt := func() { p.viewer = nil }
	p.click("view-back", 0, 0, p.width, p.height, closeIt)
	const head = 58.0
	x := p.width - 16
	label := p.t("Schließen")
	x -= p.c.width(label, true, 13) + 32
	p.button("view-close", label, x, 12, true, true, closeIt)
	label = p.t("Speichern")
	if p.chat.saved[v.file.ID] != "" {
		label = p.t("Im Ordner zeigen")
	}
	x -= p.c.width(label, true, 13) + 40
	p.button("view-save", label, x, 12, false, !p.chat.loading[v.file.ID], func() { p.saveFile(v.file) })
	p.c.text(20, 34, p.c.cut(v.file.Name, true, 13.5, x-40), true, 13.5, p.look.ink)
	if v.img == nil {
		return
	}
	b := v.img.Bounds()
	f := min(1/p.scale, (p.width-24)/float64(b.Dx()), (p.height-head-12)/float64(b.Dy()))
	w, h := float64(b.Dx())*f, float64(b.Dy())*f
	xdraw.CatmullRom.Scale(p.c.img, p.area((p.width-w)/2, head+(p.height-head-12-h)/2, w, h), v.img, b, xdraw.Over, nil)
}

// encodePNG macht aus dem Bild der Zwischenablage eine Datei.
func encodePNG(img image.Image) []byte {
	var out bytes.Buffer
	if img == nil || (&png.Encoder{CompressionLevel: png.BestSpeed}).Encode(&out, img) != nil {
		return nil
	}
	return out.Bytes()
}
