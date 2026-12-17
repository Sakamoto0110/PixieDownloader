<#
  Monta os pacotes de release do PixieDownloader — exatamente o que o workflow do GitHub publica.

    powershell -NoProfile -ExecutionPolicy Bypass -File scripts/release.ps1            # o instalador e os dois .zip
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts/release.ps1 -Flavor portable
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts/release.ps1 -Version 1.4.0   # confere com o <Version> do .csproj

  Sai em bin/release/:
    PixieDownloader-vX.Y.Z-win-x64-setup.exe      instalador por usuário (installer/PixieDownloader.iss), com o .exe do portátil
    PixieDownloader-vX.Y.Z-win-x64.zip            .exe pequeno, precisa do .NET 10 Desktop Runtime instalado
    PixieDownloader-vX.Y.Z-win-x64-portable.zip   .exe com o .NET dentro, roda em Windows pelado
    PixieDownloader.Sdk.A.B.C.nupkg               o SDK pra escrever plugins (versão própria = apiVersion, não a do app)
    SHA256SUMS.txt                                hash de todos (formato do sha256sum)
    RELEASE_NOTES.md                              tabela dos assets, usada pelo workflow no corpo da release

  Cada .zip abre numa pasta PixieDownloader\ com o .exe, LICENSE e LEIA-ME.txt — e só. yt-dlp e ffmpeg não
  vão no pacote de propósito (o app baixa os dois sozinho na primeira abertura, direto das fontes originais;
  assim a release não redistribui o binário GPL do ffmpeg). Nada de cache/, logs/, settings ou staging vai
  junto: a pasta é montada do zero a partir do publish. Roda no Windows PowerShell 5.1 e no pwsh 7.

  O instalador precisa do Inno Setup 6 (já vem no runner do GitHub; numa máquina: winget install JRSoftware.InnoSetup);
  sem ele, -SkipInstaller. O auto updater não olha pro Setup: instalado, o app se atualiza pelo zip portátil.

  Plugins NÃO saem daqui: cada um tem release própria (tag <id>-vX.Y.Z → scripts/release-plugin.ps1 → a
  release fixa `plugins` do GitHub, de onde a aba Plugins do app lê o catálogo). O app só tem release quando
  o app muda.
#>
[CmdletBinding()]
param(
    # Versão esperada (a do tag). Quando informada, precisa bater com o <Version> do .csproj.
    [string]$Version,
    [ValidateSet('all', 'normal', 'portable')]
    [string]$Flavor = 'all',
    [switch]$SkipTests,
    # Sem o Setup.exe (máquina sem Inno Setup). O workflow nunca usa: sem instalador, a release falha.
    [switch]$SkipInstaller,
    [string]$OutDir
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repo    = Split-Path -Parent $PSScriptRoot
$csproj  = Join-Path $repo 'src\PixieDownloader\PixieDownloader.csproj'
$sdkProj = Join-Path $repo 'src\PixieDownloader.Sdk\PixieDownloader.Sdk.csproj'
$sln     = Join-Path $repo 'PixieDownloader.slnx'
$license = Join-Path $repo 'LICENSE'
$iss     = Join-Path $repo 'installer\PixieDownloader.iss'
$icon    = Join-Path $repo 'src\PixieDownloader\Assets\logo.ico'
if (-not $OutDir) { $OutDir = Join-Path $repo 'bin\release' }

function Step([string]$text) { Write-Host "== $text ==" -ForegroundColor Cyan }
function Write-Utf8([string]$path, [string]$text, [bool]$bom = $false) { [System.IO.File]::WriteAllText($path, $text, (New-Object System.Text.UTF8Encoding $bom)) }
function Run([string]$description, [scriptblock]$command) {
    & $command
    if ($LASTEXITCODE -ne 0) { throw "$description falhou (exit $LASTEXITCODE)" }
}

# O ISCC.exe do Inno Setup 6: no PATH (runner) ou onde o instalador dele põe (todos os usuários / só este).
function Find-InnoCompiler {
    $inPath = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue
    if ($inPath) { return $inPath.Source }
    foreach ($base in ${env:ProgramFiles(x86)}, $env:ProgramFiles, (Join-Path $env:LOCALAPPDATA 'Programs')) {
        if ($base) {
            $candidate = Join-Path $base 'Inno Setup 6\ISCC.exe'
            if (Test-Path $candidate) { return $candidate }
        }
    }
    return $null
}

# A imagem de 256 px do logo.ico (um PNG inteiro dentro do .ico), pro canto do instalador: sem um logo.png a mais no repo.
function Export-IconPng([string]$ico, [string]$png) {
    $bytes = [System.IO.File]::ReadAllBytes($ico)
    for ($i = 0; $i -lt [BitConverter]::ToUInt16($bytes, 4); $i++) {
        $entry = 6 + 16 * $i
        if ($bytes[$entry] -eq 0) {   # largura 0 = 256
            $image = New-Object byte[] ([BitConverter]::ToInt32($bytes, $entry + 8))
            [Array]::Copy($bytes, [BitConverter]::ToInt32($bytes, $entry + 12), $image, 0, $image.Length)
            [System.IO.File]::WriteAllBytes($png, $image)
            return
        }
    }
    throw "$ico não tem uma imagem de 256 px"
}

# ───── Versão: única fonte é o <Version> do .csproj; o tag só confirma ─────
$csprojVersion = (Select-String -Path $csproj -Pattern '<Version>([^<]+)</Version>').Matches[0].Groups[1].Value.Trim()
if (-not $csprojVersion) { throw "Não achei <Version> em $csproj" }
if ($Version -and ($Version -ne $csprojVersion)) {
    throw "Versão pedida ($Version) não bate com o <Version> do .csproj ($csprojVersion). Ajuste o .csproj antes de taggear."
}
$Version = $csprojVersion
# O SDK tem versão própria (o apiVersion do contrato de plugin), lida do mesmo jeito.
$sdkVersion = (Select-String -Path $sdkProj -Pattern '<Version>([^<]+)</Version>').Matches[0].Groups[1].Value.Trim()
if (-not $sdkVersion) { throw "Não achei <Version> em $sdkProj" }
Write-Host "PixieDownloader $Version (Sdk $sdkVersion)"

$flavors = @()
if ($Flavor -in 'all', 'normal')   { $flavors += @{ Name = 'normal';   Profile = 'FrameworkDependent'; PublishDir = 'framework-dependent'; Suffix = '' } }
if ($Flavor -in 'all', 'portable') { $flavors += @{ Name = 'portable'; Profile = 'SelfContained';      PublishDir = 'self-contained';      Suffix = '-portable' } }

# Antes do build, pra não descobrir no fim que falta o compilador do instalador.
$makeInstaller = ($Flavor -in 'all', 'portable') -and -not $SkipInstaller
if ($makeInstaller) {
    $iscc = Find-InnoCompiler
    if (-not $iscc) { throw 'Não achei o Inno Setup 6 (ISCC.exe). Instale com: winget install JRSoftware.InnoSetup — ou rode com -SkipInstaller.' }
}

# ───── 1. restore / build / test ─────
Step '1/4 restore + build (Release)'
Run 'dotnet restore' { dotnet restore $sln --nologo -v q }
Run 'dotnet build'   { dotnet build $sln -c Release --no-restore --nologo -v q }
if ($SkipTests) { Write-Host 'testes pulados (-SkipTests)' }
else {
    Step '1/4 testes'
    # Todos os projetos de teste da solução, plugins inclusive. O logger é pra uma falha no runner dizer qual asserção
    # quebrou, não só qual teste (a 1.10.0 caiu num teste da Library e o log não tinha a mensagem); o release-plugin.ps1 já fazia assim.
    Run 'dotnet test' { dotnet test $sln -c Release --no-build --nologo -v q --logger 'console;verbosity=normal' }
}

# ───── 2. publish (um .exe por sabor, via os profiles versionados do projeto) ─────
Step '2/4 publish'
foreach ($f in $flavors) {
    Run "publish $($f.Name)" { dotnet publish $csproj -c Release "-p:PublishProfile=$($f.Profile)" --nologo -v q }
    $f.Exe = Join-Path $repo "src\PixieDownloader\bin\publish\$($f.PublishDir)\PixieDownloader.exe"
    if (-not (Test-Path $f.Exe)) { throw "publish $($f.Name) não produziu $($f.Exe)" }
    $exeVersion = (Get-Item $f.Exe).VersionInfo.ProductVersion -replace '\+.*$', ''
    if ($exeVersion -ne $Version) { throw "O .exe publicado diz $exeVersion, esperado $Version" }
    Write-Host ("  {0,-8} {1,6:N1} MB  {2}" -f $f.Name, ((Get-Item $f.Exe).Length / 1MB), $f.Exe)
}

# ───── 3. montar pastas e zipar ─────
Step '3/4 pacotes'
New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path   # o ISCC resolve caminho relativo a partir do .iss, não daqui
$sums = @()
$notes = @("## Assets", "", "| Arquivo | O que é | SHA256 |", "|---|---|---|")
$setupNote = $null
# Um Setup de outra versão (ou de antes de um -SkipInstaller) não pode sobrar aqui: o workflow publica *.exe.
Remove-Item (Join-Path $OutDir 'PixieDownloader-v*-setup.exe') -Force -ErrorAction SilentlyContinue
foreach ($f in $flavors) {
    $zipName = "PixieDownloader-v$Version-win-x64$($f.Suffix).zip"
    $zipPath = Join-Path $OutDir $zipName
    $stage   = Join-Path $OutDir "stage-$($f.Name)"
    $pkg     = Join-Path $stage 'PixieDownloader'
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    New-Item -ItemType Directory -Force $pkg | Out-Null

    Copy-Item $f.Exe   (Join-Path $pkg 'PixieDownloader.exe')
    Copy-Item $license (Join-Path $pkg 'LICENSE')

    $runtimeLine = if ($f.Name -eq 'portable') { 'Não precisa instalar nada: o .NET vai dentro do .exe.' }
                   else { 'Precisa do .NET 10 Desktop Runtime instalado: https://dotnet.microsoft.com/download/dotnet/10.0' }
    # Com BOM: é um .txt pra abrir no Notepad/PowerShell, que sem BOM leem como ANSI e mostram os acentos quebrados.
    Write-Utf8 (Join-Path $pkg 'LEIA-ME.txt') -bom $true -text (@(
        "PixieDownloader v$Version (win-x64$($f.Suffix))"
        "https://github.com/Sakamoto0110/PixieDownloader"
        ""
        "Abra PixieDownloader.exe (se veio do .zip, extraia esta pasta antes, onde quiser)."
        $runtimeLine
        ""
        "Na primeira abertura o app baixa sozinho o yt-dlp e o ffmpeg (~100 MB, precisa de internet) para a pasta tools\,"
        "e depois mantém o yt-dlp atualizado por conta própria (Verificar atualização)."
        ""
        "Em uso, o app cria ao lado do .exe: settings.json, tools\, cache\, logs\, plugins\, data\, .~downloads\ e pending-downloads.txt."
        ""
        "Plugins: a aba Plugins lista os oficiais (release 'plugins' no GitHub, com versão própria cada um) e instala"
        "com um clique (precisa de internet). Ou extraia o zip de um plugin (PixieDownloader-plugin-<id>-vX.Y.Z.zip,"
        "na release 'plugins') dentro de plugins\ e reabra o app; a aba liga, desliga e desinstala cada um."
    ) -join "`r`n")

    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

    # O instalador leva a mesma pasta do zip portátil, arquivo por arquivo.
    if ($makeInstaller -and $f.Name -eq 'portable') {
        $setupName = "PixieDownloader-v$Version-win-x64-setup.exe"
        $setupPath = Join-Path $OutDir $setupName
        $logoPng   = Join-Path $stage 'logo.png'
        Export-IconPng $icon $logoPng
        Run 'Inno Setup' { & $iscc /Q "/DAppVersion=$Version" "/DSourceDir=$pkg" "/DOutputDir=$OutDir" "/DLogo=$logoPng" $iss }
        if (-not (Test-Path $setupPath)) { throw "o Inno Setup não produziu $setupPath" }
        $setupHash = (Get-FileHash $setupPath -Algorithm SHA256).Hash.ToLowerInvariant()
        $sums += "$setupHash  $setupName"
        $setupNote = "| ``$setupName`` | **Instalador** (recomendado): só pra você, sem administrador, com atalho no Menu Iniciar; não precisa de mais nada | ``$setupHash`` |"
        Write-Host ("  {0,-45} {1,6:N1} MB  {2}" -f $setupName, ((Get-Item $setupPath).Length / 1MB), $setupHash)
    }
    Remove-Item $stage -Recurse -Force

    $hash = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $sums += "$hash  $zipName"
    $what = if ($f.Name -eq 'portable') { 'Portable: .NET 10 embutido, roda em Windows pelado' } else { 'Precisa do .NET 10 Desktop Runtime instalado' }
    $notes += "| ``$zipName`` | $what | ``$hash`` |"
    Write-Host ("  {0,-45} {1,6:N1} MB  {2}" -f $zipName, ((Get-Item $zipPath).Length / 1MB), $hash)
}

if ($setupNote) { $notes = $notes[0..3] + $setupNote + $notes[4..($notes.Count - 1)] }   # a primeira linha da tabela

# O SDK de plugins: um .nupkg só (contrato + YtDlpCore dentro), empacotado do build Release do passo 1 —
# --no-build pra ser exatamente o que foi testado. O host leva a mesma assembly dentro do .exe; o pacote é a
# superfície de compile-time de quem escreve plugin fora do repo (docs/ROADMAP.md, "Distribuição").
$nupkgName = "PixieDownloader.Sdk.$sdkVersion.nupkg"
$nupkgPath = Join-Path $OutDir $nupkgName
if (Test-Path $nupkgPath) { Remove-Item $nupkgPath -Force }
Run 'dotnet pack Sdk' { dotnet pack $sdkProj -c Release --no-build --nologo -v q -o $OutDir }
if (-not (Test-Path $nupkgPath)) { throw "dotnet pack não produziu $nupkgPath" }
$hash = (Get-FileHash $nupkgPath -Algorithm SHA256).Hash.ToLowerInvariant()
$sums += "$hash  $nupkgName"
$notes += "| ``$nupkgName`` | SDK pra escrever plugins (``PackageReference``), não é pra usuário final | ``$hash`` |"
Write-Host ("  {0,-45} {1,6:N1} MB  {2}" -f $nupkgName, ((Get-Item $nupkgPath).Length / 1MB), $hash)

# ───── 4. SHA256SUMS + notas (bloco da versão no CHANGELOG.md, se houver, seguido da tabela de assets) ─────
Step '4/4 SHA256SUMS.txt + RELEASE_NOTES.md'
Write-Utf8 (Join-Path $OutDir 'SHA256SUMS.txt') (($sums -join "`n") + "`n")
$notes += ""
if ($setupNote) {
    $notes += "O Windows pode mostrar **`"O Windows protegeu o computador`"** ao abrir, porque o app ainda não tem assinatura digital: clique em **Mais informações** › **Executar assim mesmo**. O ``SHA256SUMS.txt`` confere se o arquivo é o que saiu daqui."
    $notes += ""
}
$notes += "O instalador e os dois .zip trazem só o app: na primeira abertura ele baixa o yt-dlp e o ffmpeg sozinho (precisa de internet). Plugin é opcional e tem release própria — instale pela aba Plugins do app, ou pegue o zip na release [plugins](https://github.com/Sakamoto0110/PixieDownloader/releases/tag/plugins) e extraia em ``plugins\`` ao lado do .exe. O .nupkg é o SDK pra escrever plugins (versão própria, o apiVersion). Confira os hashes com ``SHA256SUMS.txt``."

$changelog = @()
$changelogPath = Join-Path $repo 'CHANGELOG.md'
if (Test-Path $changelogPath) {
    $inSection = $false
    foreach ($line in Get-Content $changelogPath -Encoding UTF8) {
        if ($line -match '^## \[') { $inSection = ($line -match ("^## \[" + [regex]::Escape($Version) + "\]")); continue }
        if ($inSection) { $changelog += $line }
    }
    if ($changelog.Count -eq 0) { Write-Host "  (CHANGELOG.md não tem um bloco ## [$Version] — notas só com a tabela de assets)" }
}
Write-Utf8 (Join-Path $OutDir 'RELEASE_NOTES.md') ((($changelog + $notes) -join "`n").Trim() + "`n")
Write-Host "pronto: $OutDir"
