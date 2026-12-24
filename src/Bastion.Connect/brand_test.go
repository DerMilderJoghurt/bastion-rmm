package main

import (
	"bufio"
	"bytes"
	"encoding/base64"
	"encoding/binary"
	"encoding/json"
	"fmt"
	"image"
	"image/color"
	"image/png"
	"net"
	"os"
	"path/filepath"
	"testing"
	"time"
)

func plainIcon(col color.RGBA) string {
	img := image.NewRGBA(image.Rect(0, 0, 64, 64))
	for i := range 64 * 64 {
		img.SetRGBA(i%64, i/64, col)
	}
	var data bytes.Buffer
	_ = png.Encode(&data, img)
	return base64.StdEncoding.EncodeToString(data.Bytes())
}

func TestBrandingFromTheAgent(t *testing.T) {
	p, h := samplePanel(t)
	blue, white := color.RGBA{0x4c, 0x7d, 0xff, 0xff}, color.RGBA{0xff, 0xff, 0xff, 0xff}
	state := `{"sections":["device"],"company":"Beispiel GmbH","host":"PC-01","online":true,"title":"Beispiel IT-Service","subtitle":"Ihre IT-Betreuung","color":"#4c7dff","iconId":"a"}`
	p.client = &agentClient{dial: func() (net.Conn, error) {
		here, there := net.Pipe()
		go func() {
			in := bufio.NewReader(there)
			for {
				line, err := in.ReadBytes('\n')
				if err != nil {
					return
				}
				var r struct{ Op string }
				_ = json.Unmarshal(line, &r)
				answer := "{}"
				switch r.Op {
				case "state":
					answer = state
				case "icons":
					answer = fmt.Sprintf(`{"dark":%q,"light":%q}`, plainIcon(blue), plainIcon(white))
				}
				_, _ = there.Write([]byte(answer + "\n"))
			}
		}()
		return here, nil
	}}
	if p.windowTitle() != "Bastion Agent" || p.name() != "Beispiel GmbH" || p.icon(true) != nil {
		t.Fatal("ohne Branding bleibt alles wie bisher")
	}
	settle := func(done func() bool) {
		t.Helper()
		p.refresh()
		for !done() {
			select {
			case f := <-h.posts:
				f()
			case <-time.After(5 * time.Second):
				t.Fatal("kein neuer Stand")
			}
		}
	}
	settle(func() bool { return p.icon(true) != nil })
	if p.windowTitle() != "Beispiel IT-Service" || p.name() != "Beispiel IT-Service" || h.brands < 2 {
		t.Fatal("Titel fehlt", p.windowTitle(), h.brands)
	}
	if got := iconImage(p.icon(true), 16).RGBAAt(8, 8); got != blue {
		t.Fatal("falsches Symbol für dunkle Leisten", got)
	}
	if got := iconImage(p.icon(false), 16).RGBAAt(8, 8); got != white {
		t.Fatal("falsches Symbol für helle Leisten", got)
	}
	if label := agentMenu(p, nil)[0].Label; label != "Beispiel IT-Service" {
		t.Fatal(label)
	}
	img := p.render(1000, 700, 1)
	if out := os.Getenv("BASTION_UI_OUT"); out != "" {
		f, _ := os.Create(filepath.Join(out, "branding.png"))
		_ = png.Encode(f, img)
		f.Close()
	}
	state = `{"sections":["device"],"company":"Beispiel GmbH","host":"PC-01","online":true}`
	settle(func() bool { return p.icon(true) == nil && p.brand.icons == "" })
	if p.windowTitle() != "Bastion Agent" {
		t.Fatal("zurückgesetzt heißt es wieder Bastion")
	}
}

func TestIconBitsForWindows(t *testing.T) {
	img := image.NewRGBA(image.Rect(0, 0, 20, 20))
	img.SetRGBA(0, 19, color.RGBA{1, 2, 3, 0xff}) // unten links kommt zuerst
	bits := iconBits(img)
	if want := 40 + 20*20*4 + 4*20; len(bits) != want {
		t.Fatal(len(bits), want)
	}
	if binary.LittleEndian.Uint32(bits[4:]) != 20 || binary.LittleEndian.Uint32(bits[8:]) != 40 || !bytes.Equal(bits[40:44], []byte{3, 2, 1, 0xff}) {
		t.Fatal(bits[:44])
	}
}
