# Entrenamiento nocturno autonomo de FI y jackpot (Windows, sin permisos de administrador).
# Instala .NET 9 y MinGit en %LOCALAPPDATA% si faltan, entrena por ciclos y hace push a la rama indicada.
# El token de GitHub solo vive en memoria: se pasa a git por variables de entorno del proceso.
#
# Uso:   .\entrenar-auto.ps1 -Horas 8
# Si se ejecuta fuera del repo, lo clona en %LOCALAPPDATA%\FI-Entrenamiento.

[CmdletBinding()]
param(
    [double]$Horas = 0,
    [string]$Rama = "mejoras-fi",
    [string]$RepoUrl = "https://github.com/Kapum357/AI-RL.git",
    [double]$CicloMin = 60
)

$ErrorActionPreference = "Continue"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

function Info($m) { Write-Host $m -ForegroundColor Cyan }
function Ok($m)   { Write-Host $m -ForegroundColor Green }
function Warn($m) { Write-Host $m -ForegroundColor Yellow }
function Fail($m) { Write-Host $m -ForegroundColor Red }

# Git imprime progreso por stderr: se ignora y se valida solo el codigo de salida.
function Git {
    & git @args 2>&1 | ForEach-Object { Write-Host $_ }
    return $LASTEXITCODE
}

Info "Entrenamiento autonomo FI + jackpot"

if ($Horas -le 0) {
    $entrada = Read-Host "Duracion en horas [8]"
    if (-not [double]::TryParse($entrada, [ref]$Horas) -or $Horas -le 0) { $Horas = 8 }
}
Ok "Duracion: $Horas h | Ciclo: $CicloMin min | Rama: $Rama"

# --- Token (solo memoria) ---
$sec = Read-Host -AsSecureString "GitHub token (fine-grained, solo este repo, Contents: write)"
$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec)
$Token = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
[Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
$sec = $null
if ([string]::IsNullOrWhiteSpace($Token)) { Fail "Se necesita un token."; exit 1 }

$basic = [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes("x-access-token:$Token"))
$env:GIT_CONFIG_COUNT = "1"
$env:GIT_CONFIG_KEY_0 = "http.extraHeader"
$env:GIT_CONFIG_VALUE_0 = "Authorization: Basic $basic"
$env:GIT_TERMINAL_PROMPT = "0"

# --- Evitar suspension mientras corre ---
Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class FiPower {
    [DllImport("kernel32.dll")]
    public static extern uint SetThreadExecutionState(uint flags);
}
'@
# ES_CONTINUOUS | ES_SYSTEM_REQUIRED
[void][FiPower]::SetThreadExecutionState([uint32]2147483649)

try {
    # --- Git ---
    $gitOk = $false
    if (Get-Command git -ErrorAction SilentlyContinue) {
        $v = (& git --version) -replace '[^\d\.]', ''
        $partes = $v.Split('.')
        if ([int]$partes[0] -gt 2 -or ([int]$partes[0] -eq 2 -and [int]$partes[1] -ge 31)) { $gitOk = $true }
    }
    if (-not $gitOk) {
        $mg = Join-Path $env:LOCALAPPDATA "mingit"
        if (-not (Test-Path (Join-Path $mg "cmd\git.exe"))) {
            Warn "Descargando MinGit portable..."
            $zip = Join-Path $env:TEMP "mingit.zip"
            Invoke-WebRequest -Uri "https://github.com/git-for-windows/git/releases/download/v2.48.1.windows.1/MinGit-2.48.1-64-bit.zip" -OutFile $zip -UseBasicParsing
            Expand-Archive -Path $zip -DestinationPath $mg -Force
            Remove-Item $zip -Force
        }
        $env:PATH = "$mg\cmd;$env:PATH"
    }
    Ok "git: $(& git --version)"

    # --- .NET ---
    $dotnetOk = $false
    if (Get-Command dotnet -ErrorAction SilentlyContinue) {
        if ((& dotnet --list-sdks) -match '^(9|10)\.') { $dotnetOk = $true }
    }
    if (-not $dotnetOk) {
        $dn = Join-Path $env:LOCALAPPDATA "dotnet"
        if (-not (Test-Path (Join-Path $dn "dotnet.exe"))) {
            Warn "Instalando .NET 9 SDK en $dn ..."
            $ins = Join-Path $env:TEMP "dotnet-install.ps1"
            Invoke-WebRequest -Uri "https://dot.net/v1/dotnet-install.ps1" -OutFile $ins -UseBasicParsing
            & powershell -NoProfile -ExecutionPolicy Bypass -File $ins -Channel 9.0 -InstallDir $dn
            Remove-Item $ins -Force
        }
        $env:DOTNET_ROOT = $dn
        $env:PATH = "$dn;$env:PATH"
    }
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
    $env:DOTNET_NOLOGO = "1"
    Ok "dotnet: $(& dotnet --version)"

    # --- Repo ---
    $repo = $null
    if ($PSScriptRoot) {
        Push-Location $PSScriptRoot
        $top = (& git rev-parse --show-toplevel 2>$null)
        Pop-Location
        if ($LASTEXITCODE -eq 0 -and $top) { $repo = (Resolve-Path $top).Path }
    }
    if (-not $repo) {
        $repo = Join-Path $env:LOCALAPPDATA "FI-Entrenamiento"
        if (-not (Test-Path (Join-Path $repo ".git"))) {
            Warn "Clonando $RepoUrl en $repo ..."
            if ((Git clone --branch $Rama $RepoUrl $repo) -ne 0) { Fail "No se pudo clonar (revisa el token)."; exit 1 }
        }
    }
    Set-Location $repo

    if ((Git fetch origin $Rama) -ne 0) { Fail "fetch fallo (revisa token y permisos)."; exit 1 }
    if ((Git checkout $Rama) -ne 0) { Fail "No se pudo cambiar a $Rama."; exit 1 }
    if ((Git pull --rebase --autostash origin $Rama) -ne 0) { Fail "pull --rebase fallo; resuelve a mano."; exit 1 }

    $sdk = Join-Path $repo "FI"
    if (-not (Test-Path (Join-Path $sdk "Agents\FI.cs"))) { $sdk = Join-Path $repo "Fi" }
    if (-not (Test-Path (Join-Path $sdk "Agents\FI.cs"))) { Fail "No encuentro Agents\FI.cs en el repo."; exit 1 }
    Ok "SDK: $sdk"

    Info "Compilando..."
    & dotnet build (Join-Path $sdk "AgentsPoker.Sdk.sln") -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { Fail "La solucion no compila."; exit 1 }

    $sim = Join-Path $sdk "tools\AgentsPoker.Sim"
    $ent = Join-Path $sdk "Entrenamiento"
    $fi = Join-Path $sdk "Agents\FI.cs"
    $jp = Join-Path $sdk "Agents\jackpot.cs"
    $id = @("-c", "user.name=FI Auto-Train", "-c", "user.email=fi-autotrain@users.noreply.github.com")

    function Publicar($mensaje) {
        & git add -- $fi $jp (Join-Path $sdk "entrenamiento-auto") 2>&1 | Out-Null
        & git diff --cached --quiet
        if ($LASTEXITCODE -eq 0) { Warn "Sin cambios que publicar."; return }
        [void](Git @id commit -m $mensaje)
        if ((Git push origin $Rama) -ne 0) {
            Warn "Push rechazado; reintentando tras rebase..."
            [void](Git pull --rebase --autostash origin $Rama)
            if ((Git push origin $Rama) -ne 0) { Fail "Push fallo; el commit queda local." ; return }
        }
        Ok "Push OK -> $Rama"
    }

    # --- Bucle por ciclos ---
    $reloj = [Diagnostics.Stopwatch]::StartNew()
    $meta = $Horas * 60
    $ciclo = 0
    while ($reloj.Elapsed.TotalMinutes -lt $meta - 0.5) {
        $ciclo++
        $restante = $meta - $reloj.Elapsed.TotalMinutes
        $min = [Math]::Min($CicloMin, $restante)
        Info "--- Ciclo $ciclo : $([Math]::Round($min,1)) min (quedan $([Math]::Round($restante/60,1)) h) ---"

        & dotnet run -c Release --no-build --project $ent -- --auto --minutos $min --checkpoint-min $CicloMin --reanudar
        if ($LASTEXITCODE -ne 0) { Fail "El entrenador termino con error ($LASTEXITCODE); no se publica este ciclo."; continue }

        $chk = & dotnet run -c Release --no-build --project $sim -- check $fi $jp 2>&1 | Out-String
        if ($chk -match 'OK\s+FI\.cs' -and $chk -match 'OK\s+jackpot\.cs') {
            Publicar "Auto-train ciclo $ciclo ($([Math]::Round($reloj.Elapsed.TotalHours,1)) h de $Horas h)"
        } else {
            Fail "check fallo; no se publica este ciclo."
            Write-Host $chk
        }
    }

    Info "Resumen final"
    foreach ($a in @("FI", "jackpot")) {
        & dotnet run -c Release --no-build --project $sim -- bench --agent $a --builtin "Station*1" --builtin "Raiser*1" --builtin "Random*1" --matches 100 --fast
    }
    Publicar "Auto-train FINAL: $([Math]::Round($reloj.Elapsed.TotalHours,1)) h"
}
finally {
    Remove-Item Env:GIT_CONFIG_COUNT, Env:GIT_CONFIG_KEY_0, Env:GIT_CONFIG_VALUE_0 -ErrorAction SilentlyContinue
    $Token = $null
    $basic = $null
    [void][FiPower]::SetThreadExecutionState([uint32]2147483648)
    Ok "Credenciales eliminadas de la memoria. Fin."
}
