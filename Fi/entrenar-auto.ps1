# Entrenamiento nocturno autonomo de FI y jackpot.
# Compatible con Windows (PC de la universidad sin admin) y Linux (GitHub Codespaces / servidores).
# Instala .NET 9 y herramientas en almacenamiento de usuario si faltan, entrena por ciclos y publica en GitHub.
# El token de GitHub solo vive en memoria: se pasa a git por variables de entorno del proceso.
#
# Uso:   pwsh entrenar-auto.ps1 -Horas 8
#        .\entrenar-auto.ps1 -Horas 0.1 -CicloMin 3

[CmdletBinding()]
param(
    [double]$Horas = 0,
    [string]$Rama = "mejoras-fi",
    [string]$RepoUrl = "https://github.com/Kapum357/AI-RL.git",
    [double]$CicloMin = 60,
    [string]$Token = $env:GITHUB_TOKEN
)

$ErrorActionPreference = "Continue"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$esWindows = ($PSVersionTable.PSVersion.Major -ge 6 -and $IsWindows) -or ($env:OS -like "*Windows*")

function Info($m) { Write-Host $m -ForegroundColor Cyan }
function Ok($m)   { Write-Host $m -ForegroundColor Green }
function Warn($m) { Write-Host $m -ForegroundColor Yellow }
function Fail($m) { Write-Host $m -ForegroundColor Red }

$gitApp = (Get-Command -CommandType Application git -ErrorAction SilentlyContinue | Select-Object -First 1)
$script:gitBin = if ($gitApp) { $gitApp.Source } else { "git" }

function RunGit {
    & $script:gitBin @args 2>&1 | ForEach-Object { Write-Host $_ }
    return $LASTEXITCODE
}

Info "Entrenamiento autonomo FI + jackpot"

if ($Horas -le 0) {
    $entrada = Read-Host "Duracion en horas [8]"
    if (-not [double]::TryParse($entrada, [ref]$Horas) -or $Horas -le 0) { $Horas = 8 }
}
Ok "Duracion: $Horas h | Ciclo: $CicloMin min | Rama: $Rama"

# --- Token (solo memoria) ---
if ([string]::IsNullOrWhiteSpace($Token)) {
    $sec = Read-Host -AsSecureString "GitHub token (fine-grained, solo este repo, Contents: write)"
    if ($sec) {
        $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec)
        $Token = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
        $sec = $null
    }
}
if ([string]::IsNullOrWhiteSpace($Token)) { Fail "Se requiere un token de GitHub."; exit 1 }

$basic = [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes("x-access-token:$Token"))
$env:GIT_CONFIG_COUNT = "1"
$env:GIT_CONFIG_KEY_0 = "http.extraHeader"
$env:GIT_CONFIG_VALUE_0 = "Authorization: Basic $basic"
$env:GIT_TERMINAL_PROMPT = "0"

# --- Directorio base seguro para almacenamiento de usuario ---
$userBaseDir = if ($env:LOCALAPPDATA) {
    $env:LOCALAPPDATA
} elseif ($env:XDG_DATA_HOME) {
    $env:XDG_DATA_HOME
} elseif ($env:HOME) {
    Join-Path $env:HOME ".local/share"
} else {
    [System.IO.Path]::GetTempPath()
}
if (-not (Test-Path $userBaseDir)) {
    New-Item -ItemType Directory -Path $userBaseDir -Force | Out-Null
}

# --- Evitar suspension (solo Windows) ---
if ($esWindows) {
    try {
        Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class FiPower {
    [DllImport("kernel32.dll")]
    public static extern uint SetThreadExecutionState(uint flags);
}
'@
        [void][FiPower]::SetThreadExecutionState([uint32]2147483649)
    } catch { }
}

try {
    # --- Git ---
    $gitOk = $false
    if (Get-Command git -ErrorAction SilentlyContinue) {
        $gitOk = $true
    } elseif ($esWindows) {
        $mg = Join-Path $userBaseDir "mingit"
        $mgExe = Join-Path $mg "cmd/git.exe"
        if (-not (Test-Path $mgExe)) {
            Warn "Descargando MinGit portable en AppData..."
            $zip = Join-Path ([System.IO.Path]::GetTempPath()) "mingit.zip"
            Invoke-WebRequest -Uri "https://github.com/git-for-windows/git/releases/download/v2.48.1.windows.1/MinGit-2.48.1-64-bit.zip" -OutFile $zip -UseBasicParsing
            Expand-Archive -Path $zip -DestinationPath $mg -Force
            Remove-Item $zip -Force
        }
        $env:PATH = "$(Join-Path $mg 'cmd');$env:PATH"
        $gitOk = (Test-Path $mgExe)
    }

    if (-not $gitOk) {
        Fail "Git no esta instalado en este sistema. Instala git y vuelve a intentar."; exit 1
    }
    Ok "git: $(& git --version)"

    # --- .NET SDK (detecta si ya existe .NET 9 o 10) ---
    $dotnetOk = $false
    if (Get-Command dotnet -ErrorAction SilentlyContinue) {
        if ((& dotnet --list-sdks 2>$null) -match '(^|\n)(9\.|10\.)') { $dotnetOk = $true }
    }
    if (-not $dotnetOk) {
        $dn = Join-Path $userBaseDir "dotnet"
        $dnExe = if ($esWindows) { Join-Path $dn "dotnet.exe" } else { Join-Path $dn "dotnet" }
        if (-not (Test-Path $dnExe)) {
            Warn "Instalando .NET 9 SDK en $dn ..."
            $tempDir = [System.IO.Path]::GetTempPath()
            if ($esWindows) {
                $ins = Join-Path $tempDir "dotnet-install.ps1"
                Invoke-WebRequest -Uri "https://dot.net/v1/dotnet-install.ps1" -OutFile $ins -UseBasicParsing
                & pwsh -NoProfile -ExecutionPolicy Bypass -File $ins -Channel 9.0 -InstallDir $dn
                Remove-Item $ins -Force
            } else {
                $ins = Join-Path $tempDir "dotnet-install.sh"
                Invoke-WebRequest -Uri "https://dot.net/v1/dotnet-install.sh" -OutFile $ins -UseBasicParsing
                & bash $ins --channel 9.0 --install-dir $dn
                Remove-Item $ins -Force
            }
        }
        $env:DOTNET_ROOT = $dn
        $pathSep = if ($esWindows) { ";" } else { ":" }
        $env:PATH = "$dn$pathSep$env:PATH"
    }
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
    $env:DOTNET_NOLOGO = "1"
    Ok "dotnet: $(& dotnet --version)"

    # --- Ubicar o clonar repositorio ---
    $repo = $null
    if ($PSScriptRoot) {
        Push-Location $PSScriptRoot
        $top = (& $script:gitBin rev-parse --show-toplevel 2>$null)
        Pop-Location
        if ($LASTEXITCODE -eq 0 -and $top) { $repo = (Resolve-Path $top).Path }
    }
    if (-not $repo) {
        $repo = Join-Path $userBaseDir "FI-Entrenamiento"
        if (-not (Test-Path (Join-Path $repo ".git"))) {
            Warn "Clonando $RepoUrl en $repo ..."
            if ((RunGit clone --branch $Rama $RepoUrl $repo) -ne 0) { Fail "No se pudo clonar el repositorio."; exit 1 }
        }
    }
    Set-Location $repo

    if ((RunGit fetch origin $Rama) -ne 0) { Fail "fetch fallo (verifica el token)."; exit 1 }
    if ((RunGit checkout $Rama) -ne 0) { Fail "No se pudo cambiar a la rama $Rama."; exit 1 }
    if ((RunGit pull --rebase --autostash origin $Rama) -ne 0) { Fail "pull --rebase fallo; resuelve conflictos pendientes."; exit 1 }

    $sdk = Join-Path $repo "Fi"
    if (-not (Test-Path (Join-Path $sdk "Agents/FI.cs"))) { $sdk = Join-Path $repo "FI" }
    if (-not (Test-Path (Join-Path $sdk "Agents/FI.cs"))) { Fail "No se encontro carpeta del SDK con Agents/FI.cs."; exit 1 }
    Ok "SDK: $sdk"

    Info "Compilando solucion..."
    $slnPath = Join-Path $sdk "AgentsPoker.Sdk.sln"
    & dotnet build $slnPath -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { Fail "La solucion no compila."; exit 1 }

    $sim = Join-Path $sdk "tools/AgentsPoker.Sim"
    $ent = Join-Path $sdk "Entrenamiento"
    $fi = Join-Path $sdk "Agents/FI.cs"
    $jp = Join-Path $sdk "Agents/jackpot.cs"
    $id = @("-c", "user.name=FI Auto-Train", "-c", "user.email=fi-autotrain@users.noreply.github.com")

    function Publicar($mensaje) {
        & $script:gitBin add -- $fi $jp (Join-Path $sdk "entrenamiento-auto") 2>&1 | Out-Null
        & $script:gitBin diff --cached --quiet
        if ($LASTEXITCODE -eq 0) { Warn "Sin cambios para publicar."; return }
        [void](RunGit @id commit -m $mensaje)
        if ((RunGit push origin $Rama) -ne 0) {
            Warn "Push rechazado; sincronizando cambios remotos..."
            [void](RunGit pull --rebase --autostash origin $Rama)
            if ((RunGit push origin $Rama) -ne 0) { Fail "Push fallo; los cambios quedan en el commit local."; return }
        }
        Ok "Push exitoso -> $Rama"
    }

    # --- Bucle de entrenamiento por ciclos ---
    $reloj = [Diagnostics.Stopwatch]::StartNew()
    $meta = $Horas * 60.0
    $ciclo = 0
    while ($reloj.Elapsed.TotalMinutes -lt $meta - 0.5) {
        $ciclo++
        $restante = $meta - $reloj.Elapsed.TotalMinutes
        $min = [Math]::Min($CicloMin, $restante)
        Info "--- Ciclo $ciclo : $([Math]::Round($min, 1)) min (restante total: $([Math]::Round($restante / 60.0, 1)) h) ---"

        & dotnet run -c Release --no-build --project $ent -- --auto --minutos $min --checkpoint-min $CicloMin --reanudar
        if ($LASTEXITCODE -ne 0) { Fail "Entrenador devolvio codigo $LASTEXITCODE; ciclo no publicado."; continue }

        $chk = & dotnet run -c Release --no-build --project $sim -- check $fi $jp 2>&1 | Out-String
        if ($chk -match 'OK\s+FI\.cs' -and $chk -match 'OK\s+jackpot\.cs') {
            Publicar "Auto-train ciclo $ciclo ($([Math]::Round($reloj.Elapsed.TotalHours, 1)) h de $Horas h)"
        } else {
            Fail "Verificacion de reglas fallo; ciclo no publicado."
            Write-Host $chk
        }
    }

    Info "Evaluacion final de desempeno..."
    foreach ($a in @("FI", "jackpot")) {
        & dotnet run -c Release --no-build --project $sim -- bench --agent $a --builtin "Station*1" --builtin "Raiser*1" --builtin "Random*1" --matches 100 --fast
    }
    Publicar "Auto-train FINAL: $([Math]::Round($reloj.Elapsed.TotalHours, 1)) h"
}
finally {
    Remove-Item Env:GIT_CONFIG_COUNT, Env:GIT_CONFIG_KEY_0, Env:GIT_CONFIG_VALUE_0 -ErrorAction SilentlyContinue
    $Token = $null
    $basic = $null
    if ($esWindows) {
        try { [void][FiPower]::SetThreadExecutionState([uint32]2147483648) } catch { }
    }
    Ok "Credenciales eliminadas de memoria. Fin de jornada."
}
