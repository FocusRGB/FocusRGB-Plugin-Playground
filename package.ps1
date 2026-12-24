$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Join-Path $PSScriptRoot 'build/artifacts'
$publish = Join-Path $root 'publish/FocusRgb.Plugin.Playground/release'
dotnet publish "$PSScriptRoot/src" -c Release --no-build --disable-build-servers
if ($LASTEXITCODE) { throw 'Publish failed' }

function Write-Checksums($files, $path) {
    $lines = foreach ($file in $files) {
        $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $(Split-Path $file -Leaf)"
    }
    [IO.File]::WriteAllText($path, ($lines -join "`n") + "`n")
}

$names = 'focusrgb-plugin.json','focusrgb-settings.schema.json','LICENSE','FocusRgb.PluginSdk.dll',
    'FocusRgb.Plugin.Playground.dll','FocusRgb.Plugin.Playground.runtimeconfig.json','FocusRgb.Plugin.Playground.deps.json'
$files = foreach ($name in $names) { Get-Item -LiteralPath (Join-Path $publish $name) }
$sums = Join-Path $publish 'SHA256SUMS'
Write-Checksums $files.FullName $sums
$zip = Join-Path $root 'FocusRGB-Plugin-Playground.zip'
Compress-Archive -LiteralPath ($files.FullName + @($sums)) -DestinationPath $zip -Force

$manifest = Join-Path $publish 'focusrgb-plugin.json'
Write-Checksums @($zip, $manifest) (Join-Path $root 'SHA256SUMS')
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    foreach ($name in ($names + 'SHA256SUMS')) {
        if (!$archive.GetEntry($name)) { throw "Missing $name" }
    }
    $plugin = Get-Content $manifest -Raw | ConvertFrom-Json
    $settings = Get-Content "$publish/focusrgb-settings.schema.json" -Raw | ConvertFrom-Json
    if ($plugin.id -cne 'playground' -or $plugin.displayName -cne 'Playground' -or
        $plugin.contractVersion -cne '1.8' -or $plugin.schemaVersion -ne 1 -or
        ($plugin.roles -join ',') -cne 'output' -or ($plugin.resources -join ',') -cne 'network.listen.loopback,filesystem.write,process.start' -or
        ($plugin.operatingSystems -join ',') -cne 'windows' -or ($plugin.architectures -join ',') -cne 'x64,arm64' -or
        $plugin.license -cne 'MIT' -or !$archive.GetEntry($plugin.entryPoint) -or
        $settings.schemaVersion -ne 1 -or $settings.fields[0].id -cne 'autoOpenBrowser' -or $settings.fields[0].default -isnot [bool] -or $settings.fields[0].default -or
        $settings.fields[1].id -cne 'previewUrl' -or !$settings.fields[1].readOnly) {
        throw 'Invalid output plugin manifest or settings schema'
    }
    foreach ($entry in $archive.Entries) {
        $stream = $entry.Open()
        try {
            $actual = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash
            $expected = (Get-FileHash -LiteralPath (Join-Path $publish $entry.FullName) -Algorithm SHA256).Hash
            if ($actual -ne $expected) { throw "Corrupt entry $($entry.FullName)" }
        } finally { $stream.Dispose() }
    }
    Write-Output "Verified $zip"
} finally { $archive.Dispose() }
