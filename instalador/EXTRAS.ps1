# Instala, a pedido, os projetos independentes que a Central do QuotaDesk sabe abrir. Nada deles vem neste pacote:
# cada um é baixado da fonte oficial do autor, na hora. Pode ser repetido; o que a pessoa mudou não é alterado.
#   T3 Code  - T3 Tools Inc. (MIT)   https://github.com/pingdotgg/t3code
#   Habblaud - Marcio Junior (MIT)   https://github.com/marmottajr/habblaud
[CmdletBinding()]
param([ValidateSet('t3','habblaud','todos')][string]$Quais = 'todos', [switch]$Simular, [string]$SoPreparar, [switch]$SoAnalisar, [string]$Casa = $env:USERPROFILE)
$ErrorActionPreference = 'Stop'
$HABTAG = 'v1.0.3'; $HABCOMMIT = 'faa1a012b5fbf632c66dc6801c5383e53a542406'
$PATCHSHA = 'DEE01FF92C2DB0B1FFAE06E46D835368B86AB6C7617D46D2AFFB482E64A90D2B'
$env:Path = $env:Path + ";$env:ProgramFiles\Docker\Docker\resources\bin;$env:ProgramFiles\nodejs;$env:ProgramFiles\Git\cmd"
function Diz($t) { Write-Host $t }
function Tem($c) { $g = Get-Command $c -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1; if ($g) { $g.Source } }
function Saida($exe, [string[]]$a) { $old=$ErrorActionPreference; $ErrorActionPreference='SilentlyContinue'; try { $o = & $exe @a 2>$null | Out-String; $script:rc=$LASTEXITCODE; $o.Trim() } finally { $ErrorActionPreference=$old } }
function Roda($exe, [string[]]$a) {
    $old=$ErrorActionPreference; $ErrorActionPreference='Continue'
    try { & $exe @a 2>&1 | ForEach-Object { Write-Host "$_" }; $script:rc=$LASTEXITCODE } finally { $ErrorActionPreference=$old }
    if ($script:rc -ne 0) { throw "$exe $($a -join ' ') falhou (codigo $($script:rc))." }
}
function Instala-Pacote($id) {
    if ($Simular) { Diz "SIMULADO: winget install $id"; return }
    $w = Tem 'winget.exe'
    if (-not $w) { throw 'O winget nao esta disponivel: atualize o "Instalador de Aplicativo" na Microsoft Store.' }
    Diz "Instalando $id pelo winget (pode aparecer o pedido de administrador)..."
    $o = Saida $w @('install','--exact','--id',$id,'--source','winget','--silent','--disable-interactivity','--accept-source-agreements','--accept-package-agreements')
    if ($script:rc -notin 0,3010,-1978335189,-1978334967) { Diz $o; throw "O winget nao instalou $id (codigo $($script:rc))." }
}
function NodeOk { $n = Tem 'node.exe'; if (-not $n) { return $false }; $v = (Saida $n @('--version')).TrimStart('v'); try { [version]$v -ge [version]'22.12.0' } catch { $false } }
function DockerVivo { $d = Tem 'docker.exe'; if (-not $d) { return $false }; $null = Saida $d @('info','--format','{{.ServerVersion}}'); $script:rc -eq 0 }

function T3 {
    if (Test-Path -LiteralPath "$env:LOCALAPPDATA\Programs\t3code\T3 Code (Beta).exe") { Diz 'T3 Code: ja esta instalado, nada foi mudado.'; return }
    Instala-Pacote 'T3Tools.T3Code'
    Diz 'Se o login do Claude reclamar que scripts estao desativados no Windows, use: claude.cmd auth login'
    Diz 'No celular: no T3, em Settings > Sharing & access, use T3 Connect ou Tailscale HTTPS e deixe Network access desligado.'
    Diz 'T3 Code: instalado. Abra o T3, entre nas suas contas e pareie na aba T3 Code da Central.'
}

function Prepara-Habblaud($git, $novo) {
    $patch = Join-Path $PSScriptRoot 'habblaud-quotadesk.patch'
    if (-not (Test-Path -LiteralPath $patch)) { throw 'Falta o arquivo habblaud-quotadesk.patch. Extraia o ZIP inteiro.' }
    $h = [Security.Cryptography.SHA256]::Create(); try { $soma = [BitConverter]::ToString($h.ComputeHash([IO.File]::ReadAllBytes($patch))).Replace('-','') } finally { $h.Dispose() }
    if ($soma -ne $PATCHSHA) { throw 'O arquivo habblaud-quotadesk.patch foi alterado. Nada foi ligado.' }
    Roda $git @('clone','--quiet','-c','advice.detachedHead=false','-c','core.autocrlf=false','--depth','1','--branch',$HABTAG,'https://github.com/marmottajr/habblaud.git',$novo)
    if ((Saida $git @('-C',$novo,'rev-parse','HEAD')) -ne $HABCOMMIT) { throw "O codigo baixado nao e o esperado. Nada foi ligado. Pasta: $novo" }
    if (-not (Test-Path -LiteralPath (Join-Path $novo 'LICENSE'))) { throw 'A licenca do Habblaud nao veio junto. Nada foi ligado.' }
    Roda $git @('-C',$novo,'apply','--whitespace=nowarn',$patch)
    # Antigravity (opcional, so leitura): entra quando as conversas dele existem neste PC.
    $achadas = @()
    $t3 = Join-Path $Casa '.t3\userdata\providers\antigravity'
    $candidatas = @(,@('App','app',(Join-Path $Casa '.gemini\antigravity')))
    if (Test-Path -LiteralPath $t3) { foreach ($p in Get-ChildItem -LiteralPath $t3 -Directory) { $candidatas += ,@('T3','t3',(Join-Path $p.FullName 'antigravity-acp')) } }
    foreach ($c in $candidatas) {
        if (($achadas | ForEach-Object { $_[0] }) -contains $c[0]) { continue }
        if ((Test-Path -LiteralPath (Join-Path $c[2] 'brain') -PathType Container) -and (Test-Path -LiteralPath (Join-Path $c[2] 'conversation_summaries.db') -PathType Leaf)) { $achadas += ,$c }
    }
    if ($achadas.Count) {
        $y = Join-Path $novo 'docker-compose.yml'; $t = [IO.File]::ReadAllText($y); $v = ''
        foreach ($c in $achadas) { foreach ($n in 'brain','conversation_summaries.db') {
            $v += "      - { type: bind, source: '" + ($c[2].Replace('\','/').Replace("'","''").Replace('$','$$') + "/$n") + "', target: /agy/$($c[1])/$n, read_only: true, bind: { create_host_path: false } }`n" } }
        $dirs = ($achadas | ForEach-Object { "$($_[0])=/agy/$($_[1])" }) -join ';'
        $a1 = "      - habblaud-data:/data`n"; $a2 = "    environment:`n"
        if ($t.IndexOf($a1) -lt 0 -or $t.IndexOf($a2) -lt 0) { throw 'O docker-compose.yml do Habblaud nao e o esperado.' }
        $k = $t.IndexOf($a2) + $a2.Length; $t = $t.Insert($k, "      HABBLAUD_AGY_DIRS: `"$dirs`"`n")
        $k = $t.IndexOf($a1) + $a1.Length; $t = $t.Insert($k, $v)
        [IO.File]::WriteAllText($y, $t)
    }
    [IO.File]::WriteAllText((Join-Path $novo '.env'), "HABBLAUD_WORLD=0`nHABBLAUD_BIND=127.0.0.1`n")
}

function Grava-Marca($pasta) { [IO.File]::WriteAllText((Join-Path $pasta '.quotadesk-adaptacao'), "$PATCHSHA $HABCOMMIT`n") }

# O que esta instalado? 'atual', 'oficial' (intacto), 'anterior' (nosso, sem mudanca da pessoa) ou o motivo para nao mexer.
# Tudo e conferido com o Git da propria pasta, num indice temporario: nada dela muda.
function Estado-Habblaud($git, $dest) {
    $nosso = Test-Path -LiteralPath (Join-Path $dest 'client/src/quotadesk')
    $marca = Join-Path $dest '.quotadesk-adaptacao'
    if ($nosso -and (Test-Path -LiteralPath $marca) -and ([IO.File]::ReadAllText($marca).Trim() -eq "$PATCHSHA $HABCOMMIT")) { return @('atual') }
    if (-not $git) { return @('fica', 'falta o Git para conferir o que esta instalado') }
    $sha = Saida $git @('-C',$dest,'rev-parse','HEAD')
    $mudou = @((Saida $git @('-C',$dest,'-c','core.quotepath=false','status','--porcelain','--untracked-files=all','--no-renames')) -split "`r?`n" | Where-Object { $_.Trim() } | ForEach-Object { $_.Trim() -replace '^\S+\s+','' -replace '^"|"$','' })
    if ($script:rc -ne 0) { return @('fica', 'a pasta nao e uma copia que este programa reconheca') }
    $proprios = 'docker-compose.yml','.quotadesk-adaptacao'
    if (-not $nosso) {
        $rastreados = @((Saida $git @('-C',$dest,'status','--porcelain','--untracked-files=no')) -split "`r?`n" | Where-Object { $_.Trim() })
        if ($sha -eq $HABCOMMIT -and -not $rastreados.Count) { return @('oficial') }
        return @('fica', 'outra versao ou mudancas suas')
    }
    $lista = Join-Path $PSScriptRoot 'habblaud-anteriores.json'
    if (-not (Test-Path -LiteralPath $lista)) { return @('fica', 'falta o arquivo habblaud-anteriores.json') }
    foreach ($v in @([IO.File]::ReadAllText($lista) | ConvertFrom-Json | ForEach-Object { $_ })) {
        if ($v.commit -ne $sha) { continue }
        $dif = @(); $meus = @{}
        foreach ($a in $v.arquivos.PSObject.Properties) {
            $meus[$a.Name] = 1; $f = Join-Path $dest $a.Name
            $id = if (Test-Path -LiteralPath $f) { Saida $git @('-C',$dest,'-c','core.autocrlf=false','hash-object','--no-filters','--',$f) } else { '-' }
            if ($id -ne $a.Value) { $dif += $a.Name }
        }
        $fora = @($mudou | Where-Object { -not $meus.ContainsKey($_) -and $_ -notin $proprios })
        if (-not $dif.Count -and -not $fora.Count) { return @('anterior') }
        $ultimo = ($dif + $fora | Select-Object -First 6) -join ', '
    }
    if ($ultimo) { return @('fica', "mudancas suas em: $ultimo") }
    return @('fica', 'versao que este programa nao reconhece')
}

# As opcoes da pessoa continuam. A porta fica so neste PC; o World so e mexido quando nao ha escolha.
function Leva-Config($de, $para) {
    $linhas = @(); $env0 = Join-Path $de '.env'
    if (Test-Path -LiteralPath $env0) { $linhas = @([IO.File]::ReadAllText($env0) -split "`r?`n" | Where-Object { $_ -ne '' -and $_ -notmatch '^\s*HABBLAUD_BIND\s*=' }) }
    if (-not ($linhas -match '^\s*HABBLAUD_WORLD\s*=')) { $linhas += 'HABBLAUD_WORLD=0' }
    $linhas += 'HABBLAUD_BIND=127.0.0.1'
    [IO.File]::WriteAllText((Join-Path $para '.env'), ($linhas -join "`n") + "`n")
}

function PortaLocal($d) { $p = @((Saida $d @('port','habblaud')) -split "`r?`n" | Where-Object { $_.Trim() }); $p.Count -gt 0 -and -not ($p | Where-Object { $_ -notmatch '-> 127\.0\.0\.1:\d+$' }) }

function Sobe-Habblaud($d, $pasta, [string[]]$mais) {
    Push-Location -LiteralPath $pasta
    try { Roda 'npm.cmd' (@('run','docker:up') + $mais) } finally { Pop-Location }
    if (-not (PortaLocal $d)) { $null = Saida $d @('stop','habblaud'); throw 'A porta nao ficou restrita a este PC. Desliguei o Habblaud por seguranca.' }
}

function Habblaud {
    $dest = Join-Path $Casa 'habblaud-docker'
    $troca = $false
    if (Test-Path -LiteralPath $dest) {
        $e = @(Estado-Habblaud (Tem 'git.exe') $dest)
        if ($SoAnalisar) { Diz ("ESTADO: " + ($e -join ' | ')); return }
        if ($e[0] -eq 'atual') { Diz 'Habblaud: ja esta com as adaptacoes mais novas, nada foi mudado.'; return }
        if ($e[0] -eq 'fica') { Diz "Habblaud: nada foi mudado na pasta $dest ($($e[1]))."; Diz 'O que esta instalado continua funcionando. Para atualizar, veja "Habblaud com mudancas suas" em ATUALIZACOES.md.'; return }
        $troca = $true
        if ($e[0] -eq 'oficial') { Diz 'Habblaud: aplicando o visual do QuotaDesk (camera automatica, textos maiores e logos). Seus dados ficam.' }
        else { Diz 'Habblaud: atualizando as adaptacoes do QuotaDesk. Seus dados e as suas opcoes ficam.' }
    } elseif ($SoAnalisar) { Diz 'ESTADO: ausente'; return }
    $d = Tem 'docker.exe'
    if (-not $troca -and $d -and (DockerVivo) -and (Saida $d @('ps','-a','--filter','name=^/habblaud$','--format','{{.Names}}'))) { Diz 'Habblaud: ja existe um container com esse nome, nada foi mudado.'; return }
    if (-not (Tem 'git.exe')) { Instala-Pacote 'Git.Git' }
    if (-not (NodeOk)) { Instala-Pacote 'OpenJS.NodeJS.LTS' }
    if (-not $d) {
        Instala-Pacote 'Docker.DockerDesktop'
        if (-not $Simular) { throw 'Docker Desktop instalado. Reinicie o Windows, abra o Docker, leia e aceite os termos dele e rode EXTRAS.bat de novo.' }
    }
    if ($Simular) { Diz "SIMULADO: Habblaud $HABTAG ($HABCOMMIT) em $dest, porta 127.0.0.1:4747, World desligado"; return }
    if (-not (DockerVivo)) { throw 'O Docker Desktop esta fechado. Abra o Docker, espere ele ligar e rode EXTRAS.bat de novo.' }
    if (-not (NodeOk)) { throw 'O Node 22.12 ou mais novo ainda nao aparece. Feche esta janela e rode EXTRAS.bat de novo.' }
    $git = Tem 'git.exe'; if (-not $git) { throw 'O Git ainda nao aparece. Feche esta janela e rode EXTRAS.bat de novo.' }
    if ($troca -and (Saida $d @('ps','--filter','name=^/habblaud$','--format','{{.Names}}')) -and -not (PortaLocal $d)) { Diz 'Habblaud: o seu esta aberto para outros aparelhos (configuracao sua), nada foi mudado.'; return }
    $carimbo = Get-Date -Format 'yyyyMMdd-HHmmss'
    $novo = "$dest.novo-" + [guid]::NewGuid().ToString('N').Substring(0,8)
    Prepara-Habblaud $git $novo
    Grava-Marca $novo
    Push-Location -LiteralPath $novo
    try {
        Roda 'npm.cmd' @('ci','--no-audit','--no-fund')
        # A versao nova e montada antes, com a antiga ainda no ar.
        if ($troca) { Leva-Config $dest $novo; Roda $d @('build','--tag',"habblaud:cand-$carimbo",'.') }
    } catch { throw "$_ Nada foi trocado. O codigo novo ficou em $novo" } finally { Pop-Location }
    if (-not $troca) {
        Move-Item -LiteralPath $novo -Destination $dest
        try { Sobe-Habblaud $d $dest @() } catch { throw "$_ O codigo ficou em $dest; para repetir, rode 'npm run docker:up' nessa pasta." }
    } else {
        $anterior = "$dest.anterior-$carimbo"
        $imagem = Saida $d @('image','inspect','habblaud:local','--format','{{.Id}}')
        if ($imagem) { Roda $d @('tag','habblaud:local',"habblaud:anterior-$carimbo") }
        Move-Item -LiteralPath $dest -Destination $anterior
        try { Move-Item -LiteralPath $novo -Destination $dest } catch { Move-Item -LiteralPath $anterior -Destination $dest; throw "$_ Nada foi trocado." }
        try {
            Roda $d @('tag',"habblaud:cand-$carimbo",'habblaud:local')
            Sobe-Habblaud $d $dest @('--','--no-build')
            Diz "Habblaud: a pasta de antes ficou em $anterior"
        } catch {
            $erro = "$_"
            try {
                Move-Item -LiteralPath $dest -Destination $novo
                Move-Item -LiteralPath $anterior -Destination $dest
                if ($imagem) { Roda $d @('tag',"habblaud:anterior-$carimbo",'habblaud:local'); Sobe-Habblaud $d $dest @('--','--no-build') } else { Sobe-Habblaud $d $dest @() }
            } catch { throw "$erro ATENCAO: nao consegui voltar sozinho ($_). A versao de antes esta em $dest ou $anterior." }
            throw "$erro Voltei o Habblaud de antes, e ele respondeu."
        }
    }
    Diz 'Habblaud: no ar, so neste PC e com o World desligado. Reabra a Central para o botao aparecer.'
}

if ($SoAnalisar) { Habblaud; exit 0 }
if ($SoPreparar) { Prepara-Habblaud (Tem 'git.exe') $SoPreparar; Diz 'Preparado.'; exit 0 }
$falhou = $false
foreach ($e in @(@('t3','T3 Code'), @('habblaud','Habblaud'))) {
    if ($Quais -notin 'todos', $e[0]) { continue }
    Diz ''; Diz "== $($e[1])"
    try { if ($e[0] -eq 't3') { T3 } else { Habblaud } }
    catch { $falhou = $true; Write-Host ("$($e[1]): " + $_.Exception.Message) -ForegroundColor Yellow; Diz 'O QuotaDesk funciona normalmente sem ele.' }
}
if ($falhou) { exit 2 }
