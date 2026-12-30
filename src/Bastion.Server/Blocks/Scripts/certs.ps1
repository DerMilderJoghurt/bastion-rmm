# Zertifikate in den Speicher des Computers. Mehrere stehen einfach untereinander.
$speicher = switch ("$ablage") { 'Zwischenstelle' { 'CA' } 'Vertrauenswürdige Herausgeber' { 'TrustedPublisher' } 'Persönlich' { 'My' } default { 'Root' } }
$Block.Arten['zert'] = {
    param($Teile, $Alt)
    $s = New-Object Security.Cryptography.X509Certificates.X509Store($Teile[1], 'LocalMachine'); $s.Open('ReadWrite')
    foreach ($c in @($s.Certificates | Where-Object { $_.Thumbprint -eq $Teile[2] })) { $s.Remove($c) }
    $s.Close()
}
if (-not $Zurueck) {
    $teile = [regex]::Matches("$zertifikate", '-----BEGIN CERTIFICATE-----(.+?)-----END CERTIFICATE-----', 'Singleline')
    if (-not $teile.Count) { Zeile 'Zertifikate' 'failed' 'Hier steht kein Zertifikat im Format PEM.' }
    foreach ($t in $teile) {
        try {
            $c = New-Object Security.Cryptography.X509Certificates.X509Certificate2(, [Convert]::FromBase64String(($t.Groups[1].Value -replace '\s', '')))
            $name = $c.GetNameInfo('SimpleName', $false); if (-not $name) { $name = $c.Subject }
            $schluessel = "zert|$speicher|$($c.Thumbprint)|$name"
            $s = New-Object Security.Cryptography.X509Certificates.X509Store($speicher, 'LocalMachine'); $s.Open('ReadWrite')
            $da = @($s.Certificates | Where-Object { $_.Thumbprint -eq $c.Thumbprint }).Count -gt 0
            if ($da) { Behalte $schluessel; Zeile $name 'ok' "Gültig bis $($c.NotAfter.ToString('dd.MM.yyyy'))" }
            elseif ($c.NotAfter -lt (Get-Date)) { Zeile $name 'failed' "Abgelaufen am $($c.NotAfter.ToString('dd.MM.yyyy'))" }
            elseif ($Pruefen) { Zeile $name 'diff' 'Fehlt' }
            else { Merke $schluessel @{ neu = $true }; $s.Add($c); Zeile $name 'changed' "Gültig bis $($c.NotAfter.ToString('dd.MM.yyyy'))" }
            $s.Close()
        }
        catch { Zeile 'Zertifikat' 'failed' "$($_.Exception.Message)" }
    }
}
Stelle-Zurueck
Fertig
