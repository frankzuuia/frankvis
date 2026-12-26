$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)
$root = (Get-Location).Path
$service = Join-Path $root 'dist\app\ItachiCore.exe'
$screen = Join-Path $root 'dist\v2\ItachiSpatial.exe'
$cli = Join-Path $root 'dist\app\itachi-cli.exe'
$legacy = Join-Path $env:LOCALAPPDATA 'Programs\ITACHI\app'
$legacyScreen = Join-Path $legacy 'ItachiSpatial.exe'
$legacyService = Join-Path $legacy 'ItachiCore.exe'
$session = (Get-Process -Id $PID).SessionId
$running = @(Get-Process -Name ItachiCore,ItachiSpatial -ErrorAction SilentlyContinue | Where-Object {
    $_.SessionId -eq $session -and $_.Path -in $screen,$service,$legacyScreen,$legacyService
})
$pending = Join-Path $root 'dist\next\jarvis.pending'
$update = Test-Path -LiteralPath $pending
if ($update -or ($running.Path -contains $legacyScreen) -or ($running.Path -contains $legacyService)) {
    if ($running.Name -contains 'ItachiCore') {
        Write-Host 'Reiniciando Jarvis para aplicar los cambios...'
        & $cli quit | Out-Null
        if ($LASTEXITCODE) { throw 'Cierra Jarvis y vuelve a abrir Jarvis.cmd.' }
        foreach ($app in $running) {
            if (!$app.HasExited -and !$app.WaitForExit(15000)) { throw 'Cierra la ventana anterior y vuelve a abrir Jarvis.cmd.' }
        }
    }
    if ($update) {
        foreach ($name in 'Itachi.Core.dll','Itachi.Hands.dll','ItachiCore.dll') {
            $source = Join-Path $root "dist\next\$name"
            $target = Join-Path $root "dist\app\$name"
            if (!(Test-Path -LiteralPath $source)) { throw "Falta $name" }
            if ((Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
                Copy-Item -LiteralPath $source -Destination $target -Force
            }
        }
        if (Test-Path -LiteralPath "$root\dist\next-ui\jarvis.pending") {
            foreach ($name in 'Itachi.Core.dll','ItachiSpatial.dll') {
                Copy-Item -LiteralPath "$root\dist\next-ui\$name" -Destination "$root\dist\v2\$name" -Force
            }
            Rename-Item -LiteralPath "$root\dist\next-ui\jarvis.pending" -NewName ("aplicada-" + [guid]::NewGuid().ToString('N'))
        }
        Rename-Item -LiteralPath $pending -NewName ("aplicada-" + [guid]::NewGuid().ToString('N'))
    }
}
Start-Process -FilePath $screen -WindowStyle Hidden
# Update only this user's shortcuts to the old copy, preserving any unrelated shortcut.
try {
    $shell = New-Object -ComObject WScript.Shell
    foreach ($folder in 'Desktop','Programs','Startup') {
        $dir = [Environment]::GetFolderPath($folder)
        $old = Join-Path $dir 'ITACHI.lnk'
        $new = Join-Path $dir 'Jarvis.lnk'
        if (Test-Path -LiteralPath $old) {
            $link = $shell.CreateShortcut($old)
            if ($link.TargetPath -in $legacyScreen,$screen) {
                $link.TargetPath = $screen
                $link.WorkingDirectory = Split-Path $screen
                $link.IconLocation = "$screen,0"
                $link.Description = 'Jarvis - Tu asistente personal'
                $link.Save()
                if (!(Test-Path -LiteralPath $new)) { Rename-Item -LiteralPath $old -NewName 'Jarvis.lnk' }
            }
        }
        if ($folder -ne 'Startup' -and !(Test-Path -LiteralPath $new)) {
            $link = $shell.CreateShortcut($new)
            $link.TargetPath = $screen
            $link.WorkingDirectory = Split-Path $screen
            $link.Description = 'Jarvis - Tu asistente personal'
            $link.Save()
        }
    }
} catch { Write-Warning $_.Exception.Message }
