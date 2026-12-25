//go:build unix

package vuln

import (
	"bytes"
	"debug/pe"
	"encoding/binary"
	"fmt"
	"io"
	"io/fs"
	"path/filepath"
	"regexp"
	"strings"
	"unicode"
	"unicode/utf16"

	"bastion-agent/unix/sys"
)

// Found ist ein Programm ohne Installation („portable“) oder eine Setup-Datei („setup“).
type Found struct {
	Kind      string   `json:"kind"`
	Name      string   `json:"name"`
	Version   string   `json:"version"`
	Publisher *string  `json:"publisher"`
	Path      string   `json:"path"`
	Copies    int      `json:"copies"`
	Others    []string `json:"others"`
}

var (
	setupWords     = regexp.MustCompile(`(?i)(^|[^\pL])(setup|install(er)?|update(r)?|redist|full|offline|bootstrapper|unins\w*|uninst\w*)($|[^\pL])|setup$|installer$`)
	setupSuffix    = regexp.MustCompile(`(?i)[\s\-]+(setup|installer|installation|install)$`)
	nameAndVersion = regexp.MustCompile(`^([A-Za-z][A-Za-z0-9+]*(?:[-_ .][A-Za-z+]+)*?)[-_ .]?v?(\d+(?:\.\d+)+)`)
	plainVersion   = regexp.MustCompile(`^\d+(\.\d+)+$`)
	numbers        = regexp.MustCompile(`\d+(?:\.\d+)+`)
	nameExtras     = regexp.MustCompile(`(?i)\([^)]*\)|\b[vr]?\d+(\.\d+)+\S*|\b(x64|x86|64-bit|32-bit|64bit|32bit)\b`)
)

// plainName macht aus „7-Zip 24.08 (x64)“ „7zip“, damit sich Dateien und installierte Programme vergleichen lassen.
func plainName(name string) string {
	return strings.ToLower(strings.Map(func(r rune) rune {
		if unicode.IsLetter(r) || unicode.IsDigit(r) {
			return r
		}
		return -1
	}, nameExtras.ReplaceAllString(name, "")))
}

// describe sagt, was für ein Programm die Datei ist. nil: keines, das zählt.
func describe(path string, info func() (fs.FileInfo, error)) *Found {
	switch strings.ToLower(filepath.Ext(path)) {
	case ".exe":
		if i, err := info(); err != nil || i.Size() < 10_000 {
			return nil
		}
		return executable(path)
	case ".msi", ".deb", ".rpm", ".dmg", ".pkg", ".appimage":
		return fromName(path)
	}
	return nil
}

// fromName macht aus putty-0.78-installer.msi putty 0.78. Ohne Version im Namen gibt es nichts zu vergleichen.
func fromName(path string) *Found {
	name := filepath.Base(path)
	m := nameAndVersion.FindStringSubmatch(name)
	if m == nil {
		return nil
	}
	kind := "setup"
	if strings.EqualFold(filepath.Ext(name), ".appimage") {
		kind = "portable"
	}
	return &Found{Kind: kind, Name: strings.TrimSpace(setupSuffix.ReplaceAllString(strings.ReplaceAll(m[1], "_", " "), "")), Version: m[2], Path: path}
}

// executable liest wie der .NET-Agent nur bei Programmen für .NET auch in die Datei. Bei allen anderen zählt der Name.
func executable(path string) *Found {
	info := versionInfo(path)
	product := info["ProductName"]
	if lower := strings.ToLower(product); strings.Contains(product, "Windows") && (strings.Contains(lower, "operating system") || strings.Contains(lower, "betriebssystem")) {
		return nil // Teil von Windows, seine Version ist die von Windows
	}
	if len([]rune(product)) < 2 {
		product = info["FileDescription"]
	}
	stem := func(s string) string { s, _, _ = strings.Cut(s, "."); return s }
	base := filepath.Base(path)
	kind := "portable"
	for _, name := range []string{strings.TrimSuffix(base, filepath.Ext(base)), info["FileDescription"], stem(info["OriginalFilename"]), info["InternalName"]} {
		if setupWords.MatchString(name) {
			kind = "setup"
		}
	}
	if strings.Contains(strings.ToLower(info["Comments"]), "inno setup") {
		kind = "setup"
	}
	version := info["ProductVersion"]
	if len(version) >= 40 || !plainVersion.MatchString(version) {
		if version = info["fixed"]; version == "" {
			text := info["ProductVersion"]
			if text == "" {
				text = info["FileVersion"]
			}
			version = numbers.FindString(strings.ReplaceAll(strings.ReplaceAll(text, ", ", "."), ",", "."))
		}
	}
	if product == "" || strings.Trim(version, "0.") == "" {
		found := fromName(path)
		if found != nil {
			found.Kind = kind
		}
		return found
	}
	return &Found{Kind: kind, Name: strings.TrimSpace(setupSuffix.ReplaceAllString(product, "")), Version: version, Publisher: sys.Str(info["CompanyName"]), Path: path}
}

// versionInfo liest die Versionsangaben eines Programms für .NET. „fixed“ ist die Dateiversion als Zahlen.
func versionInfo(path string) map[string]string {
	out := map[string]string{}
	f, err := pe.Open(path)
	if err != nil {
		return out
	}
	defer f.Close()
	var dirs []pe.DataDirectory
	switch h := f.OptionalHeader.(type) {
	case *pe.OptionalHeader32:
		dirs = h.DataDirectory[:]
	case *pe.OptionalHeader64:
		dirs = h.DataDirectory[:]
	}
	if len(dirs) < 15 || dirs[pe.IMAGE_DIRECTORY_ENTRY_COM_DESCRIPTOR].Size == 0 || dirs[pe.IMAGE_DIRECTORY_ENTRY_RESOURCE].Size == 0 {
		return out
	}
	at := func(rva uint32, size int) []byte {
		for _, s := range f.Sections {
			if rva >= s.VirtualAddress && rva-s.VirtualAddress < s.Size {
				data := make([]byte, min(size, int(s.Size-(rva-s.VirtualAddress))))
				n, err := s.ReadAt(data, int64(rva-s.VirtualAddress))
				if err != nil && err != io.EOF {
					return nil
				}
				return data[:n]
			}
		}
		return nil
	}
	root := dirs[pe.IMAGE_DIRECTORY_ENTRY_RESOURCE].VirtualAddress
	// Drei Ebenen: Art (16 = Versionsangaben), Nummer, Sprache.
	next := func(table uint32, wanted uint32) (uint32, bool) {
		head := at(root+table, 16)
		if len(head) < 16 {
			return 0, false
		}
		count := int(binary.LittleEndian.Uint16(head[12:])) + int(binary.LittleEndian.Uint16(head[14:]))
		entries := at(root+table+16, min(count, 1000)*8)
		for i := 0; i+8 <= len(entries); i += 8 {
			if wanted == 0 || binary.LittleEndian.Uint32(entries[i:]) == wanted {
				return binary.LittleEndian.Uint32(entries[i+4:]) &^ (1 << 31), true
			}
		}
		return 0, false
	}
	table, ok := uint32(0), true
	for _, wanted := range []uint32{16, 0, 0} {
		if table, ok = next(table, wanted); !ok {
			return out
		}
	}
	entry := at(root+table, 8)
	if len(entry) < 8 {
		return out
	}
	readVersion(at(binary.LittleEndian.Uint32(entry), min(int(binary.LittleEndian.Uint32(entry[4:])), 1<<20)), out, 0)
	return out
}

// readVersion geht durch die verschachtelten Blöcke: Länge, Länge des Werts, Art, Name, Wert, darin weitere Blöcke.
func readVersion(block []byte, out map[string]string, depth int) {
	for depth < 5 && len(block) >= 8 {
		size, value := int(binary.LittleEndian.Uint16(block)), int(binary.LittleEndian.Uint16(block[2:]))
		if size < 8 || size > len(block) {
			return
		}
		one := block[:size]
		key, used := text16(one[6:])
		start := min((6+used+3)&^3, size)
		switch {
		case key == "VS_VERSION_INFO":
			if value >= 16 && start+16 <= size && bytes.Equal(one[start:start+4], []byte{0xbd, 4, 0xef, 0xfe}) {
				a, b := binary.LittleEndian.Uint32(one[start+8:]), binary.LittleEndian.Uint32(one[start+12:])
				if a != 0 || b>>16 != 0 {
					out["fixed"] = fmt.Sprintf("%d.%d.%d.%d", a>>16, a&0xffff, b>>16, b&0xffff)
				}
			}
			start = min((start+value+3)&^3, size)
			readVersion(one[start:], out, depth+1)
		case depth == 3:
			if text, _ := text16(one[start:]); out[key] == "" {
				out[key] = strings.TrimSpace(sys.Clean(text))
			}
		case key != "VarFileInfo":
			readVersion(one[start:], out, depth+1)
		}
		block = block[min((size+3)&^3, len(block)):]
	}
}

func text16(b []byte) (string, int) {
	var units []uint16
	for i := 0; i+1 < len(b); i += 2 {
		u := binary.LittleEndian.Uint16(b[i:])
		if u == 0 {
			return string(utf16.Decode(units)), i + 2
		}
		units = append(units, u)
	}
	return string(utf16.Decode(units)), len(b)
}
