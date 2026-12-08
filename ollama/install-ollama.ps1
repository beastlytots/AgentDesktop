<#
.SYNOPSIS
  Installs Ollama (if missing), starts it, and downloads models for AgentDesk.

.EXAMPLE
  .\install-ollama.ps1                       # installs Ollama + pulls gemma4
  .\install-ollama.ps1 -Models gemma3:12b,qwen3:8b
  .\install-ollama.ps1 -SkipModels           # only install/start Ollama
#>
param(
    [string[]]$Models = @("gemma4"),
    [switch]$SkipModels
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"   # Invoke-WebRequest is much faster without the progress bar
$OllamaUrl = "http://localhost:11434"

function Test-OllamaRunning {
    try { Invoke-RestMethod "$OllamaUrl/api/version" -TimeoutSec 2 | Out-Null; return $true } catch { return $false }
}

function Find-Ollama {
    $cmd = Get-Command ollama -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($p in @(
        (Join-Path $env:LOCALAPPDATA "Programs\Ollama\ollama.exe"),
        (Join-Path $env:ProgramFiles "Ollama\ollama.exe"))) {
        if (Test-Path $p) { return $p }
    }
    return $null
}

# 1. Install -------------------------------------------------------------------
$exe = Find-Ollama
if ($exe) {
    Write-Host "Ollama is already installed: $exe" -ForegroundColor Green
} else {
    Write-Host "Ollama is not installed. Installing..." -ForegroundColor Cyan
    if (Get-Command winget -ErrorAction SilentlyContinue) {
        winget install --id Ollama.Ollama -e
    } else {
        $installer = Join-Path $env:TEMP "OllamaSetup.exe"
        Write-Host "Downloading the official installer (about 1 GB) from ollama.com..."
        Invoke-WebRequest "https://ollama.com/download/OllamaSetup.exe" -OutFile $installer -UseBasicParsing
        Write-Host "Running the installer - follow its window."
        Start-Process $installer -Wait
    }
    $exe = Find-Ollama
    if (-not $exe) {
        throw "Ollama still wasn't found. Install it from https://ollama.com/download, then run this script again."
    }
    Write-Host "Installed: $exe" -ForegroundColor Green
}

# 2. Start ---------------------------------------------------------------------
if (-not (Test-OllamaRunning)) {
    Write-Host "Starting Ollama..."
    Start-Process $exe -ArgumentList "serve" -WindowStyle Hidden
    for ($i = 0; $i -lt 40 -and -not (Test-OllamaRunning); $i++) { Start-Sleep -Milliseconds 500 }
    if (-not (Test-OllamaRunning)) { throw "Ollama didn't start. Try running 'ollama serve' in a terminal to see why." }
}
$version = (Invoke-RestMethod "$OllamaUrl/api/version").version
Write-Host "Ollama $version is running at $OllamaUrl" -ForegroundColor Green

# 3. Models --------------------------------------------------------------------
if (-not $SkipModels) {
    foreach ($m in $Models) {
        Write-Host "`nDownloading model '$m' (can take a while)..." -ForegroundColor Cyan
        & $exe pull $m
        if ($LASTEXITCODE -ne 0) { Write-Warning "Could not pull '$m'. Check the name at https://ollama.com/library" }
    }
}

Write-Host "`nInstalled models:" -ForegroundColor Cyan
& $exe list
Write-Host "`nDone. In AgentDesk: Settings > Ollama > press 'Use' next to a model, then 'Save & reconnect'." -ForegroundColor Green
