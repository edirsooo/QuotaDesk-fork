# Baixa a versao mais nova publicada no GitHub, confere a soma SHA-256 e instala. As preferencias sao mantidas.
param([string]$ExpectedTag, [string]$ExpectedDigest, [switch]$SoBaixar, [switch]$Forcar, [string]$Destino = (Join-Path ([IO.Path]::GetTempPath()) ('QuotaDesk-atualizar-' + [guid]::NewGuid().ToString('N').Substring(0,8))))
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
try {
    $cab = @{ 'User-Agent' = 'QuotaDesk' }
    $api = 'https://api.github.com/repos/edirsooo/QuotaDesk-fork/releases/latest'
    $r = Invoke-RestMethod -UseBasicParsing -Uri $api -Headers $cab
    if ($r.draft -or $r.prerelease -or $r.tag_name -cnotmatch '^v[0-9]{8}-[0-9]{4}$') { throw 'Versao invalida.' }
    if ($ExpectedTag -and $ExpectedTag -cne $r.tag_name) { throw 'A versao mudou. Verifique novamente.' }
    # Ja instalada por aqui: nada e baixado nem reiniciado. -Forcar instala de novo.
    $marca = Join-Path $env:LOCALAPPDATA 'Programs\QuotaDesk.versao'
    if (-not $ExpectedTag -and -not $SoBaixar -and -not $Forcar -and (Test-Path -LiteralPath $marca) -and (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'Programs\QuotaDesk\QuotaDesk.exe')) -and [IO.File]::ReadAllText($marca).Trim() -eq $r.tag_name) { Write-Host ('Voce ja tem a versao mais nova (' + $r.tag_name + '). Para o T3 Code e o Habblaud, use o EXTRAS.bat.'); exit 0 }
    $a = @($r.assets | Where-Object { $_.name -match '^QuotaDesk-\d{8}-\d{4}\.zip$' })
    if ($a.Count -ne 1) { throw 'A versao publicada nao tem o pacote esperado.' }
    $a = $a[0]
    if ($a.digest -notmatch '^sha256:[0-9a-f]{64}$') { throw 'O GitHub nao informou a soma do arquivo.' }
    if ($ExpectedTag -and $ExpectedDigest -cne $a.digest) { throw 'O pacote mudou. Verifique novamente.' }
    if ($a.name -cne ('QuotaDesk-' + $r.tag_name.Substring(1) + '.zip') -or $a.browser_download_url -cne ("https://github.com/edirsooo/QuotaDesk-fork/releases/download/" + $r.tag_name + "/" + $a.name)) { throw 'Endereco de download inesperado.' }
    Write-Host ("Baixando " + $r.tag_name + " (" + [int]($a.size / 1MB) + " MB)...")
    New-Item -ItemType Directory -Path $Destino -Force | Out-Null
    $zip = Join-Path $Destino $a.name
    Invoke-WebRequest -UseBasicParsing -Uri $a.browser_download_url -OutFile $zip
    $s = [IO.File]::OpenRead($zip); $h = [Security.Cryptography.SHA256]::Create()
    try { $soma = [BitConverter]::ToString($h.ComputeHash($s)).Replace('-','').ToLowerInvariant() } finally { $s.Dispose(); $h.Dispose() }
    if ($a.digest -ne "sha256:$soma") { throw 'O arquivo baixado veio diferente do publicado. Nada foi instalado.' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $Destino)
    $p = Join-Path $Destino 'QuotaDesk'
    if ($SoBaixar) { & (Join-Path $p 'INSTALAR.ps1') -VerifyOnly; exit $LASTEXITCODE }
    & powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File (Join-Path $p 'INSTALAR.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'A instalacao nao foi concluida. Leia o aviso acima.' }
    [IO.File]::WriteAllText($marca, $r.tag_name)
    if (-not $ExpectedTag -and (Test-Path -LiteralPath (Join-Path $env:USERPROFILE 'habblaud-docker'))) { & powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File (Join-Path $p 'EXTRAS.ps1') -Quais habblaud }
} catch {
    Write-Host ('Nao foi possivel atualizar: ' + $_.Exception.Message) -ForegroundColor Red
    exit 1
}
