<#
.SYNOPSIS
    Gera o executável do portal (AI Integrator) e cria um atalho na área de trabalho.

.DESCRIPTION
    Publica o portal em .\publish, dentro do repositório. Assim o executável usa o mesmo data\ e runs\ da raiz
    (projetos, chaves e chats) que o "dotnet run".

    Pare o portal antes de publicar de novo: o Windows não deixa sobrescrever um .exe em execução.

.PARAMETER SelfContained
    Inclui o runtime do .NET no pacote (~100 MB), para rodar numa máquina sem o .NET 10 instalado.

.PARAMETER SemAtalho
    Não cria o atalho na área de trabalho.

.EXAMPLE
    .\publicar.ps1
    .\publicar.ps1 -SelfContained
#>
param(
    [switch]$SelfContained,
    [switch]$SemAtalho
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$saida = Join-Path $PSScriptRoot "publish"
$exe = Join-Path $saida "AiIntegrator.Web.exe"

if (Get-Process -Name "AiIntegrator.Web" -ErrorAction SilentlyContinue) {
    throw "O portal está rodando. Feche a janela dele (ou Ctrl+C) e rode o script de novo."
}

Write-Host "Publicando em $saida ..." -ForegroundColor Cyan
dotnet publish src/AiIntegrator.Web -c Release -r win-x64 --self-contained:$($SelfContained.IsPresent) -o $saida
if ($LASTEXITCODE -ne 0) { throw "Falha no dotnet publish." }

if (-not $SemAtalho) {
    $atalho = Join-Path ([Environment]::GetFolderPath("Desktop")) "AI Integrator.lnk"
    $shell = New-Object -ComObject WScript.Shell
    $lnk = $shell.CreateShortcut($atalho)
    $lnk.TargetPath = $exe
    $lnk.WorkingDirectory = $saida
    $lnk.Description = "AI Integrator: chat com Claude Code e outras IAs"
    $lnk.Save()
    Write-Host "Atalho criado: $atalho" -ForegroundColor Green
}

Write-Host "Pronto. Executável: $exe" -ForegroundColor Green
Write-Host "Ao abrir, o portal sobe em http://localhost:5199 e o navegador abre sozinho. Fechar a janela do console encerra o portal."
