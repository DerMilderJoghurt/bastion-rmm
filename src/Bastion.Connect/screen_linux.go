package main

import (
	"bytes"
	"context"
	"errors"
	"image"
	"image/jpeg"
	"os"
	"os/exec"
	"path/filepath"
	"time"

	"github.com/jezek/xgb"
	"github.com/jezek/xgb/xproto"
)

func openURL(url string) error { return startForUser([]string{"xdg-open", url}) }

// screenPhoto: Unter X11 liest es den Bildschirm selbst. Wayland lässt das nicht zu, dort hilft das Programm des Desktops.
func screenPhoto() ([]byte, error) {
	if os.Getenv("WAYLAND_DISPLAY") == "" {
		return x11Photo()
	}
	dir, err := os.MkdirTemp("", "bastion")
	if err != nil {
		return nil, err
	}
	defer os.RemoveAll(dir)
	path := filepath.Join(dir, "foto.png")
	for _, call := range [][]string{{"gnome-screenshot", "-f", path}, {"spectacle", "-b", "-n", "-f", "-o", path}, {"grim", path}} {
		ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
		_ = exec.CommandContext(ctx, call[0], call[1:]...).Run()
		cancel()
		data, err := os.ReadFile(path)
		if err != nil || len(data) == 0 {
			continue
		}
		img, _, err := image.Decode(bytes.NewReader(data))
		if err != nil {
			continue
		}
		return photoJPEG(img)
	}
	return nil, errors.New("no tool")
}

func photoJPEG(img image.Image) ([]byte, error) {
	var out bytes.Buffer
	err := jpeg.Encode(&out, img, &jpeg.Options{Quality: 85})
	return out.Bytes(), err
}

func x11Photo() ([]byte, error) {
	conn, err := xgb.NewConn()
	if err != nil {
		return nil, err
	}
	defer conn.Close()
	screen := xproto.Setup(conn).DefaultScreen(conn)
	w, h := int(screen.WidthInPixels), int(screen.HeightInPixels)
	img := image.NewRGBA(image.Rect(0, 0, w, h))
	const strip = 200 // eine Antwort darf nicht beliebig groß werden
	for y := 0; y < h; y += strip {
		rows := min(strip, h-y)
		part, err := xproto.GetImage(conn, xproto.ImageFormatZPixmap, xproto.Drawable(screen.Root), 0, int16(y), uint16(w), uint16(rows), 0xffffffff).Reply()
		if err != nil {
			return nil, err
		}
		if len(part.Data) < w*rows*4 {
			return nil, errors.New("depth")
		}
		for i := 0; i < w*rows*4; i += 4 {
			o := y*img.Stride + i
			img.Pix[o], img.Pix[o+1], img.Pix[o+2], img.Pix[o+3] = part.Data[i+2], part.Data[i+1], part.Data[i], 0xff
		}
	}
	return photoJPEG(img)
}
