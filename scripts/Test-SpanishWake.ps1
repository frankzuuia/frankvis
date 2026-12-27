Set-Location -LiteralPath (Split-Path $PSScriptRoot)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Speech
$dir=(New-Item -Force -ItemType Directory -Path dist/qa-skills/wake).FullName
$format=[System.Speech.AudioFormat.SpeechAudioFormatInfo]::new(16000,[System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen,[System.Speech.AudioFormat.AudioChannel]::Mono)
$s=[System.Speech.Synthesis.SpeechSynthesizer]::new()
try {
$ix=0
foreach ($v in @($s.GetInstalledVoices()|Where-Object {$_.Enabled -and $_.VoiceInfo.Culture.Name.StartsWith("es")})) {
$s.SelectVoice($v.VoiceInfo.Name)
foreach($r in @(-2,0,2)) {
$s.Rate=$r
foreach ($phrase in @('Jarvis','Jarvis, abre el calendario','Oye Jarvis','Qué hora es','Voy a revisar los archivos','Ya viste la llave','Jardines y servicios','Abre la hoja de cálculo','Hola, Javier','Gracias por la ayuda','Hay varias herramientas disponibles')){
$label=if ($phrase.Contains('Jarvis')){'name'}else{'other'}
$path=Join-Path $dir ("{0}-{1}-{2}-{3}.pcm" -f $label,$v.VoiceInfo.Name,$r,$ix++)
$s.SetOutputToAudioStream(($stream=[IO.MemoryStream]::new()),$format)
$s.Speak($phrase)
[IO.File]::WriteAllBytes($path,$stream.ToArray())
$s.SetOutputToNull()
$stream.Dispose()
}
}
}
}finally{$s.Dispose()}
Get-ChildItem -LiteralPath $dir -Filter '*.pcm'|Group-Object {$_.Name.Split('-')[0]}|Select-Object Name,Count
$env:JARVIS_WAKE_QA=(Resolve-Path dist/qa-skills/wake).Path
$env:ITACHI_MODELS=(Resolve-Path models).Path
dotnet test tests/Itachi.Tests -c Release --no-restore --filter "FullyQualifiedName~Recovery_wake" --nologo *> dist/qa-skills/wake.log
$statusCode=$LASTEXITCODE
Get-Content dist/qa-skills/wake.log -Tail 16
Get-Content dist/qa-skills/wake/metrics.txt -ErrorAction SilentlyContinue|Select-Object -First 14
exit $statusCode
