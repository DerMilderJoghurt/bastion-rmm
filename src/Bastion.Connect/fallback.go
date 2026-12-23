package main

import (
	"image"
	"os"
	"path/filepath"
	"runtime"
	"sync"

	"golang.org/x/image/font"
	"golang.org/x/image/font/opentype"
	"golang.org/x/image/font/sfnt"
	"golang.org/x/image/math/fixed"
)

// Die eingebettete Schrift kennt nur lateinische Zeichen. Im Chat kommt alles vor, darum springen für den Rest die Schriften des
// Geräts ein. Sie werden erst geöffnet, wenn ein solches Zeichen zu sehen ist.

func systemFonts() []string {
	switch runtime.GOOS {
	case "windows":
		dir := filepath.Join(os.Getenv("SystemRoot"), "Fonts")
		return []string{filepath.Join(dir, "segoeui.ttf"), filepath.Join(dir, "seguisym.ttf"), filepath.Join(dir, "seguiemj.ttf"), filepath.Join(dir, "msyh.ttc")}
	case "darwin":
		return []string{"/System/Library/Fonts/Supplemental/Arial Unicode.ttf", "/System/Library/Fonts/Apple Symbols.ttf"}
	}
	return []string{"/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans.ttf", "/usr/share/fonts/TTF/DejaVuSans.ttf",
		"/usr/share/fonts/truetype/freefont/FreeSans.ttf", "/usr/share/fonts/truetype/ancient-scripts/Symbola_hint.ttf", "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc"}
}

var fallbackFonts = sync.OnceValue(func() (out []*opentype.Font) {
	for _, path := range systemFonts() {
		file, err := os.Open(path) // bleibt offen, gelesen wird nur, was gebraucht wird
		if err != nil {
			continue
		}
		if all, err := opentype.ParseCollectionReaderAt(file); err == nil {
			if f, err := all.Font(0); err == nil {
				out = append(out, f)
				continue
			}
		}
		file.Close()
	}
	return out
})

// invisible sind Zeichen, die nur das davor verändern, etwa die Hautfarbe eines Emojis.
func invisible(r rune) bool {
	return r == 0x200d || r == 0x200b || r >= 0xfe00 && r <= 0xfe0f || r >= 0x1f3fb && r <= 0x1f3ff || r < ' '
}

// wideFace ist die eigene Schrift mit Ersatz für alles, was ihr fehlt.
type wideFace struct {
	font.Face
	own  *opentype.Font
	size float64
	buf  *sfnt.Buffer
	more map[rune]font.Face
	sub  map[*opentype.Font]font.Face
}

func (f *wideFace) pick(r rune) font.Face {
	if r < 0x100 {
		return f.Face
	}
	if known, ok := f.more[r]; ok {
		return known
	}
	found := f.Face
	if i, err := f.own.GlyphIndex(f.buf, r); err != nil || i == 0 {
		for _, other := range fallbackFonts() {
			if i, err := other.GlyphIndex(f.buf, r); err != nil || i == 0 {
				continue
			}
			face, ok := f.sub[other]
			if !ok {
				made, err := opentype.NewFace(other, &opentype.FaceOptions{Size: f.size, DPI: 72, Hinting: font.HintingNone})
				if err != nil {
					continue
				}
				face, f.sub[other] = made, made
			}
			found = face
			break
		}
	}
	if len(f.more) > 4000 {
		clear(f.more)
	}
	f.more[r] = found
	return found
}

func (f *wideFace) Glyph(dot fixed.Point26_6, r rune) (image.Rectangle, image.Image, image.Point, fixed.Int26_6, bool) {
	if invisible(r) {
		return image.Rectangle{}, image.Transparent, image.Point{}, 0, true
	}
	return f.pick(r).Glyph(dot, r)
}

func (f *wideFace) GlyphBounds(r rune) (fixed.Rectangle26_6, fixed.Int26_6, bool) {
	if invisible(r) {
		return fixed.Rectangle26_6{}, 0, true
	}
	return f.pick(r).GlyphBounds(r)
}

func (f *wideFace) GlyphAdvance(r rune) (fixed.Int26_6, bool) {
	if invisible(r) {
		return 0, true
	}
	return f.pick(r).GlyphAdvance(r)
}

func (f *wideFace) Kern(a, b rune) fixed.Int26_6 {
	if a < 0x100 && b < 0x100 {
		return f.Face.Kern(a, b)
	}
	if invisible(a) || invisible(b) || f.pick(a) != f.Face || f.pick(b) != f.Face {
		return 0
	}
	return f.Face.Kern(a, b)
}
