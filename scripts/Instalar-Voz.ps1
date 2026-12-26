$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)
$cli = Join-Path $PWD 'dist\app\itachi-cli.exe'
function Get-JarvisVoiceStatus {
    $response = & $cli parts
    if ($LASTEXITCODE) { throw 'No se pudo conectar con Jarvis. Abre Jarvis.cmd y vuelve a intentarlo.' }
    $state = $response | ConvertFrom-Json
    $part = $state.parts | Where-Object { $_.id -eq 'hearing' }
    if (!$part) { throw 'No se encontro el componente de voz.' }
    if ($state.busy -and !$part.busy) { throw 'Hay otra descarga en curso.' }
    return $part
}
& "$PSScriptRoot\Iniciar-Jarvis.ps1"
Write-Host 'Esperando a Jarvis...'
for ($try = 0; $try -lt 45; $try++) {
    Start-Sleep -Seconds 1
    if (Get-Process ItachiCore -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $PWD 'dist\app\ItachiCore.exe') }) { break }

}
$voice = Get-JarvisVoiceStatus
if (!$voice.installed -and !$voice.busy) {
    Write-Host "Descargando Whisper para Jarvis. Se recomienda NVIDIA con 4 GB. Faltan $([math]::Ceiling($voice.left / 1MB)) MB."
    & $cli parts.get id=hearing | Out-Null
    if ($LASTEXITCODE) { throw 'No se pudo iniciar la descarga.' }
}
while (!$voice.installed) {
    Start-Sleep -Seconds 2
    $voice = Get-JarvisVoiceStatus
    if ($voice.failed) { throw $voice.failed }
    if (!$voice.busy -and !$voice.installed) { throw 'Descarga incompleta. Vuelve a intentarlo.' }
    Write-Progress -Activity 'Jarvis - Instalando voz' -Status "$([math]::Floor($voice.got / 1MB)) MB descargados"
}
Write-Host 'Listo. Pulsa Ctrl+Alt+V y di "modo Dios" o "modo normal".'
