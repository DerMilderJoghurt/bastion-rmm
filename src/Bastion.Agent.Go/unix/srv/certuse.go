//go:build unix

package srv

// CertUse ist ein Zertifikat, das ein Webserver gerade zeigt, für die Übersicht aller Zertifikate.
type CertUse struct {
	// Path ist die Datei, Container der Name des Containers, in dem sie liegt.
	Path, Container, Pem, Use string
}
