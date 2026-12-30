if mac; then
    ordner="/Library/Application Support/Bastion/Zertifikate"
    drin() { security find-certificate -a -Z /Library/Keychains/System.keychain | grep -qi "SHA-1 hash: $1"; }
    rein() { security add-trusted-cert -d -r trustRoot -k /Library/Keychains/System.keychain "$1"; }
    raus() { security delete-certificate -Z "$1" /Library/Keychains/System.keychain; }
    auffrischen() { :; }
else
    if [ -d /usr/local/share/ca-certificates ]; then ordner=/usr/local/share/ca-certificates; auffrischen() { update-ca-certificates; }
    elif [ -d /etc/pki/ca-trust/source/anchors ]; then ordner=/etc/pki/ca-trust/source/anchors; auffrischen() { update-ca-trust extract; }
    elif [ -d /etc/ca-certificates/trust-source/anchors ]; then ordner=/etc/ca-certificates/trust-source/anchors; auffrischen() { trust extract-compat; }
    else zeile Zertifikate failed "Dieses System kennt Bastion nicht."; fertig; fi
    drin() { [ -f "$ordner/bastion-$1.crt" ]; }
    rein() { cp "$1" "$ordner/bastion-$2.crt" && chmod 644 "$ordner/bastion-$2.crt"; }
    raus() { rm -f "$ordner/bastion-$1.crt"; }
fi
[ "$ablage" = "Persönlich" ] && { zeile Zertifikate info "Diese Ablage gibt es nur unter Windows."; fertig; }
geaendert=""
if [ "$modus" != revert ]; then
    tmp=$(mktemp -d) || exit 1; trap 'rm -rf "$tmp"' EXIT
    printf '%s\n' "$zertifikate" | tr -d '\r' | awk -v d="$tmp" '/-----BEGIN CERTIFICATE-----/{n++; an=1} an{print > (d "/" n ".pem")} /-----END CERTIFICATE-----/{an=0}'
    set -- "$tmp"/*.pem; [ -f "$1" ] || zeile Zertifikate failed "Hier steht kein Zertifikat im Format PEM."
    for f in "$tmp"/*.pem; do
        [ -f "$f" ] || continue
        fp=$(openssl x509 -in "$f" -noout -fingerprint -sha1 2>/dev/null | sed 's/.*=//; s/://g'); [ -n "$fp" ] || { zeile Zertifikat failed "Das Zertifikat ist nicht lesbar."; continue; }
        name=$(openssl x509 -in "$f" -noout -subject -nameopt multiline 2>/dev/null | sed -n 's/^ *commonName *= //p' | head -n 1); name=${name:-$fp}
        behalte "$fp"
        if drin "$fp"; then zeile "$name" ok
        elif [ "$modus" = check ]; then zeile "$name" diff "Fehlt"
        else merke "$fp" "$name"; if aus=$(rein "$f" "$fp" 2>&1); then geaendert=1; zeile "$name" changed "Eingetragen"; else zeile "$name" failed "$aus"; fi; fi
    done
fi
zurueck() { titel=$2; raus "$1"; geaendert=1; }
zurueckstellen
[ -n "$geaendert" ] && { aus=$(auffrischen 2>&1) || zeile Zertifikatsspeicher failed "$aus"; }
fertig
