#Requires -Version 5.1
<#
  RAG.Knowledge.AI — Windows bootstrap. Run Admin PowerShell:
      Set-ExecutionPolicy Bypass -Scope Process -Force; .\setup.ps1
#>
param([switch]$SkipDocker, [switch]$SkipDotnet, [switch]$NoStart)
$ErrorActionPreference = "Stop"
$ProjectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $ProjectRoot

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) { throw "Run Administrator PowerShell." }

# WSL2 + Docker (Admin)
dism.exe /online /enable-feature /featurename:Microsoft-Windows-Subsystem-Linux /all /norestart | Out-Null
dism.exe /online /enable-feature /featurename:VirtualMachinePlatform /all /norestart | Out-Null
wsl --set-default-version 2 2>$null

# .NET 10 SDK
if (-not $SkipDotnet -and -not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    if (Get-Command winget -ErrorAction SilentlyContinue) {
        winget install --id Microsoft.DotNet.SDK.10 -e --accept-package-agreements --accept-source-agreements --silent
    }
}
dotnet --version

# opencode.exe
# Install OpenCode CLI, then `opencode auth login`. Path auto: %APPDATA%\npm\node_modules\@opencode\cli\bin\opencode.exe or PATH; set OpenCode__CliPath / OPENCODE_CLI_PATH.
if (-not (Get-Command opencode -ErrorAction SilentlyContinue)) {
    Write-Host "opencode.exe not found. Install OpenCode CLI and run `opencode auth login`, or set OPENCODE_CLI_PATH."
}

# Docker Desktop + Qdrant
if (-not $SkipDocker -and (Get-Command docker -ErrorAction SilentlyContinue)) {
    docker volume create qdrant_storage | Out-Null
    $existing = (docker ps -a --filter name=qdrant --format "{{.Names}}" 2>$null)
    if ($existing -match "qdrant") { docker start qdrant | Out-Null }
    # Local development only: bind Qdrant to loopback so the vector store is not network-exposed.
    else { docker run -d --name qdrant -p 127.0.0.1:6333:6333 -v qdrant_storage:/qdrant/storage qdrant/qdrant | Out-Null }
}

dotnet restore RAG.Knowledge.AI.slnx
dotnet build   RAG.Knowledge.AI.slnx -c Release --no-restore

if (-not $NoStart) { dotnet run --project RAG.Knowledge.AI.csproj --no-build --urls http://localhost:5085 }
