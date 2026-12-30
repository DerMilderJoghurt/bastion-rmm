# Eigene Tabelle in nftables, sie zu löschen hebt alles auf. Fällt nach „minuten“ von selbst.
mac && { zeile Isolierung failed "Das geht nur unter Windows und Linux."; fertig; }
command -v nft >/dev/null 2>&1 || { zeile Isolierung failed "Dafür braucht das Gerät nftables."; fertig; }
t="inet bastion_isolierung"; da() { nft list table $t >/dev/null 2>&1; }
if [ "$modus" = revert ]; then
    systemctl stop bastion-isolierung.timer >/dev/null 2>&1
    if ! da; then zeile Isolierung ok "Das Gerät ist nicht isoliert"; elif aus=$(nft delete table $t 2>&1); then zeile Isolierung changed "Aufgehoben"; else zeile Isolierung failed "$aus"; fi
    fertig
fi
if [ "$modus" = check ]; then if da; then zeile Isolierung ok "Aktiv"; else zeile Isolierung diff "Nicht aktiv"; fi; fertig; fi
m=${minuten:-240}; [ "$m" -ge 5 ] 2>/dev/null || m=5
command -v ss >/dev/null 2>&1 || { zeile Isolierung failed "Dafür braucht das Gerät das Programm ss."; fertig; }
ziele=$(ss -Htnp state established 2>/dev/null | grep '"bastion' | awk '{print $4}' | sort -u)
[ -n "$ziele" ] || { zeile Isolierung failed "Die Verbindung des Agents ist nicht zu finden. Ohne sie wäre das Gerät nicht mehr erreichbar."; fertig; }
regeln=""
for z in $ziele; do
    port=${z##*:}; ip=${z%:*}; ip=$(printf '%s' "$ip" | tr -d '[]' | sed 's/%.*//; s/^::ffff://')
    case $ip in 127.*|::1) continue ;; *:*) f=ip6 ;; *) f=ip ;; esac
    regeln="$regeln
        $f daddr $ip tcp dport $port accept"
done
da && nft delete table $t
if ! aus=$(nft -f - 2>&1 <<ENDE
table $t {
    chain hinein { type filter hook input priority -300; policy drop;
        iif lo accept
        ct state established,related accept
        icmpv6 type { nd-neighbor-solicit, nd-neighbor-advert, nd-router-advert } accept
        udp sport 67 udp dport 68 accept
    }
    chain durch { type filter hook forward priority -300; policy drop; }
    chain hinaus { type filter hook output priority -300; policy drop;
        oif lo accept
        icmpv6 type { nd-neighbor-solicit, nd-neighbor-advert, nd-router-solicit } accept
        udp dport { 53, 67 } accept
        tcp dport 53 accept$regeln
    }
}
ENDE
); then zeile Isolierung failed "$aus"; fertig; fi
systemctl stop bastion-isolierung.timer >/dev/null 2>&1
if ! aus=$(systemd-run --unit=bastion-isolierung --on-active="${m}min" "$(command -v nft)" delete table $t 2>&1); then nft delete table $t; zeile Isolierung failed "Der Rückweg ließ sich nicht einrichten: $aus"; fertig; fi
zeile Isolierung changed "Für $m Minuten, ein Neustart hebt sie auf"
fertig
