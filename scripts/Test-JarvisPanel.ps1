# Run in a new PowerShell process from a built local installation.
param([switch]$Installed)
Set-Location -LiteralPath (Split-Path $PSScriptRoot)
$ErrorActionPreference='Stop'
$dir=(New-Item -ItemType Directory -Force -Path dist/qa-skills/inventory).FullName
$env:ITACHI_PIPE="qa-accounts-"+[guid]::NewGuid().ToString("N")
$env:ITACHI_SPATIAL=$env:ITACHI_PIPE
$env:ITACHI_DATA=(New-Item -ItemType Directory -Path (Join-Path $dir $env:ITACHI_PIPE)).FullName
$env:ITACHI_NO_VOICE='1';$env:ITACHI_NO_SPAWN='1';$env:ITACHI_NO_KEYS='1';$env:ITACHI_NO_SETUP='1'
$cli=(Resolve-Path dist/app/itachi-cli.exe).Path
$svc=(Resolve-Path src/Itachi.Service/bin/Release/net10.0-windows10.0.22621.0/ItachiCore.exe).Path
$panel=(Resolve-Path src/Itachi.Spatial/bin/Release/net10.0-windows10.0.22621.0/ItachiSpatial.exe).Path
if ($Installed) {
 $svc=(Resolve-Path dist/app/ItachiCore.exe).Path
 $panel=(Resolve-Path dist/v2/ItachiSpatial.exe).Path
}
function Invoke-PanelProbe([string]$line){
 $pipe=[IO.Pipes.NamedPipeClientStream]::new('.',($env:ITACHI_SPATIAL+'-control'),[IO.Pipes.PipeDirection]::InOut)
 try{$pipe.Connect(8000);$out=[IO.StreamWriter]::new($pipe);$out.AutoFlush=$true;$inputReader=[IO.StreamReader]::new($pipe);$out.WriteLine($line);$inputReader.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(6)).GetAwaiter().GetResult()}finally{$pipe.Dispose()}
}
foreach($sub in @('skills','skill-runtime')){[void](New-Item -ItemType Directory -Path (Join-Path $env:ITACHI_DATA $sub))}
foreach($guide in Get-ChildItem data/skills -Filter '*.json'){
 $g=Get-Content $guide.FullName -Raw|ConvertFrom-Json
 if($g.name -in @('Spreadsheets','excel-live-control') -and $g.source.StartsWith('.codex\plugins\cache\openai-primary-runtime\')){
 foreach($sub in @('skills','skill-runtime')){Copy-Item -LiteralPath (Join-Path "data/$sub" $guide.Name) -Destination (Join-Path $env:ITACHI_DATA $sub)}
 }
}
$p=Start-Process -FilePath $svc -WorkingDirectory (Split-Path $svc) -WindowStyle Hidden -PassThru
$ui=$null
try {
 $view=& $cli accounts|ConvertFrom-Json
 if($LASTEXITCODE -or $view.accounts.Count -ne 4 -or $view.skills.total -ne 2){throw 'no inventory'}
 $view|ConvertTo-Json -Depth 4
 $ui=Start-Process -FilePath $panel -WorkingDirectory (Split-Path $panel) -WindowStyle Hidden -ArgumentList '--unseen','--mute','--quiet-start' -PassThru
 $null=Invoke-PanelProbe 'hud.on'
 for($i=0;$i -lt 15;$i++){Start-Sleep -Milliseconds 700;$r=Invoke-PanelProbe report;if($r.Contains("skills=1/2")){break}}
 $r
 if(!$r.Contains("accounts=1/4, mcp=0/0, skills=1/2") -or !$r.Contains('links@')){throw 'HUD counts missing'}
 $doc=Get-ChildItem (Join-Path $env:ITACHI_DATA 'skill-runtime') -Filter '*.json'|Where-Object {(Get-Content $_.FullName -Raw|ConvertFrom-Json).workbookReady}|Select-Object -First 1
 if ($doc -and $doc.FullName.StartsWith($env:ITACHI_DATA)){[IO.File]::Move($doc.FullName,($doc.FullName+'.invalid'))}else{throw 'setup'}
 Start-Sleep -Seconds 7
 $r=Invoke-PanelProbe report;$r
 if(!$r.Contains("skills=0/2")){throw 'HUD failed to refresh'}
 $mcpFile=Join-Path $env:ITACHI_DATA 'mcp.json'
 if(!$env:ITACHI_DATA.StartsWith($dir) -or !$env:ITACHI_PIPE.StartsWith('qa-accounts-')){throw 'solo en pruebas'}
 & $cli settings.set key=mcp value=true |Out-Null
 $local=@{command=$cli;args=@('mcp')}
 $off=@{command=$cli;args=@('mcp');disabled=$true}
 @{mcpServers=@{local=$local;disabled=$off}}|ConvertTo-Json -Depth 6|Set-Content -LiteralPath $mcpFile -Encoding utf8
 Start-Sleep -Seconds 2
 $snapshot= & $cli mcp.status | ConvertFrom-Json
 $snapshot.servers|Select-Object name,state,toolCount|Format-Table
 $view= & $cli accounts|ConvertFrom-Json
 if($view.mcp.ready -ne 1 -or $view.mcp.total -ne 2){throw 'MCP expected 1/2'}
 Start-Sleep -Seconds 7
 $r=Invoke-PanelProbe report;$r
 if(!$r.Contains("mcp=1/2")){throw 'HUD failed to refresh MCP'}
 $r|Set-Content (Join-Path $env:ITACHI_DATA 'qa.txt')
} finally {
 if ($ui -and !$ui.HasExited) {try{[void](Invoke-PanelProbe exit)}catch{}}
 if(!$p.HasExited){& $cli quit|Out-Null}
 if(!$p.WaitForExit(10000)){throw 'El servicio de prueba sigue activo'}
 if($ui -and !$ui.WaitForExit(9000)){throw 'El panel de prueba sigue activo'}
 "Service exit=$($p.ExitCode) Panel exit=$($ui.ExitCode) Profile=$($env:ITACHI_PIPE)"
}
