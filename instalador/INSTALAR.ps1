[CmdletBinding()]
param([switch]$VerifyOnly, [string]$TestRoot)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$env:PSModulePath = (Join-Path $PSHOME 'Modules') + ';' + $env:PSModulePath
function FileHash([string]$p) {
    $stream = [IO.File]::OpenRead($p)
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-','') }
    finally { $stream.Dispose(); $algorithm.Dispose() }
}
function Full([string]$p) { [IO.Path]::GetFullPath($p) }
function Inside([string]$p,[string]$base) {
    (Full $p).StartsWith((Full $base).TrimEnd('\') + '\',[StringComparison]::OrdinalIgnoreCase)
}
try {
    $package = Full $PSScriptRoot
    $manifest = Get-Content -LiteralPath (Join-Path $package 'MANIFESTO-SHA256.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($manifest.Count -lt 20) { throw 'Pacote incompleto. Extraia todo o ZIP antes de instalar.' }
    foreach ($entry in $manifest) {
        if ([IO.Path]::IsPathRooted($entry.path)) { throw 'Caminho inválido no manifesto.' }
        $file = Full (Join-Path $package $entry.path)
        if (-not (Inside $file $package)) { throw 'Caminho fora do pacote.' }
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw ('Arquivo ausente: ' + $entry.path) }
        if ((FileHash $file) -ne $entry.sha256) { throw ('Arquivo alterado: ' + $entry.path) }
    }
    if ($VerifyOnly) { Write-Output 'Integridade do pacote aprovada.'; exit 0 }
    if (-not [Environment]::Is64BitOperatingSystem) { throw 'É necessário Windows de 64 bits.' }
    $test = -not [string]::IsNullOrWhiteSpace($TestRoot)
    if ($test) {
        $dest = Full $TestRoot
        if (-not (Inside $dest ([IO.Path]::GetTempPath())) -or $dest -notmatch 'QuotaDesk-package-test-') { throw 'Destino de teste inválido.' }
        if (Test-Path -LiteralPath $dest) { throw 'O destino de teste precisa ser uma pasta nova.' }
        $parent = Split-Path -Parent $dest
    } else {
        $parent = Full (Join-Path $env:LOCALAPPDATA 'Programs')
        $dest = Full (Join-Path $parent 'QuotaDesk')
        if (-not (Inside $dest $parent) -or (Split-Path -Leaf $dest) -ne 'QuotaDesk') { throw 'Destino inválido.' }
    }
    New-Item -ItemType Directory -Path $parent -Force | Out-Null
    $stage = Full ($dest + '.novo-' + [guid]::NewGuid().ToString('N'))
    if (-not (Inside $stage $parent)) { throw 'Pasta temporária inválida.' }
    Copy-Item -LiteralPath (Join-Path $package 'app') -Destination $stage -Recurse
    $backup = $null
    try {
        if (Test-Path -LiteralPath $dest) {
            if ($test) { throw 'A pasta de teste já existe.' }
            foreach ($p in @(Get-Process -Name QuotaDesk -ErrorAction SilentlyContinue)) {
                if ($p.Path -eq (Join-Path $dest 'QuotaDesk.exe')) { Stop-Process -Id $p.Id -Force }
            }
            $backup = Full ($dest + '.anterior-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,6))
            if (-not (Inside $backup $parent)) { throw 'Destino do backup inválido.' }
            Move-Item -LiteralPath $dest -Destination $backup
        }
        Move-Item -LiteralPath $stage -Destination $dest
    } catch {
        if ($backup -and (Test-Path -LiteralPath $backup) -and -not (Test-Path -LiteralPath $dest)) {
            Move-Item -LiteralPath $backup -Destination $dest
        }
        throw
    }
    # Prévias dos vídeos do Arsenal ficam ao lado do app (fora da pasta trocada nas atualizações).
    $previasSrc = Join-Path $package 'QuotaDesk-previas'
    if (Test-Path -LiteralPath $previasSrc) {
        $previas = Full (Join-Path $parent 'QuotaDesk-previas')
        if (-not (Inside $previas $parent)) { throw 'Destino das prévias inválido.' }
        New-Item -ItemType Directory -Path $previas -Force | Out-Null
        Copy-Item -Path (Join-Path $previasSrc '*') -Destination $previas -Recurse -Force
        Write-Output ('Prévias dos vídeos em: ' + $previas)
    }
    # Apenas prévia. Nenhum settings.json do Claude é alterado.
    $hooks = [ordered]@{}
    foreach ($name in @('SessionStart','UserPromptSubmit','PreToolUse','PostToolUse','Stop','Notification','SessionEnd','StopFailure')) {
        $hooks[$name] = @(@{ hooks = @(@{ type='http'; url=('http://127.0.0.1:32871/claude/' + $name); timeout=2 }) })
    }
    $recipe = [ordered]@{
        statusLine=@{ type='command'; command=('powershell.exe -NoProfile -ExecutionPolicy Bypass -File "' + (Join-Path $dest 'claude-statusline.ps1') + '"') }
        hooks=$hooks
    }
    $recipe | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $dest 'INTEGRACAO-CLAUDE-PREVIA.json') -Encoding UTF8
    $exe = Join-Path $dest 'QuotaDesk.exe'
    if (-not $test) {
        $shell = New-Object -ComObject WScript.Shell
        $menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'QuotaDesk'
        New-Item -ItemType Directory -Path $menu -Force | Out-Null
        foreach ($folder in @($menu,[Environment]::GetFolderPath('Desktop'))) {
            if ([string]::IsNullOrWhiteSpace($folder)) { continue }
            $link = $shell.CreateShortcut((Join-Path $folder 'QuotaDesk.lnk'))
            $link.TargetPath = $exe
            $link.Arguments = '--open'
            $link.WorkingDirectory = $dest
            $link.IconLocation = "$exe,0"
            $link.Description = 'QuotaDesk - monitor local de cotas'
            $link.Save()
        }
        $run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
        if (-not $backup -and $null -eq (Get-ItemProperty -Path $run -Name 'QuotaDesk' -ErrorAction SilentlyContinue)) {
            New-Item -Path $run -Force | Out-Null
            New-ItemProperty -Path $run -Name 'QuotaDesk' -Value ('"' + $exe + '" --tray') -PropertyType String | Out-Null
        }
        Write-Host 'Instalação concluída. Atalhos criados.' -ForegroundColor Green
        Write-Host 'Para desligar o início automático: engrenagem > Geral.'
        try {
            $started = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine=('"' + $exe + '" --open'); CurrentDirectory=$dest }
            if ($started.ReturnValue -ne 0) { throw 'Usar inicialização alternativa.' }
        } catch {
            Start-Process -FilePath $exe -ArgumentList '--open' -WorkingDirectory $dest -WindowStyle Hidden
        }
    }
    Write-Output ('Instalado em: ' + $dest)
    if ($backup) { Write-Output ('Anterior preservado: ' + $backup) }
    Write-Host 'As contas serão lidas deste computador. Leia o README.md para configurar os provedores.'
} catch {
    Write-Host ('Não foi possível concluir: ' + $_.Exception.Message) -ForegroundColor Red
    exit 1
}
