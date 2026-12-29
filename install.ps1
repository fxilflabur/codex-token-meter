# Run with PowerShell 7 on Windows. All changes are scoped to this user's local marketplace.
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'token-meter'
$entry = Join-Path $HOME '.agents/plugins/marketplace.json'
$destination = Join-Path $HOME '.codex/plugins/token-meter'
$relative = './.codex/plugins/token-meter'
if ($PSVersionTable.PSVersion.Major -lt 7) { throw 'Use PowerShell 7 (pwsh)' }
if (!(Test-Path -LiteralPath "$source/bin/TokenMeter.exe")) { & "$PSScriptRoot/build.ps1" }
$plugin = Get-Content -LiteralPath "$source/plugin.json" -Raw -Encoding utf8 | ConvertFrom-Json
if ($plugin.name -ne 'token-meter') { throw 'Unexpected package' }
$market = [ordered]@{name='local-personal'; interface=@{displayName='Personal'}; plugins=@()}
if (Test-Path -LiteralPath $entry) {
    $market = Get-Content -LiteralPath $entry -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
    if (!$market.name -or $market.plugins -isnot [array]) { throw 'Unknown marketplace layout' }
}
$found = @($market.plugins | Where-Object { $_.name -eq $plugin.name })
if ($found.Count -gt 1 -or ($found.Count -and ($found[0].source.path -ne $relative -or $found[0].source.source -ne 'local'))) {
    throw 'A different token-meter is already registered'
}
if (Test-Path -LiteralPath $destination) {
    foreach ($item in Get-ChildItem -LiteralPath $source -File -Force -Recurse) {
        $copy = Join-Path $destination ([IO.Path]::GetRelativePath($source,$item.FullName))
        if (!(Test-Path -LiteralPath $copy -PathType Leaf) -or (Get-FileHash -LiteralPath $item.FullName).Hash -ne (Get-FileHash -LiteralPath $copy).Hash) {
            throw "Refusing to overwrite different plugin files in $destination"
        }
    }
    if (@(Get-ChildItem -LiteralPath $destination -File -Recurse -Force).Count -ne @(Get-ChildItem -LiteralPath $source -File -Recurse -Force).Count) { throw 'Unexpected files in plugin directory' }
} else {
    [void](New-Item -ItemType Directory -Force -Path (Split-Path $destination))
    Copy-Item -LiteralPath $source -Destination $destination -Recurse -Force
}
if (!$found.Count) {
    $market.plugins += [ordered]@{name=$plugin.name; source=@{source='local';path=$relative};
        policy=@{installation='AVAILABLE';authentication='ON_INSTALL'};category='Developer Tools'}
    [void](New-Item -ItemType Directory -Force -Path (Split-Path $entry))
    $json = $market | ConvertTo-Json -Depth 90
    [IO.File]::WriteAllText($entry, $json, [Text.UTF8Encoding]::new($false))
}
$selector = "token-meter@$($market.name)"
codex plugin add $selector --json
if ($LASTEXITCODE -ne 0) { throw "Could not install $selector" }
& "$destination/bin/TokenMeter.exe" --show | Out-String
if ($LASTEXITCODE -ne 0) { throw 'Failed to start the display' }
