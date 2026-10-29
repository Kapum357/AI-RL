# =====================================================================================================
# SCRIPT DE ENTRENAMIENTO NOCTURNO AUTONOMO — FI & JACKPOT (AgentsPoker SDK v0.3.0)
#
# Disenado para ejecutarse en computadores de la universidad (Windows, sin permisos de administrador).
# - Instala .NET 9 SDK y MinGit portable en AppData si no existen.
# - Evita la suspension o bloqueo del equipo durante la ejecucion.
# - Solicita tu token de GitHub de forma oculta en memoria (nunca se escribe en disco).
# - Ejecuta la co-evolucion en ciclos con checkpoints y push automatico a la rama mejoras-fi.
#
# Uso directo en PowerShell:
#   .\entrenar-auto.ps1
#   .\entrenar-auto.ps1 -Horas 10
# =====================================================================================================

[CmdletBinding()]
param(
    [double]$Horas = 0,
    [string]$Rama = "mejoras-fi",
    [string]$RepoUrl = "https://github.com/Kapum357/AI-RL.git"
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

Write-Host "=================================================================" -ForegroundColor Cyan
Write-Host "  ENTRENAMIENTO AUTONOMO NOCTURNO — AGENTES POKER (FI & JACKPOT)" -ForegroundColor Cyan
Write-Host "=================================================================" -ForegroundColor Cyan
Write-Host ""

# 1. Solicitar Horas si no se especifico por parametro
if ($Horas -le 0) {
    $horasInput = Read-Host "Ingresa la duracion del entrenamiento en horas [por defecto: 8]"
    if ([string]::IsNullOrWhiteSpace($horasInput) -or -not [double]::TryParse($horasInput, [ref]$Horas)) {
        $Horas = 8.0
    }
}
Write-Host "Duracion configurada: $Horas horas" -ForegroundColor Green

# 2. Solicitar Token de GitHub de forma segura (pantalla oculta)
Write-Host ""
Write-Host "Introduce tu GitHub Personal Access Token (PAT):" -ForegroundColor Yellow
Write-Host "(Se mantendra unicamente en memoria RAM durante la sesion. Nunca se guarda en disco)." -ForegroundColor DarkGray
$secToken = Read-Host -AsSecureString "Token PAT"

if (-not $secToken) {
    Write-Host "[Error] Se requiere un token de GitHub para clonar/pushear el repo privado." -ForegroundColor Red
    exit 1
}

$bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($secToken)
$Token = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr)
[System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
$secToken = $null

$pair = "x-access-token:$Token"
$b64Auth = [Convert]::ToBase64String([System.Text.Encoding]::ASCII.GetBytes($pair))

# 3. Evitar suspension del equipo (Windows API)
try {
    Add-Type -TypeDefinition @"
    using System;
    using System.Runtime.InteropServices;
    public class WinPowerKeepAlive {
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern uint SetThreadExecutionState(uint esFlags);
    }
"@
    # ES_CONTINUOUS (0x80000000) | ES_SYSTEM_REQUIRED (0x00000001) | ES_AWAYMODE_REQUIRED (0x00000040)
    [WinPowerKeepAlive]::SetThreadExecutionState(0x80000000 -bor 0x00000001 -bor 0x00000040) | Out-Null
    Write-Host "[Energia] Modo suspension desactivado para este proceso." -ForegroundColor Green
} catch {
    Write-Host "[Aviso] No se pudo invocar SetThreadExecutionState; continuando normalmente." -ForegroundColor DarkGray
}

# 4. Verificar o instalar Git portable si falta
$gitCmd = Get-Command "git" -ErrorAction SilentlyContinue
if (-not $gitCmd) {
    $mingitDir = Join-Path $env:LOCALAPPDATA "mingit"
    $mingitExe = Join-Path $mingitDir "cmd\git.exe"
    if (-not (Test-Path $mingitExe)) {
        Write-Host "[Dependencias] Descargando MinGit portable en AppData..." -ForegroundColor Yellow
        $zipMinGit = Join-Path $env:TEMP "mingit.zip"
        $urlMinGit = "https://github.com/git-for-windows/git/releases/download/v2.48.1.windows.1/MinGit-2.48.1-64-bit.zip"
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $urlMinGit -OutFile $zipMinGit -UseBasicParsing
        Expand-Archive -Path $zipMinGit -DestinationPath $mingitDir -Force
        Remove-Item $zipMinGit -Force
    }
    $env:PATH = "$mingitDir\cmd;$env:PATH"
    Write-Host "[Dependencias] MinGit listo en $mingitDir" -ForegroundColor Green
} else {
    Write-Host "[Dependencias] Git detectado en el sistema." -ForegroundColor Green
}

# 5. Verificar o instalar .NET 9 SDK (user-level sin admin)
$hasDotNet9 = $false
try {
    $sdks = dotnet --list-sdks 2>$null
    if ($sdks -match "(^|\n)(9\.|10\.)") {
        $hasDotNet9 = $true
    }
} catch { }

if (-not $hasDotNet9) {
    $localDotnet = Join-Path $env:LOCALAPPDATA "dotnet"
    $localDotnetExe = Join-Path $localDotnet "dotnet.exe"
    if (Test-Path $localDotnetExe) {
        $env:DOTNET_ROOT = $localDotnet
        $env:PATH = "$localDotnet;$env:PATH"
    } else {
        Write-Host "[Dependencias] Instalando .NET 9 SDK (nivel usuario en AppData)..." -ForegroundColor Yellow
        $scriptInstall = Join-Path $env:TEMP "dotnet-install.ps1"
        Invoke-WebRequest -Uri "https://dot.net/v1/dotnet-install.ps1" -OutFile $scriptInstall -UseBasicParsing
        & powershell -NoProfile -ExecutionPolicy Bypass -File $scriptInstall -Channel 9.0 -InstallDir $localDotnet
        Remove-Item $scriptInstall -Force
        $env:DOTNET_ROOT = $localDotnet
        $env:PATH = "$localDotnet;$env:PATH"
    }
    Write-Host "[Dependencias] .NET 9 SDK configurado en $localDotnet" -ForegroundColor Green
} else {
    Write-Host "[Dependencias] .NET 9/10 SDK detectado en el sistema." -ForegroundColor Green
}

# 6. Ubicar o clonar el repositorio
$repoDir = $null
$posibleRaiz = $PSScriptRoot
if (Test-Path (Join-Path $posibleRaiz "FI\Agents\FI.cs")) {
    $repoDir = $posibleRaiz
} elseif (Test-Path (Join-Path $posibleRaiz "..\Agents\FI.cs")) {
    $repoDir = (Resolve-Path (Join-Path $posibleRaiz "..")).Path
    if (Test-Path (Join-Path $repoDir "..\FI\Agents\FI.cs")) {
        $repoDir = (Resolve-Path (Join-Path $repoDir "..")).Path
    }
}

if (-not $repoDir) {
    $repoDir = Join-Path $env:LOCALAPPDATA "FI-Entrenamiento"
    if (-not (Test-Path (Join-Path $repoDir ".git"))) {
        Write-Host "[Git] Clonando repositorio en $repoDir..." -ForegroundColor Yellow
        git -c http.extraHeader="AUTHORIZATION: basic $b64Auth" clone --branch $Rama $RepoUrl $repoDir
    }
}

Set-Location $repoDir
$fiDir = Join-Path $repoDir "FI"
if (-not (Test-Path $fiDir)) { $fiDir = $repoDir }

Write-Host "[Workspace] Directorio activo: $repoDir" -ForegroundColor Green

# 7. Configurar branch
try {
    git -c http.extraHeader="AUTHORIZATION: basic $b64Auth" fetch origin $Rama 2>$null
    git checkout $Rama 2>$null
    git -c http.extraHeader="AUTHORIZATION: basic $b64Auth" pull --rebase origin $Rama 2>$null
    Write-Host "[Git] Sincronizado sobre rama '$Rama'." -ForegroundColor Green
} catch {
    Write-Host "[Aviso] Rama '$Rama' inicializada localmente." -ForegroundColor DarkGray
}

# 8. Compilacion previa de verificacion
Write-Host ""
Write-Host "[Compilacion] Compilando solucion AgentsPoker.Sdk.sln..." -ForegroundColor Yellow
dotnet build "$fiDir\AgentsPoker.Sdk.sln" -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) {
    Write-Host "[Error] La solucion no compilo correctamente." -ForegroundColor Red
    exit 1
}
Write-Host "[Compilacion] OK!" -ForegroundColor Green

# 9. Bucle de entrenamiento por ciclos con checkpoints y push a GitHub
$tiempoInicio = [System.Diagnostics.Stopwatch]::StartNew()
$minutosTotalesMeta = $Horas * 60.0
$minutosPorCiclo = 60.0 # Guardar y pushear cada 60 minutos
$ciclo = 0

Write-Host ""
Write-Host ">>> ARRANCANDO BUCLE DE ENTRENAMIENTO ($Horas horas) <<<" -ForegroundColor Cyan
Write-Host ""

try {
    while ($tiempoInicio.Elapsed.TotalMinutes -lt $minutosTotalesMeta) {
        $ciclo++
        $minutosRestantes = $minutosTotalesMeta - $tiempoInicio.Elapsed.TotalMinutes
        $minutosEsteCiclo = [Math.Min]($minutosPorCiclo, $minutosRestantes)
        if ($minutosEsteCiclo -le 0.5) { break }

        Write-Host "--- Ciclo $ciclo: $minutosEsteCiclo min (Restante total: $([Math]::Round($minutosRestantes / 60.0, 1)) h) ---" -ForegroundColor Yellow

        # Ejecutar auto-entrenamiento
        dotnet run -c Release --project "$fiDir\Entrenamiento" -- --auto --minutos $minutosEsteCiclo --checkpoint-min 60 --reanudar

        # Validacion del SDK (reglas del torneo)
        Write-Host "[Validacion] Verificando reglas del torneo con AgentsPoker.Sim..." -ForegroundColor DarkGray
        dotnet run -c Release --project "$fiDir\tools\AgentsPoker.Sim" -- check "$fiDir\Agents\FI.cs" "$fiDir\Agents\jackpot.cs"
        if ($LASTEXITCODE -eq 0) {
            Write-Host "[Validacion] OK. Realizando commit y push de checkpoint..." -ForegroundColor Green

            # Commit y Push
            git add "$fiDir\Agents\FI.cs" "$fiDir\Agents\jackpot.cs" "$fiDir\entrenamiento-auto"
            $diffCheck = git status --porcelain
            if (-not [string]::IsNullOrWhiteSpace($diffCheck)) {
                $mensajeCommit = "Auto-train checkpoint ciclo $ciclo ($([Math]::Round($tiempoInicio.Elapsed.TotalHours, 1))h / $Horas h)"
                git commit -m $mensajeCommit
                git -c http.extraHeader="AUTHORIZATION: basic $b64Auth" push origin $Rama
                Write-Host "[Push] Avance enviado a GitHub en rama '$Rama' con exito." -ForegroundColor Green
            } else {
                Write-Host "[Push] Sin cambios pendientes para este ciclo." -ForegroundColor DarkGray
            }
        } else {
            Write-Host "[Aviso] Fallo check de reglas; no se realizo push de este ciclo." -ForegroundColor Red
        }

        Write-Host ""
    }
} finally {
    # 10. Torneo final de evaluacion y reporte
    Write-Host ""
    Write-Host "=== FINALIZACION DE JORNADA ===" -ForegroundColor Cyan
    try {
        Write-Host "[Bench] Ejecutando torneo de verificacion rapido..." -ForegroundColor Yellow
        dotnet run -c Release --project "$fiDir\tools\AgentsPoker.Sim" -- tournament --matches 100 --tables 5
    } catch { }

    # Push final si quedaron cambios
    try {
        git add "$fiDir\Agents\FI.cs" "$fiDir\Agents\jackpot.cs" "$fiDir\entrenamiento-auto"
        $diffCheck = git status --porcelain
        if (-not [string]::IsNullOrWhiteSpace($diffCheck)) {
            $mensajeCommit = "Auto-train FINAL: $([Math]::Round($tiempoInicio.Elapsed.TotalHours, 1))h completadas"
            git commit -m $mensajeCommit
            git -c http.extraHeader="AUTHORIZATION: basic $b64Auth" push origin $Rama
            Write-Host "[Push] Commit final enviado exitosamente a '$Rama'." -ForegroundColor Green
        }
    } catch { }

    # Limpieza estricta de credenciales en memoria
    $Token = $null
    $b64Auth = $null
    [System.GC]::Collect()

    # Restaurar estado de energia
    try {
        [WinPowerKeepAlive]::SetThreadExecutionState(0x80000000) | Out-Null
    } catch { }

    Write-Host ""
    Write-Host "Jornada completada con exito. Credenciales eliminadas de memoria." -ForegroundColor Green
}
