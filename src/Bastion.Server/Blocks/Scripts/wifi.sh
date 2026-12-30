if mac; then
    port=$(networksetup -listallhardwareports | awk '/Wi-Fi|AirPort/{getline; print $2; exit}')
    [ -n "$port" ] || { zeile "$ssid" info "Dieses Gerät hat kein WLAN"; fertig; }
    da() { networksetup -listpreferredwirelessnetworks "$port" | sed 's/^[[:space:]]*//' | grep -qxF "$1"; }
    dazu_() { a=WPA2; case $sicherheit in WPA3) a=WPA3 ;; Offen) a=OPEN ;; esac; if [ $a = OPEN ]; then networksetup -addpreferredwirelessnetworkatindex "$port" "$ssid" 0 OPEN; else networksetup -addpreferredwirelessnetworkatindex "$port" "$ssid" 0 $a "$schluessel"; fi; }
    weg() { networksetup -removepreferredwirelessnetwork "$port" "$1"; }
else
    command -v nmcli >/dev/null 2>&1 || { zeile "$ssid" info "Auf diesem Gerät läuft kein NetworkManager."; fertig; }
    nmcli -t -f TYPE device | grep -q '^wifi$' || { zeile "$ssid" info "Dieses Gerät hat kein WLAN"; fertig; }
    da() { nmcli -t -f NAME connection show | sed 's/\\:/:/g' | grep -qxF "$1"; }
    # Der Schlüssel steht nicht in der Befehlszeile, sonst sähe ihn jeder Benutzer in der Prozessliste.
    dazu_() {
        weg "$ssid" >/dev/null 2>&1; d=/etc/NetworkManager/system-connections/bastion-$(printf '%s' "$ssid" | cksum | cut -d ' ' -f 1).nmconnection
        ( umask 077; { printf '[connection]\nid=%s\ntype=wifi\nautoconnect=true\n\n[wifi]\nmode=infrastructure\nssid=%s\nhidden=%s\n' "$ssid" "$ssid" "${verborgen:-false}"
          case $sicherheit in Offen) ;; WPA3) printf '\n[wifi-security]\nkey-mgmt=sae\npsk=%s\n' "$schluessel" ;; *) printf '\n[wifi-security]\nkey-mgmt=wpa-psk\npsk=%s\n' "$schluessel" ;; esac
          printf '\n[ipv4]\nmethod=auto\n\n[ipv6]\nmethod=auto\n'; } > "$d" ) && chmod 600 "$d" && nmcli connection load "$d"
    }
    weg() { nmcli connection delete id "$1"; }
fi
if [ "$modus" != revert ]; then
    stand=$(printf '%s|%s|%s|%s' "$ssid" "$sicherheit" "$schluessel" "$verborgen" | { sha256sum 2>/dev/null || shasum -a 256; } | cut -d ' ' -f 1)
    behalte "$ssid"
    if da "$ssid" && gemerkt | grep -q "^#stand	$stand"; then zeile "$ssid" ok
    elif [ "$modus" = check ]; then zeile "$ssid" diff "Fehlt"
    else
        da "$ssid" || merke "$ssid" neu
        if aus=$(dazu_ 2>&1) && da "$ssid"; then vergiss '#stand'; merke '#stand' "$stand"; zeile "$ssid" changed "Eingerichtet"; else zeile "$ssid" failed "$aus"; fi
    fi
fi
zurueck() { weg "$1"; }
zurueckstellen
[ "$modus" = revert ] && vergiss '#stand'
fertig
