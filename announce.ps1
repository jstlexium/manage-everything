# Annonce Discord d'une nouvelle version (salon Changelog), utilisee par update.ps1.
# Mise en forme aeree : titre en gras, une ligne vide entre chaque puce, "Titre : texte" -> "**Titre** : texte",
# puce epinglee (U+1F4CC) gardee telle quelle, sans puce ronde. Captures jointes sous le texte.
# Fichier en ASCII : PowerShell 5.1 lit un .ps1 sans BOM en ANSI (emojis et accents ecrits par code).

$AnnounceChannel = '1579098272298045541'

function Format-Announce([string]$Message, [string]$Head, [string]$Link, [string]$Role) {
    $pin = [char]::ConvertFromUtf32(0x1F4CC)
    $lines = @(($Message -split "`r?`n") | Where-Object { $_.Trim() -and $_ -notmatch '^\s*Co-Authored-By:' })
    $items = $lines | Select-Object -Skip 1 | ForEach-Object {
        $t = $_.Trim() -replace '^[-*]\s*', ''
        $pinned = $t.StartsWith($pin)
        if ($pinned) { $t = $t.Substring($pin.Length).Trim() }
        if ($t -match '^(.+?) : (.+)$') { $t = "**$($Matches[1])** : $($Matches[2])" }
        if ($pinned) { "$pin $t" } else { "$([char]0x2022) $t" }
    }
    $log = "**$($lines[0].Trim())**`n`n" + ($items -join "`n`n")
    $headLine = "<@&$Role> $Head`n`n"
    $max = 2000 - $headLine.Length - $Link.Length - 2  # 2000 caracteres max (Discord)
    if ($log.Length -gt $max) { $log = $log.Substring(0, $max - 1) + [char]0x2026 }
    "$headLine$log`n`n$Link"  # lien entre <> : pas d'apercu qui repete le texte
}

# Envoie (ou, avec $MessageId, reecrit) le message, captures jointes. curl.exe : multipart simple en PowerShell 5.1.
# Jeton passe par un fichier d'en-tete, pas en argument (visible dans la liste des processus).
function Send-Announce([string]$Token, [string]$Content, [string]$Role, $Images = @(), [string]$MessageId) {
    $payload = Join-Path $env:TEMP 'me-announce.json'
    $auth = Join-Path $env:TEMP 'me-announce.hdr'
    $i = 0
    $attachments = @(foreach ($img in $Images) { @{ id = $i; filename = $img.Name }; $i++ })
    $body = @{ content = $Content; allowed_mentions = @{ roles = @($Role) }; attachments = $attachments }
    [IO.File]::WriteAllText($payload, ($body | ConvertTo-Json -Depth 4))  # UTF-8 sans BOM
    [IO.File]::WriteAllText($auth, "Authorization: Bot $Token")
    try {
        $curlArgs = @('-fsS', '-A', 'DiscordBot (https://github.com/jstlexium/manage-everything, 1.0)', '-H', "@$auth",
            '-F', "payload_json=<$payload;type=application/json")
        $i = 0
        foreach ($img in $Images) { $curlArgs += @('-F', "files[$i]=@$($img.FullName)"); $i++ }
        $url = "https://discord.com/api/v10/channels/$AnnounceChannel/messages"
        if ($MessageId) { $curlArgs += @('-X', 'PATCH', "$url/$MessageId") } else { $curlArgs += $url }
        & curl.exe @curlArgs | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Discord : echec de curl (code $LASTEXITCODE)" }
    } finally {
        Remove-Item $auth -ErrorAction SilentlyContinue
    }
}
