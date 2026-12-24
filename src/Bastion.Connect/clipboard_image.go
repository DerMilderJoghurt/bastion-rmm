package main

import (
	"encoding/binary"
	"image"
	"path/filepath"
	"unicode/utf16"
)

// decodeDIB liest das Bild, das Windows in die Zwischenablage legt: 24 oder 32 Bit je Bildpunkt ohne Kompression, so kommen
// Bildschirmfotos und kopierte Bilder an.
func decodeDIB(d []byte) image.Image {
	if len(d) < 40 {
		return nil
	}
	word := func(at int) int { return int(int32(binary.LittleEndian.Uint32(d[at:]))) }
	head, width, height := word(0), word(4), word(8)
	bits, packing, colors := int(binary.LittleEndian.Uint16(d[14:])), word(16), word(32)
	down := height < 0
	if down {
		height = -height
	}
	if head < 40 || head > len(d) || width < 1 || height < 1 || width > 32768 || height > 32768 || width*height > 100_000_000 || bits != 24 && bits != 32 || packing != 0 && packing != 3 || colors < 0 || colors > 256 {
		return nil
	}
	at := head + 4*colors
	if packing == 3 {
		masks := 40 // bei neueren Köpfen stehen die Masken schon darin
		if head == 40 {
			at += 12
		}
		if len(d) < masks+12 || word(masks) != 0xff0000 || word(masks+4) != 0xff00 || word(masks+8) != 0xff {
			return nil
		}
	}
	size := bits / 8
	stride := (width*size + 3) &^ 3
	if len(d)-at < stride*height {
		return nil
	}
	img := image.NewNRGBA(image.Rect(0, 0, width, height))
	for y := range height {
		line := d[at+stride*(height-1-y):]
		if down {
			line = d[at+stride*y:]
		}
		out := img.Pix[y*img.Stride:]
		for x := range width {
			// Der vierte Wert ist meistens leer statt deckend, darauf ist kein Verlass.
			out[4*x], out[4*x+1], out[4*x+2], out[4*x+3] = line[size*x+2], line[size*x+1], line[size*x], 0xff
		}
	}
	return img
}

// pickedFiles liest die Antwort des Dateidialogs: ein ganzer Pfad oder der Ordner und danach die Namen.
func pickedFiles(buffer []uint16) (out []string) {
	var parts []string
	for start, i := 0, 0; i < len(buffer); i++ {
		if buffer[i] == 0 {
			if i == start {
				break
			}
			parts = append(parts, string(utf16.Decode(buffer[start:i])))
			start = i + 1
		}
	}
	if len(parts) < 2 {
		return parts
	}
	for _, name := range parts[1:] {
		out = append(out, filepath.Join(parts[0], name))
	}
	return out
}
