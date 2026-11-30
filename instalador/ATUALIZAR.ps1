# Baixa a versao mais nova publicada no GitHub, confere a soma SHA-256 e instala. As preferencias sao mantidas.
param([switch]$SoBaixar, [switch]$Forcar, [string]$Destino = (Join-Path ([IO.Path]::GetTempPath()) ('QuotaDesk-atualizar-' + [guid]::NewGuid().ToString('N').Substring(0,8))))
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
# Se o repositorio for privado: entra com a conta do GitHub desta pessoa, pelo login do proprio Git (nada e guardado nem mostrado aqui).
function Entra-GitHub {
    $git = Get-Command 'git.exe' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    $exe = if ($git) { $git.Source } else { Join-Path $env:ProgramFiles 'Git\cmd\git.exe' }
    if (-not (Test-Path -LiteralPath $exe)) { throw 'O pacote e privado e falta o Git para entrar na sua conta. Baixe pelo navegador, com a sua conta: https://github.com/edirsooo/QuotaDesk-fork/releases/latest' }
    Write-Host 'O pacote e privado. Entrando com a sua conta do GitHub (pode abrir o navegador)...'
    $pede = New-Object Diagnostics.ProcessStartInfo $exe, 'credential fill'
    $pede.UseShellExecute = $false; $pede.RedirectStandardInput = $true; $pede.RedirectStandardOutput = $true
    # Com a janela em UTF-8, o .NET poe uma marca invisivel no comeco do texto e o Git recusa.
    $antes = $null; try { $antes = [Console]::InputEncoding; [Console]::InputEncoding = New-Object Text.UTF8Encoding $false } catch { }
    try { $p = [Diagnostics.Process]::Start($pede) } finally { if ($antes) { try { [Console]::InputEncoding = $antes } catch { } } }
    $b = [Text.Encoding]::ASCII.GetBytes("protocol=https`nhost=github.com`n`n")
    $p.StandardInput.BaseStream.Write($b, 0, $b.Length); $p.StandardInput.BaseStream.Close()
    $t = $p.StandardOutput.ReadToEnd(); $p.WaitForExit()
    $m = [regex]::Match($t, '(?m)^password=(.+?)\r?$')
    if (-not $m.Success) { throw 'Nao entrou na conta do GitHub.' }
    $m.Groups[1].Value
}
try {
    $cab = @{ 'User-Agent' = 'QuotaDesk' }
    $api = 'https://api.github.com/repos/edirsooo/QuotaDesk-fork/releases/latest'
    try { $r = Invoke-RestMethod -UseBasicParsing -Uri $api -Headers $cab }
    catch {
        if (-not $_.Exception.Response -or [int]$_.Exception.Response.StatusCode -ne 404) { throw }
        $cab['Authorization'] = 'Bearer ' + (Entra-GitHub)
        try { $r = Invoke-RestMethod -UseBasicParsing -Uri $api -Headers $cab } catch { throw 'A sua conta do GitHub nao tem acesso ao pacote. Peca o convite a quem cuida dele.' }
    }
    # Ja instalada por aqui: nada e baixado nem reiniciado. -Forcar instala de novo.
    $marca = Join-Path $env:LOCALAPPDATA 'Programs\QuotaDesk.versao'
    if (-not $SoBaixar -and -not $Forcar -and (Test-Path -LiteralPath $marca) -and (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'Programs\QuotaDesk\QuotaDesk.exe')) -and [IO.File]::ReadAllText($marca).Trim() -eq $r.tag_name) { Write-Host ('Voce ja tem a versao mais nova (' + $r.tag_name + '). Para o T3 Code e o Habblaud, use o EXTRAS.bat.'); exit 0 }
    $a = @($r.assets | Where-Object { $_.name -match '^QuotaDesk-\d{8}-\d{4}\.zip$' })
    if ($a.Count -ne 1) { throw 'A versao publicada nao tem o pacote esperado.' }
    $a = $a[0]
    if ($a.digest -notmatch '^sha256:[0-9a-f]{64}$') { throw 'O GitHub nao informou a soma do arquivo.' }
    if ($a.browser_download_url -notlike 'https://github.com/edirsooo/QuotaDesk-fork/releases/download/*') { throw 'Endereco de download inesperado.' }
    Write-Host ("Baixando " + $r.tag_name + " (" + [int]($a.size / 1MB) + " MB)...")
    New-Item -ItemType Directory -Path $Destino -Force | Out-Null
    $zip = Join-Path $Destino $a.name
    if ($cab['Authorization']) {
        if ($a.url -notlike 'https://api.github.com/repos/edirsooo/QuotaDesk-fork/releases/assets/*') { throw 'Endereco de download inesperado.' }
        # O acesso vai so para o GitHub; o endereco temporario do arquivo e baixado sem ele.
        $q = [Net.HttpWebRequest]::Create($a.url); $q.AllowAutoRedirect = $false; $q.UserAgent = 'QuotaDesk'; $q.Accept = 'application/octet-stream'; $q.Headers['Authorization'] = $cab['Authorization']
        $s0 = $q.GetResponse(); $vai = $s0.Headers['Location']; $s0.Close()
        if (-not $vai -or ([Uri]$vai).Scheme -ne 'https' -or ([Uri]$vai).Host -notmatch '(^|\.)githubusercontent\.com$') { throw 'Endereco de download inesperado.' }
        Invoke-WebRequest -UseBasicParsing -Uri $vai -OutFile $zip
    } else { Invoke-WebRequest -UseBasicParsing -Uri $a.browser_download_url -OutFile $zip }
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
    if (Test-Path -LiteralPath (Join-Path $env:USERPROFILE 'habblaud-docker')) { & powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File (Join-Path $p 'EXTRAS.ps1') -Quais habblaud }
} catch {
    Write-Host ('Nao foi possivel atualizar: ' + $_.Exception.Message) -ForegroundColor Red
    exit 1
}
