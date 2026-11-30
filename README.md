# FI — Agente Autónomo Híbrido para Limit Texas Hold'em 6-Max (AgentsPoker SDK v0.4.0)

**`FI`** (`Agents/FI.cs`) es un agente autónomo de archivo único en **C# 9 / .NET Standard 2.1** para el torneo de **Limit Texas Hold'em 6-Max** sobre **`AgentsPoker.Core v0.4.0`** (SB `10` / BB `20`, incrementos `20`/`40`, tope de `4` apuestas por calle, stack inicial `10 000`, `30` manos por mesa y límite real de `1000 ms` en Unity/Mono). El SDK vive en la carpeta `Fi/` del repositorio (todas las rutas de esta guía son relativas a ella), conserva intactas las rutas de `AgentsPoker.Sdk.sln` y mantiene un único `Agents/FI.cs`, sin respaldos.

## 1. Arquitectura Vigente de `FI.cs`

`FI.cs` sustituye el vector previo de 182 parámetros por 28 y no contiene red neuronal: decide con una política analítica, un modelo bayesiano de rivales y un motor de equidad exacto o muestreado. El objetivo es superar la meseta de optimización y competir en mesa final contra **`Archimago`** (cargado como caja negra desde `Entrenamiento/rivales/boss/Assembly-CSharp.dll`).

### 1.1. Motor de Decisión Híbrido (GTO/MDF + `o.Match` + Enumeración River)

El motor combina cuatro mecanismos desacoplados dentro del presupuesto estricto de `175 ms` suave / `220 ms` duro:

1. **Política Base Analítica GTO/MDF + Mezcla Segura (*Safe Decision Blending*):** La defensa ante una apuesta parte de *Minimum Defense Frequency* ($\text{MDF} = \frac{\text{Pot}}{\text{Pot} + \text{Bet}}$, repartida entre los defensores) y los faroles del ratio $\frac{B}{\text{Pot} + 2B}$, solo si su EV estimado no es negativo. Cada estadística de `PerfilRival` (`Vpip`, `Pfr`, `Agresion`, `TasaFold`, `FoldAnteApuesta`, `Honestidad`, `TasaFarol`) se usa como $\text{prior} + \varepsilon\,(\text{observado} - \text{prior})$ con $\varepsilon = \varepsilon_{\max}\,\frac{n}{n + k}$, donde $n$ es `ManosObservadas` y $k$ es `EscalaMuestraConfianza`.
2. **Modulación Continua por Utilidad de Torneo (`o.Match`):** Con `IsFinalTable`, `QualifyingSpots` y `HandsRemaining` estima $U(x)$ = P(terminar entre los `N` primeros, o 1.º en la final) según la distancia en BB a cada rival y las manos que quedan. La presión es la prima de riesgo local de $U$, en $[-1, 1]$: positiva protege la ventaja y negativa busca varianza. Desplaza de forma continua los umbrales de apertura, *call*, *raise* y farol.
3. **Sub-régimen de Recta Final y Mesas Cortas / *Heads-Up*:** Con 3 o menos jugadores vivos se amplían los rangos (`AmplitudRangoShortHanded`); la ciega grande defiende más contra un único rival (`DefensaCiegasHeadsUp`); y con `HandsRemaining <= 8` la presión de torneo se amplifica mano a mano (`FactorRectaFinal`).
4. **Enumeración Exacta en River (y Turn en *Heads-Up*):** En river se enumera el rango ponderado de cada rival: exacto contra uno y, contra varios, combinando sus probabilidades marginales (sin remoción de cartas entre rivales). En turn *heads-up* se enumeran los 46 rivers contra todos los combos. El resto usa muestreo ponderado.

```mermaid
flowchart TD
    Start([🎬 GetAction o · marca de tiempo]) --> Valid{¿HoleCards >= 2?}
    Valid -->|No| SafeCall[📞 CALL Fallback]
    Valid -->|Sí| MatchCtx[🏆 Contexto o.Match<br/>IsFinalTable · QualifyingSpots · HandsRemaining<br/>Presión ICM + Sub-régimen Short-Handed / HU]

    MatchCtx --> Profile[🧠 PerfilRival Bayesiano<br/>VPIP · PFR · Agresión · Fold · Honestidad · Farol<br/>Radio explotativo ε según ManosObservadas]
    Profile --> Street{¿Calle Actual?}

    Street -->|Preflop| PreCurve[📐 Curva Preflop 6 Params<br/>sobre TablaRangoRivales 1M sims]
    PreCurve --> PreMC[🎲 Muestreo Ponderado Directo<br/>sin rejection sampling]
    PreMC --> Blend[⚖️ Política Base GTO/MDF<br/>+ Mezcla Segura ε-Exploit<br/>+ Modulación o.Match / HU]

    Street -->|Flop / Turn multiway| PostMC[🎲 Muestreo Ponderado Directo<br/>Buffers preasignados · 0 GC]
    PostMC --> Blend

    Street -->|River / Turn HU| ExactEval[🔬 Enumeración Exacta / Sistemática<br/>sobre rango ponderado · 0 varianza]
    ExactEval --> Blend

    Blend --> Legal{¿Acción Legal?<br/>CanRaise / ToCall}
    Legal -->|Sí| Emit([✅ Acción final])
    Legal -->|No| Fallback[🛡️ ToCall == 0 ? CALL : FOLD]
    Fallback --> Emit
    SafeCall --> Emit

    classDef startNode fill:#E8EAF6,stroke:#283593,stroke-width:2px,color:#1A237E
    classDef stepNode fill:#FFFFFF,stroke:#37474F,stroke-width:1.5px,color:#263238
    classDef exactNode fill:#E8F5E9,stroke:#2E7D32,stroke-width:2px,color:#1B5E20
    classDef decisionNode fill:#FFF8E1,stroke:#F57F17,stroke-width:2px,color:#E65100
    classDef safeNode fill:#E1F5FE,stroke:#0277BD,stroke-width:2px,color:#01579B

    class Start,Emit startNode
    class MatchCtx,Profile,PreCurve,PreMC,PostMC,Blend stepNode
    class ExactEval exactNode
    class Valid,Street,Legal decisionNode
    class SafeCall,Fallback safeNode
```

### 1.2. Evaluación Sin Presión GC y Muestreo Ponderado Directo

* **Cero *rejection sampling*:** Los 1326 combos se ponderan en una pasada (percentil en `TablaRangoRivales`, congelada con 1 000 000 simulaciones por mano canónica, por la verosimilitud de las acciones del rival) y se muestrean por inversión de la distribución acumulada con una sucesión cuasi-aleatoria. Un choque de cartas avanza al siguiente combo libre.
* **Cero asignaciones en bucles calientes:** Todos los buffers son de instancia y el valor, la conexión con el tablero y la enumeración de turn se calculan una vez por calle. La evaluación usa el `HandEvaluator` oficial de `AgentsPoker.Core.dll` v0.4.0 (`EvaluateSpan`, sin copias).
* **Reloj:** Corte suave de `175 ms` (`45 ms` en preflop) y corte duro de `220 ms`, con un máximo de 8 000 simulaciones.

## 2. Vector Paramétrico Compacto y Compresión Preflop

Para eliminar la maldición de la dimensionalidad del esquema previo (182 dimensiones con 338 proyecciones de orden), `ParametrosBase` se compacta a **28 parámetros continuos acotados** (una sola invariante en `Rangos.cs`).

### 2.1. Compresión Paramétrica de la Matriz Preflop (6 Hiperparámetros)

Las 169 fuerzas preflop $F(c_0, c_1)$ se calculan una sola vez, en el constructor, transformando la equidad base $E_{1\text{v}1}$ de `TablaRangoRivales`:

| Índice | Parámetro | Rango | Rol en la Curva Preflop |
|---:|---|---:|---|
| `0` | `PreflopEscala` | `[0.70, 1.35]` | Pendiente global sobre la equidad base $E_{1\text{v}1}$ |
| `1` | `PreflopSesgo` | `[-0.15, 0.15]` | Desplazamiento vertical de la curva |
| `2` | `PreflopCurvatura` | `[0.75, 1.40]` | Exponente $\gamma$ para separar manos *premium* de marginales |
| `3` | `BonusSuited` | `[0.00, 0.08]` | Prima para manos del mismo palo |
| `4` | `BonusPareja` | `[0.00, 0.10]` | Prima para parejas de mano |
| `5` | `BonusConectividad` | `[0.00, 0.06]` | Prima para conectores y manos con hasta 2 huecos |

### 2.2. Escalares Tácticos, GTO/MDF y Régimen de Torneo (22 Parámetros)

| Índices | Bloque Funcional | Cantidad | Parámetros Incluidos |
|---:|---|---:|---|
| `6..12` | **Umbrales Preflop Base** | `7` | `AperturaBase`, `AperturaPendientePos`, `TresBetBase`, `TresBetExtraSubida`, `CallSubidaBase`, `CallSubidaExtraSubida`, `EquidadMinTresBet` |
| `13..18` | **Postflop, Odds e Implied** | `6` | `PisoRaisePostflop`, `MargenRaiseNeutral`, `BluffCatchManiaco`, `BluffCatchAgresivo`, `ImpliedOddsFlop`, `ImpliedOddsTurn` |
| `19..22` | **GTO/MDF y Mezcla Segura** | `4` | `PesoMdfBase`, `RadioExploitMax` ($\varepsilon_{\max}$), `EscalaMuestraConfianza`, `FrecuenciaSemiBluffMdf` |
| `23..27` | **Utilidad `o.Match` y Recta Final / HU** | `5` | `SensibilidadIcmTopN`, `AgresionMesaFinal`, `FactorRectaFinal`, `AmplitudRangoShortHanded`, `DefensaCiegasHeadsUp` |

Invariantes duras en `Rangos.cs` (`RangosFI`): caja `[Min[i], Max[i]]` por parámetro y `TresBetBase >= CallSubidaBase + 0.02`.

## 3. Laboratorio de Entrenamiento (`Entrenamiento/` — Modo `solo-fi`)

El laboratorio solo contiene lo que mejora a los agentes. Por defecto entrena **`FI`** (`--modo solo-fi`) con **`PokerDaemon`**, **`jackpot`** y **`Archimago`** congelados (caja negra desde `Assembly-CSharp.dll`); `--modo conjunto` entrena también a `PokerDaemon`.

| Archivo | Responsabilidad |
|---|---|
| `Program.cs` | Opciones de línea de comandos y arranque |
| `Entrenador.cs` | Ciclos, validación, promoción, *Sigma Boost*, parada y certificación |
| `Arena.cs` | Lineups, mesas, reparto duplicado y fitness |
| `SepCma.cs` | Optimizador `sep-CMA-ES` |
| `Rangos.cs` | Caja e invariantes de cada agente |
| `AgentesEntrenables.cs` | Agentes entrenables y escritura de `// <AUTO-PESOS>` |
| `EstadoEntrenamiento.cs` | Estado reanudable y estadística pareada |
| `CargadorArchimago.cs` | Carga de `Archimago` como binario |

### 3.1. Pipeline `sep-CMA-ES`, *Duplicate Deals* y *Sigma Boost*

```mermaid
flowchart LR
    Init([⚙️ Inicio solo-fi<br/>28 params · λ = 13]) --> Gen[🧬 Generación sep-CMA-ES<br/>Muestreo en 0..1^28 + Reparar]
    Gen --> Dup[🃏 Arena con Duplicate Deals<br/>Mismos mazos rotando el asiento de FI]
    Dup --> Screen{📊 Fast Screen<br/>150 mesas/lineup<br/>¿z >= 1.2?}

    Screen -->|Sí| Confirm[🔬 Confirmación Ampliada<br/>600 mesas/lineup pareadas]
    Confirm --> Gate{¿z >= 2.0 y<br/>cero regresión < -2 SE?}
    Gate -->|Sí| Promote[🏆 Promover FI_camp<br/>Guardar estado.json]
    Gate -->|No| PlateauCheck

    Screen -->|No| PlateauCheck{¿4 ciclos sin<br/>promoción?}
    PlateauCheck -->|No| Gen
    PlateauCheck -->|Sí, primer bloqueo| Boost[🔄 Sigma Boost 1x<br/>Reinicio desde mejor campeón]
    Boost --> Gen
    PlateauCheck -->|Sí, tras Sigma Boost| Cert[✅ Certificación Semillas Vírgenes<br/>Reloj real + Validar -> escribir FI.cs]

    classDef initNode fill:#E8EAF6,stroke:#283593,stroke-width:2px,color:#1A237E
    classDef procNode fill:#FFFFFF,stroke:#37474F,stroke-width:1.5px,color:#263238
    classDef decNode fill:#FFF8E1,stroke:#F57F17,stroke-width:2px,color:#E65100
    classDef winNode fill:#E8F5E9,stroke:#2E7D32,stroke-width:2px,color:#1B5E20
    classDef boostNode fill:#E1F5FE,stroke:#0277BD,stroke-width:2px,color:#01579B

    class Init initNode
    class Gen,Dup,Confirm procNode
    class Screen,Gate,PlateauCheck decNode
    class Promote,Cert winNode
    class Boost boostNode
```

* **Reparto Duplicado (*Duplicate Deals* / Rotación de Asientos):** Cada mazo se repite rotando la mesa completa, de modo que `FI` juega las cartas de cada asiento (3 rotaciones al entrenar, todas al validar). El `SE` se agrupa por mazo porque las mesas de un bloque no son independientes. En 600 mesas/lineup el `SE` de la tasa propia bajó a 0.85–0.88 del independiente; el de la diferencia pareada no cambió (1.02), porque campeón y candidato ya compartían mesas.
* **Promoción en Dos Etapas:** Al cierre de ciclo se corre *Fast Screen* (`150` mesas/lineup). Si `z >= 1.2`, el entrenador amplía automáticamente a `600` mesas/lineup y promueve solo si `z >= 2.0` pareado y ningún lineup cae por debajo de `-2 SE` respecto al baseline.
* **Reinicio Controlado Anti-Meseta (*Sigma Boost*):** Antes de detener definitivamente la corrida tras 4 ciclos sin promoción, se ejecuta **1 reinicio controlado** desde el mejor campeón con paso `0.25` (inicial: `0.15`). La segunda meseta de 4 ciclos es definitiva.

### 3.2. Lineups de Entrenamiento, Validación y Mesa Final contra `Archimago`

* **Entrenamiento:** Conserva los 9 lineups heterogéneos de `Entrenamiento/Arena.cs` (incluyendo `MesaFinal_Real` y `MesaFinal_Dura` contra `Archimago` con `IsFinalTable = true`). El 25% de las mesas son cortas: de 4–5 jugadores o, en el 30% de ellas, de 2–3, para que `AmplitudRangoShortHanded` y `DefensaCiegasHeadsUp` tengan señal. A `Archimago` nunca se le quita el asiento.
* **Validación y Certificación (7 lineups):** A los 6 lineups vigentes (`Repo`, `Ajenos`, `Rivales reales`, `Integrados`, `Espejo`, `MesaFinal_Boss`) se suma **`MesaFinal_Corta (Archimago+PDbase+JP)`** (mesa final de 4 jugadores), que mide la recta final en mesa corta.

## 4. Comandos de Compilación, Verificación y Entrenamiento

Ejecutar desde la carpeta `Fi/` (requiere `.NET 9 SDK` y `Entrenamiento/rivales/boss/Assembly-CSharp.dll` presente):

```bash
# 1. Compilar la solución en Release
dotnet build AgentsPoker.Sdk.sln -c Release

# 2. Entrenar FI (Ctrl+C guarda; el mismo comando reanuda; --reiniciar empieza de cero)
bash entrenar.sh --modo solo-fi

# 3. Benchmark oficial con reloj real (1000 ms) y simulación de mesa final
bash run.sh bench --agent FI --builtin 'Heuristic*5' --matches 100
```

En Windows, sustituir `bash entrenar.sh` por `.\entrenar.cmd` y `bash run.sh` por `.\run.cmd`.

## 5. Referencia de Baseline y Métricas Objetivo

### 5.1. Corrida Previa (182 Parámetros) y Objetivos

Valores de referencia de la corrida previa (4 ciclos, 182 parámetros, `MESETA 4/4`; su informe está en el historial de git, commit `5d53869`):

| Lineup de Validación | Baseline Previo (`Clasif%`) | Baseline Previo (`Gana%`) | Objetivo `FI` v0.4.0 |
|---|---:|---:|---|
| `Repo (MiAgente+Rival+JP+Heur2)` | `76.0%` | `31.3%` | Mantener o superar (`>= -2 SE`) |
| `Ajenos (JPviejo+FIdegradado+Heur+Station+Raiser)` | `74.7%` | `34.0%` | Mantener o superar (`>= -2 SE`) |
| `Rivales reales (PDbase+JP2+Heur+Station)` | `60.7%` | `32.7%` | Superar (`> 63%`) |
| `Integrados (Heur5)` | `70.0%` | `31.3%` | Mantener o superar (`>= -2 SE`) |
| `Espejo (FIbase2+PDbase+JP+Heur)` | `52.0%` | `22.7%` | Superar (`> 55%`) |
| `MesaFinal_Boss (Archimago+PDbase+JP+Heur2)` | `26.7%` (`Gana%`) | `26.7%` (`65.3%` Top-3) | **Superar `30%+` `Gana%`** |
| `MesaFinal_Corta (Archimago+PDbase+JP)` *(nuevo)* | *Medir al certificar* | *Medir al certificar* | Superar base de azar (`> 25%` en 4J / `> 50%` en HU) |
| **Media Global** | **`60.0%`** | — | **Promoción certificada (`z >= 2.0` val, `z >= 1.0` cert)** |

### 5.2. Baseline Inicial de 28 Parámetros frente al Agente de 182

Comparación pareada con reparto duplicado: 600 mesas/lineup, `FI` con 180 simulaciones fijas y semillas no usadas para calibrar. En ambos casos `FI_base` es el agente de 182 parámetros. Es el punto de partida del entrenamiento, no una certificación.

| Lineup de Validación | `Clasif%` 182 | `Clasif%` 28 | Diferencia ± SE |
|---|---:|---:|---:|
| `Repo` | `64.7%` | `68.0%` | `+3.3 ± 1.6` |
| `Ajenos` | `75.3%` | `74.3%` | `-1.0 ± 1.6` |
| `Rivales reales` | `64.7%` | `65.8%` | `+1.2 ± 1.7` |
| `Integrados` | `65.8%` | `68.8%` | `+3.0 ± 1.6` |
| `Espejo` | `50.3%` | `54.2%` | `+3.8 ± 2.2` |
| `MesaFinal_Boss` (`Clasif%` = `Gana%`) | `23.3%` | `29.2%` | `+5.8 ± 2.0` |
| `MesaFinal_Corta` (`Clasif%` = `Gana%`) | `27.3%` | `34.2%` | `+6.8 ± 2.2` |
| **Media** | **`53.1%`** | **`56.4%`** | **`+3.3 ± 0.7`** |
