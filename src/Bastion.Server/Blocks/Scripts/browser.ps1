# Startseite, Lesezeichen und Erweiterungen für Edge, Chrome und Firefox über deren Richtlinien.
$chromium = @(@('Edge', $edge, 'HKLM:\SOFTWARE\Policies\Microsoft\Edge', 'https://edge.microsoft.com/extensionwebstorebase/v1/crx'), @('Chrome', $chrome, 'HKLM:\SOFTWARE\Policies\Google\Chrome', 'https://clients2.google.com/service/update2/crx'))
$links = @(Zeilen $lesezeichen | ForEach-Object { $t = Teile $_ 2; [ordered]@{ name = $(if ($t[1]) { $t[0] } else { $t[0] -replace '^https?://', '' }); url = $(if ($t[1]) { $t[1] } else { $t[0] }) } })
$ordner = if ($lesezeichenOrdner) { $lesezeichenOrdner } else { 'Lesezeichen' }
# Listen stehen als eigener Schlüssel mit den Namen 1, 2, 3.
function Liste([string]$Titel, [string]$Pfad, [string[]]$Werte) {
    for ($i = 0; $i -lt $Werte.Count; $i++) { Registrierung "$Titel $($i + 1)" $Pfad "$($i + 1)" $Werte[$i] 'String' }
}
if (-not $Zurueck) {
    foreach ($b in $chromium) {
        $name, $an, $pfad, $laden = $b
        if ($an -ne $true) { continue }
        if ($startseite) {
            Registrierung "${name}: Startseite" $pfad 'HomepageLocation' $startseite 'String'
            Registrierung "${name}: Startseite statt neuem Tab" $pfad 'HomepageIsNewTabPage' 0
            Registrierung "${name}: Beim Start öffnen" $pfad 'RestoreOnStartup' 4
            Liste "${name}: Seite beim Start" "$pfad\RestoreOnStartupURLs" @($startseite)
        }
        if ($links.Count) {
            $alle = @([ordered]@{ toplevel_name = $ordner }) + $links
            Registrierung "${name}: Lesezeichen" $pfad $(if ($name -eq 'Edge') { 'ManagedFavorites' } else { 'ManagedBookmarks' }) (ConvertTo-Json -InputObject $alle -Compress -Depth 4) 'String'
        }
        $ids = @(Zeilen $(if ($name -eq 'Edge') { $edgeErweiterungen } else { $chromeErweiterungen }) | ForEach-Object { ($_ -split '[;\s]')[0] })
        if ($ids.Count) { Liste "${name}: Erweiterung" "$pfad\ExtensionInstallForcelist" @($ids | ForEach-Object { "$_;$laden" }) }
        if ($nurErlaubte -eq $true) {
            Liste "${name}: Andere Erweiterungen sperren" "$pfad\ExtensionInstallBlocklist" @('*')
            if ($ids.Count) { Liste "${name}: Erlaubte Erweiterung" "$pfad\ExtensionInstallAllowlist" $ids }
        }
    }
    if ($firefox -eq $true) {
        $pfad = 'HKLM:\SOFTWARE\Policies\Mozilla\Firefox'
        if ($startseite) { Registrierung 'Firefox: Startseite' "$pfad\Homepage" 'URL' $startseite 'String'; Registrierung 'Firefox: Beim Start öffnen' "$pfad\Homepage" 'StartPage' 'homepage' 'String' }
        if ($links.Count) {
            $alle = @([ordered]@{ toplevel_name = $ordner }) + $links
            Registrierung 'Firefox: Lesezeichen' $pfad 'ManagedBookmarks' (ConvertTo-Json -InputObject $alle -Compress -Depth 4) 'MultiString'
        }
        $regeln = [ordered]@{}
        if ($nurErlaubte -eq $true) { $regeln['*'] = [ordered]@{ installation_mode = 'blocked' } }
        foreach ($e in Zeilen $firefoxErweiterungen) {
            $t = Teile $e 2
            # Ohne Adresse gilt die Seite von Mozilla, dort steht hinter dem Namen immer die neueste Fassung.
            $regeln[$t[0]] = [ordered]@{ installation_mode = 'force_installed'; install_url = $(if ($t[1]) { $t[1] } else { "https://addons.mozilla.org/firefox/downloads/latest/$($t[0])/latest.xpi" }) }
        }
        if ($regeln.Count) { Registrierung 'Firefox: Erweiterungen' $pfad 'ExtensionSettings' (ConvertTo-Json -InputObject $regeln -Compress -Depth 4) 'MultiString' }
    }
}
Stelle-Zurueck
Fertig
