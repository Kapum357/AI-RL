# Entrenamiento autonomo Zero-Flags con auto-calibracion de hardware y convergencia Out-of-Sample.
# Pool exclusivo: FI + jackpot + Ruido Estrategico (Random). Sin heurísticas predeterminadas.
# Uso: .\entrenar-auto.ps1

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

# --- Configuracion base autonoma (sin flags) ---
$Rama = "mejoras-fi"
$RepoUrl = "https://github.com/Kapum357/AI-RL.git"
$Token = $env:GITHUB_TOKEN

Info "=== Entrenamiento Autonomo Auto-Calibrado (FI + jackpot + Ruido Estrategico) ==="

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

$userBaseDir = if ($env:LOCALAPPDATA) { $env:LOCALAPPDATA }
    elseif ($env:XDG_DATA_HOME) { $env:XDG_DATA_HOME }
    elseif ($env:HOME) { Join-Path $env:HOME ".local/share" }
    else { [System.IO.Path]::GetTempPath() }

if (-not (Test-Path $userBaseDir)) { New-Item -ItemType Directory -Path $userBaseDir -Force | Out-Null }

if ($esWindows) {
    try {
        Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class FiPower {
    [DllImport("kernel32.dll")]
    public static extern uint SetThreadExecutionState(uint flags);
}
'@ -ErrorAction SilentlyContinue
        [void][FiPower]::SetThreadExecutionState([uint32]2147483649)
    } catch { }
}

try {
    # --- 1. Deteccion continua de recursos de hardware (sin rangos fijos) ---
    $nucleosLogicos = [Math]::Max(1, [Environment]::ProcessorCount)
    $ramLibreGB = 4.0
    try {
        if ($esWindows) {
            $osInfo = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue
            if ($osInfo) { $ramLibreGB = [Math]::Round($osInfo.FreePhysicalMemory / 1MB, 2) }
        } elseif (Test-Path "/proc/meminfo") {
            $memLine = (Get-Content "/proc/meminfo" | Where-Object { $_ -match "^MemAvailable:\s+(\d+)" })
            if ($memLine -match "(\d+)") { $ramLibreGB = [Math]::Round([double]$Matches[1] / 1MB, 2) }
        }
    } catch { }

    # Aprovechar todos los hilos disponibles y ajustar GC de .NET Server para maximo throughput
    $env:DOTNET_gcServer = "1"
    $env:DOTNET_GCHeapHardLimitPercent = "80"
    $env:OMP_NUM_THREADS = "$nucleosLogicos"
    $env:MKL_NUM_THREADS = "$nucleosLogicos"

    Info "Hardware detectado -> Nucleos logicos: $nucleosLogicos | RAM disponible: $ramLibreGB GB (GC Server activo)"

    # --- 2. Verificar Git y .NET SDK ---
    $gitOk = [bool](Get-Command git -ErrorAction SilentlyContinue)
    if (-not $gitOk -and $esWindows) {
        $mg = Join-Path $userBaseDir "mingit"
        $mgExe = Join-Path $mg "cmd/git.exe"
        if (-not (Test-Path $mgExe)) {
            Warn "Descargando MinGit portable..."
            $zip = Join-Path ([System.IO.Path]::GetTempPath()) "mingit.zip"
            Invoke-WebRequest -Uri "https://github.com/git-for-windows/git/releases/download/v2.48.1.windows.1/MinGit-2.48.1-64-bit.zip" -OutFile $zip -UseBasicParsing
            Expand-Archive -Path $zip -DestinationPath $mg -Force
            Remove-Item $zip -Force
        }
        $env:PATH = "$(Join-Path $mg 'cmd');$env:PATH"
        $gitOk = (Test-Path $mgExe)
    }
    if (-not $gitOk) { Fail "Git no disponible."; exit 1 }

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

    # --- 3. Clonar/Actualizar repositorio y compilar ---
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
            if ((RunGit clone --branch $Rama $RepoUrl $repo) -ne 0) { Fail "Clonacion fallida."; exit 1 }
        }
    }

    Set-Location $repo
    if ((RunGit fetch origin $Rama) -ne 0) { Fail "fetch fallo."; exit 1 }
    if ((RunGit checkout $Rama) -ne 0) { Fail "checkout fallo."; exit 1 }
    if ((RunGit pull --rebase --autostash origin $Rama) -ne 0) { Fail "pull fallo."; exit 1 }

    $sdk = Join-Path $repo "Fi"
    if (-not (Test-Path (Join-Path $sdk "Agents/FI.cs"))) { $sdk = Join-Path $repo "FI" }
    if (-not (Test-Path (Join-Path $sdk "Agents/FI.cs"))) { Fail "No se encontro Agents/FI.cs."; exit 1 }

    $slnPath = Join-Path $sdk "AgentsPoker.Sdk.sln"
    & dotnet build $slnPath -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { Fail "La solucion no compila."; exit 1 }

    $sim = Join-Path $sdk "tools/AgentsPoker.Sim"
    $ent = Join-Path $sdk "Entrenamiento"
    $fi  = Join-Path $sdk "Agents/FI.cs"
    $jp  = Join-Path $sdk "Agents/jackpot.cs"
    $autoDir = Join-Path $sdk "entrenamiento-auto"
    if (-not (Test-Path $autoDir)) { New-Item -ItemType Directory -Path $autoDir -Force | Out-Null }

    $bestFi = Join-Path $autoDir "best_FI.cs.bak"
    $bestJp = Join-Path $autoDir "best_jackpot.cs.bak"
    $csvConvergencia = Join-Path $autoDir "convergencia_oos.csv"
    if (-not (Test-Path $csvConvergencia)) {
        "Ciclo,Horas,FI_ClasifPct,FI_SE,JP_ClasifPct,JP_SE,ScoreCombinado,MejorScore,CiclosEnMeseta,Estado" | Out-File $csvConvergencia -Encoding UTF8
    }

    # --- 4. Calibracion empirica continua del PC anfitrion (sin categorias fijas) ---
    Info "Calibrando throughput real del motor en esta maquina..."
    $swCal = [Diagnostics.Stopwatch]::StartNew()
    $speedOut = & dotnet run -c Release --no-build --project $sim -- speed 100000 2>&1 | Out-String
    $swCal.Stop()

    $manosPorSeg = 25000.0
    if ($speedOut -match '([\d\.,]+)\s+manos/s') {
        $rawRate = $Matches[1].Replace(",", "").Replace(".", "")
        [void][double]::TryParse($rawRate, [ref]$manosPorSeg)
        if ($manosPorSeg -le 0) { $manosPorSeg = 25000.0 }
    }

    # Capacidad efectiva agregada considerando paralelismo real del host
    $capacidadRelativa = ($manosPorSeg / 25000.0) * [Math]::Sqrt($nucleosLogicos / 4.0)
    $capacidadRelativa = [Math]::Max(0.5, [Math]::Min(6.0, $capacidadRelativa))

    # Formula continua:
    # - A mayor throughput, ciclos mas agiles (entre 8 min y 25 min) para detectar convergencia sin desperdiciar CPU
    # - A mayor capacidad, mayor muestra de validacion Out-of-Sample (entre 180 y 900 mesas) para reducir error estandar
    $cicloMin = [Math]::Round([Math]::Max(8.0, [Math]::Min(25.0, 18.0 / [Math]::Sqrt($capacidadRelativa))), 1)
    $mesasVal = [int][Math]::Round([Math]::Max(180, [Math]::Min(900, 240 * $capacidadRelativa)))
    $minCiclos = 4
    $paciencia = 4
    $techoHorasMax = 24.0 # Salvaguarda absoluta de seguridad

    # Banda de tolerancia dinamica acoplada al error estandar real de la muestra: 1.25 * SE(p=0.5, N=mesasVal)
    $seTeoricoPct = [Math]::Sqrt(0.25 / $mesasVal) * 100.0
    $toleranciaPct = [Math]::Round([Math]::Max(1.0, 1.25 * $seTeoricoPct), 2)
    $umbralOverfit = [Math]::Round([Math]::Max(2.2, 2.20 * $seTeoricoPct), 2)

    Ok ("Calibracion completada ({0:N0} manos/s) -> Ciclo: {1} min | Validacion: {2} mesas (SE ~±{3:F2}%) | Banda convergencia: ±{4:F2}%" -f `
        $manosPorSeg, $cicloMin, $mesasVal, $seTeoricoPct, $toleranciaPct)

    $id = @("-c", "user.name=FI Auto-Train", "-c", "user.email=fi-autotrain@users.noreply.github.com")

    function Publicar($mensaje) {
        & $script:gitBin add -- $fi $jp $autoDir 2>&1 | Out-Null
        & $script:gitBin diff --cached --quiet
        if ($LASTEXITCODE -eq 0) { Warn "Sin cambios para publicar."; return }
        [void](RunGit @id commit -m $mensaje)
        if ((RunGit push origin $Rama) -ne 0) {
            [void](RunGit pull --rebase --autostash origin $Rama)
            [void](RunGit push origin $Rama)
        }
        Ok "Push exitoso -> $Rama"
    }

    # --- 5. Evaluacion Out-of-Sample Exclusiva: FI + jackpot + Ruido Estrategico (Random) ---
    # Mesa 6-Max pura sin heurísticas predeterminadas:
    # - Cuando se evalua FI: 1 FI vs 3 jackpot + 2 Random (ruido estrategico)
    # - Cuando se evalua jackpot: 1 jackpot vs 3 FI + 2 Random (ruido estrategico)
    function EvaluarEcosistema([int]$nMesas) {
        $resultados = @{}
        $configuraciones = @(
            @{ Objetivo = "FI";      RivalPrincipal = "jackpot" },
            @{ Objetivo = "jackpot"; RivalPrincipal = "FI" }
        )

        foreach ($cfg in $configuraciones) {
            $obj = $cfg.Objetivo
            $riv = $cfg.RivalPrincipal

            $salida = & dotnet run -c Release --no-build --project $sim -- bench `
                --agent $obj `
                --agent $riv `
                --agent $riv `
                --agent $riv `
                --builtin "Random*2" `
                --hands 30 --qualify 3 --matches $nMesas --seed 9001 --fast --sims 250 2>&1 | Out-String

            $clasif = 0.0
            foreach ($linea in ($salida -split "`r?`n")) {
                if ($linea -match "^\s*$obj\s+\d+\s+[\d\.,]+\s+([\d\.,]+)") {
                    $valStr = $Matches[1].Replace(",", ".")
                    [void][double]::TryParse($valStr, [Globalization.NumberStyles]::Any, [Globalization.CultureInfo]::InvariantCulture, [ref]$clasif)
                    break
                }
            }
            $p = $clasif / 100.0
            $se = [Math]::Sqrt([Math]::Max(0.0001, $p * (1.0 - $p)) / [Math]::Max(1, $nMesas)) * 100.0
            $resultados[$obj] = @{ Clasif = $clasif; SE = $se }
        }
        return $resultados
    }

    # --- 6. Linea Base (Ciclo 0) ---
    Info "Evaluando punto de partida en ecosistema (FI + jackpot + Random*2)..."
    $eval0 = EvaluarEcosistema $mesasVal
    $mejorScore = 0.65 * $eval0["FI"].Clasif + 0.35 * $eval0["jackpot"].Clasif
    Copy-Item $fi $bestFi -Force
    Copy-Item $jp $bestJp -Force
    Ok ("Ciclo 0 -> FI Clasif%: {0:F1}% (±{1:F1}%) | jackpot Clasif%: {2:F1}% (±{3:F1}%) | Score: {4:F2}" -f `
        $eval0["FI"].Clasif, $eval0["FI"].SE, $eval0["jackpot"].Clasif, $eval0["jackpot"].SE, $mejorScore)

    # --- 7. Bucle Autonomo de Co-Evolucion hasta Convergencia ---
    $reloj = [Diagnostics.Stopwatch]::StartNew()
    $metaMin = $techoHorasMax * 60.0
    $ciclo = 0
    $ciclosEnMeseta = 0
    $motivoParada = "Techo maximo de seguridad alcanzado ($techoHorasMax h)"

    while ($reloj.Elapsed.TotalMinutes -lt $metaMin - 0.5) {
        $ciclo++
        $restante = $metaMin - $reloj.Elapsed.TotalMinutes
        $min = [Math]::Min($cicloMin, $restante)
        Info "`n--- Ciclo $ciclo | Entrenando $min min a maxima capacidad ($nucleosLogicos hilos) ---"

        & dotnet run -c Release --no-build --project $ent -- --auto --minutos $min --checkpoint-min $cicloMin --reanudar
        if ($LASTEXITCODE -ne 0) {
            Fail "Entrenador devolvio codigo $LASTEXITCODE; ciclo descartado."
            continue
        }

        $chk = & dotnet run -c Release --no-build --project $sim -- check $fi $jp 2>&1 | Out-String
        if (-not ($chk -match 'OK\s+FI\.cs' -and $chk -match 'OK\s+jackpot\.cs')) {
            Fail "Verificacion de reglas fallo; restaurando ultimo checkpoint valido."
            Copy-Item $bestFi $fi -Force
            Copy-Item $bestJp $jp -Force
            continue
        }

        Info "Midiendo convergencia en ecosistema ($mesasVal mesas de 30 manos)..."
        $eval = EvaluarEcosistema $mesasVal
        $fiC = $eval["FI"].Clasif
        $jpC = $eval["jackpot"].Clasif
        $scoreActual = 0.65 * $fiC + 0.35 * $jpC
        $deltaMejor = $scoreActual - $mejorScore
        $estado = "EXPLORANDO"

        if ($scoreActual -gt $mejorScore + 0.25) {
            $mejorScore = $scoreActual
            $ciclosEnMeseta = 0
            $estado = "NUEVO_OPTIMO"
            Copy-Item $fi $bestFi -Force
            Copy-Item $jp $bestJp -Force
            Ok ("NUEVO OPTIMO -> FI: {0:F1}% (±{1:F1}%) | jackpot: {2:F1}% (±{3:F1}%) | Score: {4:F2}" -f `
                $fiC, $eval["FI"].SE, $jpC, $eval["jackpot"].SE, $scoreActual)
            Publicar "Auto-train ciclo $ciclo [OPTIMO: FI=${fiC}% JP=${jpC}%]"
        }
        elseif ($ciclo -ge $minCiclos -and $deltaMejor -lt (-1.0 * $umbralOverfit)) {
            $estado = "ROLLBACK_OVERFIT"
            Warn ("SOBREAJUSTE DETECTADO (caida de {0:F2}% respecto al optimo {1:F2}%). Restaurando mejor checkpoint..." -f [Math]::Abs($deltaMejor), $mejorScore)
            Copy-Item $bestFi $fi -Force
            Copy-Item $bestJp $jp -Force
            $motivoParada = "Early Stopping por prevencion de sobreajuste en ciclo $ciclo (optimo restaurado: $([Math]::Round($mejorScore, 2))%)"
            "$ciclo,$([Math]::Round($reloj.Elapsed.TotalHours,2)),$fiC,$($eval['FI'].SE),$jpC,$($eval['jackpot'].SE),$scoreActual,$mejorScore,$ciclosEnMeseta,$estado" | Out-File $csvConvergencia -Append -Encoding UTF8
            break
        }
        elseif ($ciclo -ge $minCiclos -and [Math]::Abs($deltaMejor) -le $toleranciaPct) {
            $ciclosEnMeseta++
            $estado = "MESETA ($ciclosEnMeseta/$paciencia)"
            Info ("En banda de convergencia ({0}/{1}) -> FI: {2:F1}% | jackpot: {3:F1}% | Delta: {4:+0.00;-0.00}%" -f `
                $ciclosEnMeseta, $paciencia, $fiC, $jpC, $deltaMejor)

            if ($ciclosEnMeseta -ge $paciencia) {
                Copy-Item $bestFi $fi -Force
                Copy-Item $bestJp $jp -Force
                $motivoParada = "Convergencia matematica alcanzada en ciclo $ciclo ($paciencia ciclos estables dentro de ±$toleranciaPct%)"
                "$ciclo,$([Math]::Round($reloj.Elapsed.TotalHours,2)),$fiC,$($eval['FI'].SE),$jpC,$($eval['jackpot'].SE),$scoreActual,$mejorScore,$ciclosEnMeseta,$estado" | Out-File $csvConvergencia -Append -Encoding UTF8
                break
            }
        }
        else {
            $estado = "TRANSICION"
            Info ("Transicion -> FI: {0:F1}% | jackpot: {1:F1}% | Score: {2:F2} (Mejor: {3:F2})" -f $fiC, $jpC, $scoreActual, $mejorScore)
        }

        "$ciclo,$([Math]::Round($reloj.Elapsed.TotalHours,2)),$fiC,$($eval['FI'].SE),$jpC,$($eval['jackpot'].SE),$scoreActual,$mejorScore,$ciclosEnMeseta,$estado" | Out-File $csvConvergencia -Append -Encoding UTF8
    }

    Ok "`n=== ENTRENAMIENTO FINALIZADO: $motivoParada ==="
    Info "Certificacion final de tiempos y estabilidad (timeout real 1000 ms, ecosistema FI + jackpot + Random*2)..."
    & dotnet run -c Release --no-build --project $sim -- bench --agent FI --agent jackpot --agent jackpot --agent jackpot --builtin "Random*2" --matches 200 --timeout 1000
    & dotnet run -c Release --no-build --project $sim -- bench --agent jackpot --agent FI --agent FI --agent FI --builtin "Random*2" --matches 200 --timeout 1000

    Publicar "Auto-train CONVERGIDO: $motivoParada"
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