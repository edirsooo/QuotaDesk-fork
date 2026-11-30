# Compila o QuotaDesk e instala em .\app (preservando a versão anterior).
# Uso:  powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 [-NoInstall] [-SkipTests] [-PublishUpdate -SigningKey <arquivo>]
# Antes de instalar roda os autotestes rápidos (sem janela e sem gastar cota); com falha, não instala.
# Instalações anteriores: ficam as 3 mais novas em work\app-previous-*; as outras vão para a lixeira de revisão.
# publicação do feed da rede local agora exige -PublishUpdate (desligado por padrão) para manter a instalação local isolada.
param([switch]$NoInstall, [switch]$SkipTests, [switch]$PublishUpdate, [string]$SigningKey = '')
$ErrorActionPreference = 'Stop'
$project = $PSScriptRoot
$work = Join-Path (Split-Path (Split-Path $project)) 'work'
$dotnet = Join-Path $work 'dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }
$env:DOTNET_CLI_HOME = Join-Path $work 'dotnet-home'
$env:NUGET_PACKAGES = Join-Path $work 'nuget-packages'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$staging = Join-Path $work 'app-staging'
$config = Join-Path $work 'NuGet.Config'
$configArgs = if (Test-Path $config) { @('--configfile', $config) } else { @() }

$buildId = Get-Date -Format 'yyyyMMdd-HHmmss'
& $dotnet publish (Join-Path $project 'AIUsageMonitor.csproj') -c Release -r win-x64 --self-contained "-p:BuildId=$buildId" -o $staging @configArgs
if ($LASTEXITCODE -ne 0) { throw 'Falha na compilação.' }
if ($NoInstall) { "Compilado em $staging"; return }

if (-not $SkipTests) {
  $reports = Join-Path $work 'build-testes'
  New-Item -ItemType Directory -Force $reports | Out-Null
  $failed = @()
  foreach ($t in 'todo','central','claude','plans','antigravity','credits','renewal','extras','cleanup','sound') {
    $file = Join-Path $reports "selftest-$t.txt"
    $p = Start-Process -FilePath (Join-Path $staging 'QuotaDesk.exe') -ArgumentList "--selftest-$t", "`"$file`"" -PassThru -WindowStyle Hidden
    if (-not $p.WaitForExit(180000)) { $p.Kill(); $failed += "$t (tempo esgotado)"; continue }
    if ($p.ExitCode -ne 0 -or -not (Test-Path $file) -or (Select-String -LiteralPath $file -Pattern '^FAIL' -Quiet)) { $failed += $t }
  }
  if ($failed.Count -gt 0) { throw "Autotestes falharam: $($failed -join ', '). Relatórios em $reports. Nada foi instalado." }
  "Autotestes ok."
}

$app = Join-Path $project 'app'
# protege o feed já publicado quando -PublishUpdate não é pedido — não substitui a pasta se update-feed\app-folder.txt ainda aponta para .\app.
$feedPointer = Join-Path $project 'update-feed\app-folder.txt'
if (-not $PublishUpdate -and (Test-Path -LiteralPath $feedPointer)) {
  $servedDir = (Get-Content -LiteralPath $feedPointer -Raw -ErrorAction SilentlyContinue)
  if ($servedDir) {
    $normServed = [System.IO.Path]::GetFullPath($servedDir.Trim()).TrimEnd('\', '/')
    $normApp = [System.IO.Path]::GetFullPath($app).TrimEnd('\', '/')
    if ($normServed.Equals($normApp, [System.StringComparison]::OrdinalIgnoreCase)) {
      throw "Bloqueado: update-feed\app-folder.txt ainda aponta para $app. Preserve o release atual do feed antes de instalar localmente."
    }
  }
}
$previous = Join-Path $work ('app-previous-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
$running = Get-Process QuotaDesk -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$app*" }
$running | Stop-Process -Force
foreach ($p in $running) { $null = $p.WaitForExit(10000) }
Start-Sleep -Milliseconds 300
# The old install is moved aside whole (nothing is erased): files the new publish no longer ships do not linger.
if (Test-Path $app) {
  for ($i = 0; $i -lt 10; $i++) {
    try { Move-Item -LiteralPath $app -Destination $previous -ErrorAction Stop; break }
    catch { if ($i -eq 9) { throw "A pasta app está em uso e não pôde ser trocada: $($_.Exception.Message)" }; Start-Sleep -Milliseconds 500 }
  }
}
New-Item -ItemType Directory -Path $app | Out-Null
Copy-Item -Path (Join-Path $staging '*') -Destination $app -Recurse -Force
& (Join-Path $project 'install-shortcuts.ps1')

# Old installs beyond the 3 newest go to the review trash (the user empties it), with a line saying what they are.
$trash = 'C:\LIXEIRA do QuotaDesk'
if (Test-Path $trash) {
  $old = Get-ChildItem -LiteralPath $work -Directory -Filter 'app-previous-*' | Sort-Object Name -Descending | Select-Object -Skip 3
  if ($old) {
    $day = Join-Path $trash (Get-Date -Format 'yyyy-MM-dd')
    $dest = Join-Path $day 'QuotaDesk\work'
    New-Item -ItemType Directory -Force $dest | Out-Null
    foreach ($d in $old) {
      Move-Item -LiteralPath $d.FullName -Destination (Join-Path $dest $d.Name)
      Add-Content -LiteralPath (Join-Path $day '_O QUE ESTÁ AQUI.txt') -Encoding UTF8 -Value "QuotaDesk\work\$($d.Name) — instalação antiga do QuotaDesk, guardada pelo build.ps1 (ficam só as 3 mais novas em work)."
    }
    "Instalações antigas movidas para $dest : $($old.Count)"
  }
}

# publicação do feed assinado para os outros PCs só acontece com -PublishUpdate explícito.
if ($PublishUpdate) {
  $signing = $SigningKey
  if ($signing -and (Test-Path -LiteralPath $signing)) {
    $signing = (Resolve-Path -LiteralPath $signing).ProviderPath
    $pub = Start-Process -FilePath (Join-Path $app 'QuotaDesk.exe') -ArgumentList '--publish-update', "`"$app`"", "`"$signing`"" -PassThru -WindowStyle Hidden
    if ($pub.WaitForExit(60000) -and $pub.ExitCode -eq 0) { Get-Content -LiteralPath (Join-Path $project 'update-feed-ultimo.txt') -ErrorAction SilentlyContinue }
    else { 'Aviso: a atualização para os outros PCs não foi publicada.' }
  }
}

# Start through WMI so QuotaDesk does not belong to whatever launched this script: a terminal inside Claude, Codex
# or an IDE puts its children in a job that is killed when that app closes or updates (and may forbid breakaway).
$exe = Join-Path $app 'QuotaDesk.exe'
$started = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = "`"$exe`" --open"; CurrentDirectory = $app }
if ($started.ReturnValue -ne 0) { Start-Process -FilePath $exe -ArgumentList '--open' }
"Instalado em $app (anterior preservado em $previous)"
