//go:build unix

package sys

import (
	"bytes"
	"encoding/base64"

	"github.com/andybalholm/brotli"
)

// Packed ist eine große Liste, gepackt als Text: JSON, Brotli, Base64. So liest sie der Server (Packed.Read).
// Felder mit dem Vorgabewert fehlen darin.
func Packed(v any) string {
	var b bytes.Buffer
	w := brotli.NewWriterLevel(&b, 5)
	w.Write([]byte(JSON(v)))
	w.Close()
	return base64.StdEncoding.EncodeToString(b.Bytes())
}
