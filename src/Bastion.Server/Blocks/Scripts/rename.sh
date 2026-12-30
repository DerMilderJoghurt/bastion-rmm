[ -n "$domaene" ] && zeile "Domäne" info "Den Beitritt zur Domäne gibt es nur unter Windows."
[ -n "$muster" ] || fertig
if mac; then sn=$(ioreg -l | awk -F '"' '/IOPlatformSerialNumber/{print $4; exit}'); art=MAC; else sn=$(cat /sys/class/dmi/id/product_serial 2>/dev/null); art=LX; fi
sn=$(printf '%s' "$sn" | tr -cd 'A-Za-z0-9')
case $sn in ToBeFilledByOEM|DefaultString|None|NotSpecified) sn="" ;; esac
case $muster in *"{Seriennummer"*) [ -n "$sn" ] || { zeile Name failed "Dieses Gerät hat keine brauchbare Seriennummer."; fertig; } ;; esac
soll=$(printf '%s' "$muster" | awk -v sn="$sn" -v art="$art" '{ while (match($0, /\{(Seriennummer|Art)(:[0-9]+)?\}/)) { t = substr($0, RSTART + 1, RLENGTH - 2); n = split(t, p, ":"); w = (p[1] == "Art") ? art : sn; if (n > 1 && length(w) > p[2] + 0) w = substr(w, length(w) - p[2] + 1); $0 = substr($0, 1, RSTART - 1) w substr($0, RSTART + RLENGTH) } print }' | sed 's/ä/ae/g; s/ö/oe/g; s/ü/ue/g; s/ß/ss/g; s/[^A-Za-z0-9-]/-/g; s/--*/-/g; s/^-//; s/-$//')
[ -n "$soll" ] && [ ${#soll} -le 63 ] || { zeile Name failed "„$soll“ geht nicht: 1 bis 63 Zeichen."; fertig; }
ist=$(hostname | cut -d . -f 1)
if [ "$ist" = "$soll" ]; then zeile Name ok "$ist"
elif [ "$modus" = check ]; then zeile Name diff "Künftig $soll"
else
    if mac; then aus=$(scutil --set ComputerName "$soll" 2>&1 && scutil --set LocalHostName "$soll" 2>&1 && scutil --set HostName "$soll" 2>&1); r=$?
    else aus=$(hostnamectl set-hostname "$soll" 2>&1); r=$?; [ $r = 0 ] && grep -q "[[:space:]]$ist\$" /etc/hosts && sed -i "s/\([[:space:]]\)$ist\$/\1$soll/" /etc/hosts; fi
    if [ $r = 0 ]; then zeile Name changed "Künftig $soll"; else zeile Name failed "$aus"; fi
fi
fertig
