# FI — Agente Autónomo Híbrido para Limit Texas Hold'em 6-Max (AgentsPoker SDK v0.3.0)

**`FI`** (`Agents/FI.cs`) es un agente competitivo de Inteligencia Artificial diseñado en **C# 9 / .NET Standard 2.1** para el torneo en vivo de **Limit Texas Hold'em 6-Max** sobre el motor **AgentsPoker.Core v0.3.0** (Arena en Unity/Mono con isomorfismo visual de los cuatro elementos: Fuego `♥`, Agua `♦`, Tierra `♣` y Aire `♠`, equivalente a [Elemental Poker Cards](https://www.thegamecrafter.com/games/elemental-poker-cards)). Su arquitectura combina principios formales de búsqueda adversaria y estados de creencia de Stuart Russell y Peter Norvig (*Artificial Intelligence: A Modern Approach*, 4.ª ed., 2022) con métodos de Diferencias Temporales, *Double Q-Learning* y trazas de elegibilidad holandesas de Richard S. Sutton y Andrew G. Barto (*Reinforcement Learning: An Introduction*, 2.ª ed.), junto con la literatura moderna de póker multijugador ([RLCard](https://github.com/brandonaltermatt/rlcard), [NoRegrets / Pluribus](https://github.com/conorarmstrong/pluribus), [Actor-Critic Multiplayer Poker](https://pmc.ncbi.nlm.nih.gov/articles/PMC9222241/)).

> **Nota (entrenamiento v2):** la red neuronal MLP `16 → 12 → 3` que se describe en varias partes de este documento (tabla de la sección 1, diagrama de la sección 2, ADR-01 y ADR-03) **fue retirada de `Agents/FI.cs`**: eran 243 de los 427 parámetros y solo aportaba un empujón pequeño a la decisión postflop. FI conserva ahora **182 parámetros** (169 fuerzas preflop + 13 umbrales tácticos). Las descripciones de la MLP se dejan como historia del diseño; el comportamiento vigente está en la sección 3.

## 1. Propósito Estratégico y Diferenciación Competitiva en el Torneo

A diferencia de los bots tradicionales diseñados para maximizar únicamente la ganancia asintótica en juegos de efectivo infinitos (`bb/100`), **`FI` resuelve el problema matemático real del torneo AgentsPoker**: clasificar sistemáticamente dentro del **Top 3 al cabo de 30 manos por mesa** (`TableMatch`, donde los stacks se reinician a `10 000` fichas en cada ronda eliminatoria y los empates se definen por `TieBreakRule.StackHistory`).

| Dimensión Crítica | Agente Heurístico / Plantilla Base (`MiAgente` / `Rival`) | Arquitectura Competitiva **`FI`** (`Agents/FI.cs`) |
| :--- | :--- | :--- |
| **Estrategia Preflop 6-Max** | Reglas fijas o simulación ciega sin distinguir posición ni *open-limp* | **Matriz Isomórfica 169 (`ParametrosBase[0..168]`)** con cero *open-limp*, apertura posicional escalonada ([PokerNews 6-Max LHE](https://www.pokernews.com/strategy/limit-holdem-preflop-strategy-42300.htm), [CountingOuts](https://www.countingouts.com/limit-holdem-rules-and-basic-strategy/)) y **Concepto de Brecha (*Gap Concept*)** ([PokerNews Gap Concept](https://www.pokernews.com/strategy/gap-concept-42261.htm)) |
| **Modelado de Oponentes** | Muestreo uniforme (asume que todos juegan el 100% de la baraja) | **Estado de Creencia Bayesiano (`Belief State`)** con suavizado de Laplace/Dirichlet en `OnHandEnd`, perfilando VPIP, Agresión y tasa de *fold* por `PlayerNames[seat]` ([How to Beat 6-Max](https://pokerbooks.lt/books/en/How-to-Beat-No-Limit-HoldEm-6-max-Cash-Games-Bill-billyjex-Vosti.pdf)) |
| **Evaluación Postflop** | Comparación estática `equity >= PotOdds` vulnerable a guerras de subidas | **Búsqueda de Quietud (*Quiescence Search*)** que proyecta el costo hasta el tope de 4 apuestas, suma **potencial dinámico de draws y proyectos *backdoor* (hasta `+9.0%`)** y pondera por **realización de equidad posicional (`IP` vs. `OOP`)** ([RiverOdds Math](https://riverodds.app/guides/), [Pot Odds](https://www.pokerstars.com/poker/learn/lesson/pot-odds/)) |
| **Aproximación Funcional RL** | Sin red de valor en hojas (vulnerable a truncamiento de subjuegos) | **Red Neuronal de Valor MLP (`16 → 12 → 3`)** en C# puro con pesos `static readonly` en `ParametrosBase` entrenados *offline* mediante **Double Q-Learning + Trazas Holandesas $\text{TD}(\lambda)$** ([NoRegrets Value Network](https://github.com/conorarmstrong/pluribus)) |
| **Gestión de Torneo (30 Manos)** | Juega idéntico en la mano 1 y en la mano 30 sin mirar la tabla | **Controlador de Supervivencia Top-3 e ICM** que activa la recta final desde la mano 16 (`o.HandNumber >= 16`), ajusta umbrales según zona segura (`enZonaSeguraFinal`) o necesidad de remontada (`necesitaRemontar`) y protege el desempate por `StackHistory` |
| **Rendimiento y Memoria en Mono** | Instancia arreglos nuevos en cada llamada a `EstimarEquity` (presión GC) | **Cero asignaciones en el bucle Monte Carlo** (buffers preasignados por instancia) y doble corte con `Stopwatch` (`175 ms` suave / `220 ms` duro, `0` timeouts y `0` errores) |

## 2. Fundamentación Teórica y Motor de Decisión en Tiempo Real

```mermaid
flowchart TD
    Start([🎬 Invocación GetAction o]) --> Init[⏱️ Iniciar Stopwatch & Validar Mano]
    Init --> CheckCards{¿HoleCards >= 2?}
    CheckCards -->|No| FallbackInit[📞 CALL Fallback]
    CheckCards -->|Sí| Torneo[🏆 Contexto de Torneo & ICM<br/>• Stacks y margen BB sobre burbuja Top-3<br/>• progresoMesa = Hand / 30<br/>• rectaFinal = Hand >= 16<br/>• enZonaSeguraFinal vs necesitaRemontar<br/>• posicionNorm & estoyEnPosicion]

    Torneo --> Belief[🧠 Lectura Oponentes & Belief State<br/>• Priors Laplace: VPIP, AF, TasaFold<br/>• Perfil del último agresor y foldRateMesa]

    Belief --> CheckStreet{¿Calle Preflop o Board vacío?}

    %% RAMA PREFLOP
    subgraph RamaPreflop["📐 Rama Preflop (Isomorfismo 169 + Brecha)"]
        PreflopMat["Matriz 169 Isomórfica<br/><i>fuerzaPreflop = ParametrosBase[clase]</i>"]
        PreflopMC["Monte Carlo Rápido 45 ms<br/><i>EstimarEquidadConBeliefState</i>"]
        CombPreflop["Fuerza Combinada<br/><i>0.62·Preflop + 0.38·EquidadMC</i>"]
        CheckFacingPre{¿IsFacingBet?}
        
        Apertura{¿Fuerza >= Umbral Apertura?}
        RaiseOpen["🚀 RAISE: Open-Raise / Robo"]
        FoldOpen["🛑 FOLD: Cero Open-Limp"]

        GapConcept{¿Fuerza >= Gap Umbral?}
        Raise3Bet["🚀 RAISE: 3-Bet Re-subida"]
        CallPre["📞 CALL: Pago por Odds"]
        FoldPre["🛑 FOLD: Retirada"]

        PreflopMat --> CombPreflop
        PreflopMC --> CombPreflop
        CombPreflop --> CheckFacingPre
        CheckFacingPre -->|No| Apertura
        Apertura -->|Sí| RaiseOpen
        Apertura -->|No| FoldOpen
        CheckFacingPre -->|Sí| GapConcept
        GapConcept -->|>= Umbral 3-Bet| Raise3Bet
        GapConcept -->|>= Umbral Call| CallPre
        GapConcept -->|< Umbral Call| FoldPre
    end

    %% RAMA POSTFLOP
    subgraph RamaPostflop["🔬 Rama Postflop (Quietud + EQR + MLP 16→12→3)"]
        Draws["🎯 Potencial Draws Dinámicos<br/><i>Ventana 5 cartas + Color (cap 0.09)</i>"]
        EQR["📊 Realización Equidad EQR<br/><i>IP: 1.04 | OOP: 0.89 a 0.96</i>"]
        MCPost["🎲 Monte Carlo Belief State<br/><i>Muestreo sin allocs (Stopwatch)</i>"]
        EquidadEf["📈 Equidad Efectiva<br/><i>Clamp01(MC · EQR + Draws)</i>"]
        
        Quietud["🛡️ Búsqueda de Quietud PotOdds<br/><i>Sobrecosto de Guerra hasta Cap 4 bets<br/>potOddsEfectivas = Costo / BoteEfectivo</i>"]

        MLP["🧠 Inferencia Red Neuronal MLP<br/><i>Entrada: x ∈ ℝ¹⁶ (estado, contexto, pot odds)<br/>Oculta: h = Tanh(W1·x + B1) ∈ ℝ¹²<br/>Salida: y = Tanh(W2·h + B2) ∈ ℝ³ (ΔFold, ΔCall, ΔRaise)</i>"]

        CheckFacingPost{¿IsFacingBet?}

        subgraph DecisionLimpia["Pozo Limpio (!IsFacingBet)"]
            CheckValRaise{¿Equidad + ImpulsoRaise >= Umbral?}
            RaisePostVal["🚀 RAISE: Apuesta por Valor"]
            CheckSteal{¿Conviene Steal Fold Equity?}
            RaisePostSteal["🚀 RAISE: Semi-Bluff / Robo"]
            CheckPostCheck["📞 CALL: Check / Pasar"]
            CheckValRaise -->|Sí| RaisePostVal
            CheckValRaise -->|No| CheckSteal
            CheckSteal -->|Sí| RaisePostSteal
            CheckSteal -->|No| CheckPostCheck
        end

        subgraph DecisionEnfrentando["Enfrentando Apuesta (IsFacingBet)"]
            CheckOddsCall{¿Equidad + ImpulsoCall >= PotOddsQuietud?}
            RaisePostRe["🚀 RAISE: Subida por Protección"]
            CallPostOdds["📞 CALL: Pago por Odds"]
            FoldPostOdds["🛑 FOLD: Retirada"]
            CheckOddsCall -->|Equidad Sobrada| RaisePostRe
            CheckOddsCall -->|Odds Favorables| CallPostOdds
            CheckOddsCall -->|Odds Insuficientes| FoldPostOdds
        end

        Draws --> EquidadEf
        EQR --> EquidadEf
        MCPost --> EquidadEf
        EquidadEf --> MLP
        Quietud --> MLP
        MLP --> CheckFacingPost
        CheckFacingPost -->|No| CheckValRaise
        CheckFacingPost -->|Sí| CheckOddsCall
    end

    CheckStreet -->|Sí| PreflopMat
    CheckStreet -->|Sí| PreflopMC
    CheckStreet -->|No| Draws
    CheckStreet -->|No| EQR
    CheckStreet -->|No| MCPost
    CheckStreet -->|No| Quietud

    %% SÍNTESIS Y FALLBACK SEGURO
    RaiseOpen --> ValidaLegal
    FoldOpen --> ValidaLegal
    Raise3Bet --> ValidaLegal
    CallPre --> ValidaLegal
    FoldPre --> ValidaLegal
    RaisePostVal --> ValidaLegal
    RaisePostSteal --> ValidaLegal
    CheckPostCheck --> ValidaLegal
    RaisePostRe --> ValidaLegal
    CallPostOdds --> ValidaLegal
    FoldPostOdds --> ValidaLegal

    ValidaLegal{¿Acción Legal en CanRaise / CanCall?}
    ValidaLegal -->|Sí| RetornaAccion([✅ Acción Ejecutada])
    ValidaLegal -->|No| FallbackSafe[🛡️ Fallback Seguro: ToCall == 0 ? CALL : FOLD]
    FallbackSafe --> RetornaAccion
    FallbackInit --> RetornaAccion

    classDef startNode fill:#E8EAF6,stroke:#283593,stroke-width:2px,color:#1A237E;
    classDef stepNode fill:#FFFFFF,stroke:#37474F,stroke-width:1px,color:#263238;
    classDef decisionNode fill:#FFF8E1,stroke:#F57F17,stroke-width:2px,color:#E65100;
    classDef raiseAction fill:#E8F5E9,stroke:#2E7D32,stroke-width:2px,color:#1B5E20;
    classDef callAction fill:#E1F5FE,stroke:#0277BD,stroke-width:2px,color:#01579B;
    classDef foldAction fill:#FFEBEE,stroke:#C62828,stroke-width:2px,color:#B71C1C;

    class Start,RetornaAccion startNode;
    class Init,Torneo,Belief,PreflopMat,PreflopMC,CombPreflop,Draws,EQR,MCPost,EquidadEf,Quietud,MLP,FallbackSafe,FallbackInit stepNode;
    class CheckCards,CheckStreet,CheckFacingPre,Apertura,GapConcept,CheckFacingPost,CheckValRaise,CheckSteal,CheckOddsCall,ValidaLegal decisionNode;
    class RaiseOpen,Raise3Bet,RaisePostVal,RaisePostSteal,RaisePostRe raiseAction;
    class CallPre,CheckPostCheck,CallPostOdds callAction;
    class FoldOpen,FoldPre,FoldPostOdds foldAction;
```

### 2.1. Isomorfismo de Palos, Prohibición de *Open-Limp* y Concepto de Brecha

En Limit Texas Hold'em clásico de cuatro palos simétricos, las $4! = 24$ permutaciones de los palos (representados visualmente en la Arena como Fuego, Agua, Tierra y Aire) son estratégicamente isomórficas ([Elemental Poker Cards](https://www.thegamecrafter.com/games/elemental-poker-cards), [RLCard](https://github.com/brandonaltermatt/rlcard)). `FI.IndiceMatriz169(c0, c1)` proyecta cualquier par de cartas privadas sobre la matriz $13 \times 13$ dentro de `ParametrosBase[0..168]`, ubicando las parejas de mano ($6$ combinaciones cada una) en la diagonal principal, las manos *suited* ($4$ combinaciones) en el triángulo superior y las manos *offsuit* ($12$ combinaciones) en el triángulo inferior ([RiverOdds Math](https://riverodds.app/guides/)).

Siguiendo la teoría de equilibrio en 6-Max corroborada por *Pluribus* ([Superhuman AI for multiplayer poker](https://www.ovid.com/journals/scie/pdf/10.1126/science.aay2400~superhuman-ai-for-multiplayer-poker)) y las guías estratégicas de Limit Hold'em ([PokerNews 6-Max LHE](https://www.pokernews.com/strategy/limit-holdem-preflop-strategy-42300.htm), [CountingOuts](https://www.countingouts.com/limit-holdem-rules-and-basic-strategy/)):
1. **Cero *Open-Limp*:** Cuando nadie ha subido antes, cualquier mano que supere el umbral posicional (`umbralApertura`) entra al bote exclusivamente mediante `ActionType.RAISE` para capturar las ciegas o tomar la iniciativa postflop.
2. **Concepto de Brecha (*Gap Concept*):** Cuando un rival ya ha abierto o re-subido (`o.BetsThisStreet >= 2`), `FI` exige un umbral superior (`umbralCallSubida` y `umbral3Bet`) modulado dinámicamente por el perfil bayesiano del agresor (`vpipAgresor` y `agresionAgresor`) ([PokerNews Gap Concept](https://www.pokernews.com/strategy/gap-concept-42261.htm)).

### 2.2. Actualización Bayesiana del Estado de Creencia (`Belief State`) en 30 Manos

En la formulación de juegos parcialmente observables de Russell y Norvig (*AIMA*, 2022), el agente mantiene un **estado de creencia (*belief state*)** sobre los estados ocultos del entorno (las cartas privadas de los oponentes) que se actualiza tras cada acción observada. Dado que cada mesa del torneo dura únicamente **30 manos** y crea una instancia nueva del agente, los estimadores frecuentistas puros sufren de varianza extrema en las primeras 10 manos. `FI` resuelve este problema mediante estimadores bayesianos con priors conjugados Beta-Binomiales (suavizado de Laplace/Dirichlet) calibrados al equilibrio de 6-Max ([TwoPlusTwo LHE FAQ](https://forumserver.twoplustwo.com/17/micro-small-stakes-limit/official-faq-everybody-read-951215/), [Range Craft Lexicon](https://www.rangecraftpoker.com/en/help-center/poker-tools-poker-lexicon)):

$$\widehat{\text{VPIP}}_i = \frac{c_{\text{vpip}, i} + 1.68}{n_i + 6.0}, \quad \widehat{\text{AF}}_i = \frac{c_{\text{raise}, i} + 2.56}{a_i + 8.0}, \quad \widehat{\text{Fold}}_i = \frac{c_{\text{fold}, i} + 2.28}{a_i + 6.0}$$

Durante las simulaciones de Monte Carlo en `EstimarEquidadConBeliefState`, `FI` utiliza `_lecturasActivos[r]` junto con la tabla de percentiles preflop (`PercentilPreflop169`) y el historial de apuestas (`PusoFichasPreflop`, `SubioPreflop`, agresiones postflop) para ponderar y filtrar manos improbables en el rango de rivales cerrados o agresores.

### 2.3. Búsqueda de Quietud (*Quiescence Search*), Proyectos *Backdoor* y Realización de Equidad

Truncar la evaluación de una calle a profundidad cero comparando la equidad estática contra `o.PotOdds` cuando aún quedan subidas abiertas antes del tope (`o.BetsThisStreet < o.MaxBetsPerStreet`) provoca el **efecto horizonte (*horizon effect*)** descrito por Russell y Norvig: el agente paga una apuesta pequeña ignorando que un oponente agresivo detrás re-subirá a 2, 3 o 4 apuestas. El motor en `GetAction` extiende la evaluación proyectando el sobrecosto de quietud ante posibles re-subidas en función de `apuestasRestantesCap` y `agresionAgresor`:

$$\text{PotOdds}_{\text{Quietud}} = \frac{\text{ToCall} + \Delta_{\text{Quietud}}}{\text{Pot} + \text{ToCall} + \Delta_{\text{Quietud}}}, \quad \Delta_{\text{Quietud}} = 0.35 \cdot \text{BetSize} \cdot P(\text{ReRaise} \mid \widehat{\text{AF}}) \cdot \min(2, 4 - \text{BetsThisStreet})$$

Simultáneamente, el motor evalúa dinámicamente el potencial de proyectos y *backdoors* en `GetAction` (ventana deslizante de 5 rangos para proyectos de escalera de hasta `+3.2%` en flop / `+1.8%` en turn / `+1.6%` backdoor, y proyectos de color de hasta `+3.5%` en flop / `+2.0%` en turn, acotados a un tope de `+9.0%`), modulados por el multiplicador de **realización de equidad posicional (`EQR`)** (`1.04` en posición frente a `0.89–0.96` fuera de posición) ([RiverOdds Math](https://riverodds.app/guides/), [Implied Odds Guide](https://www.888poker.com/magazine/strategy/implied-odds-beginners-guide)).

## 3. Entrenamiento v2: convergente, acotado y sin sobreajuste

### 3.1. Por qué se reemplazó el entrenamiento anterior

La co-evolución anterior (ES + Adam sobre los 427 parámetros, incluida la MLP, `--auto` + `entrenar-auto.ps1`) **sobreajustó**. Un cribado de las 22 versiones históricas de `FI.cs` (`entrenamiento-v2/cribado_versiones.csv`) muestra que las versiones entrenadas solo ganan en el ecosistema donde se entrenaron (jackpot×3 + Random×2) y pierden 8–15 puntos de Clasif% frente a los pesos hechos a mano (`b718a6b`) en mesas con agentes integrados y del repo. Hubo cuatro causas:

1. Rivales endogámicos: solo había clones de FI y jackpot más un poco de Random, sin agentes integrados.
2. Un filtro de promoción de 40 mesas con z ≥ 1.28 (≈10 % de falsos positivos) se aplicó unas 2 600 veces y dejó 300 promociones, prácticamente las que daría el azar.
3. La validación usaba siempre la semilla 9001 y la puntuación mezclaba FI con jackpot.
4. Los parámetros no tenían límites: la tabla preflop perdió el orden (AA quedó en el puesto 108 de 169) y los umbrales salieron de rango.

### 3.2. Cómo funciona el entrenamiento v2 (`Entrenamiento/EntrenadorV2.cs`)

| Pieza | Archivo | Qué hace |
|---|---|---|
| Rangos | `Rangos.cs` | Pone un rango con sentido a cada uno de los **182 parámetros** (FI ya no tiene red neuronal). Preflop en [0,1] a ±0.10 del valor hecho a mano, con orden obligatorio (parejas, suited ≥ offsuit, kickers). 13 umbrales tácticos con rango propio. |
| Optimizador | `SepCma.cs` | sep-CMA-ES en el espacio normalizado; cada muestra se recorta y se repara. |
| Mesas | `Arena.cs` | Todos los candidatos juegan las mismas mesas (números aleatorios comunes). Entrena contra `jackpot` (congelado) + Heuristic/Station/Raiser/Random + autojuego controlado (el FI original, siempre fijo, y el campeón actual, que solo cambia al promover). Valida contra MiAgente, Rival, un jackpot viejo y un FI degradado, que nunca aparecen al entrenar. |
| Convergencia | `EntrenadorV2.cs` | Se organiza en ciclos de ~20 min. Valida comparando, en las mismas mesas y con semillas nuevas, al candidato contra el campeón y contra el **baseline fijo**. Promueve si z ≥ 2 y ningún lineup queda peor que el baseline. Para tras 4 ciclos sin mejora, cuando el paso del optimizador baja de 0.02, ante sobreajuste (z ≤ −2 dos veces → rollback) o al llegar al techo de horas. |
| Certificación | `EntrenadorV2.cs` | Al final enfrenta campeón y baseline con el reloj real de FI y semillas nunca usadas. Solo escribe el campeón en `Agents/FI.cs` si le gana al baseline con z ≥ 1.0; ante la duda se queda el FI original. |
| Informe | `Informe.cs` | Escribe `entrenamiento-v2/historial.csv`, `resumen_final.md` y `prompt_claude_word.md`, un prompt listo para que Claude en Word actualice el informe. |

Todo el estado se guarda en `entrenamiento-v2/estado.json` tras cada generación. Si el proceso se corta, el mismo comando lo reanuda.

### 3.3. Entrenar toda la noche en un Codespace

```bash
# 1. Crear el Codespace (4 núcleos, 4 h de tolerancia a inactividad; revisa antes tu cupo en github.com/settings/billing)
gh codespace create -r Kapum357/AI-RL -b master -m standardLinux32gb --idle-timeout 240m
# 2. En la terminal de VS Code del Codespace:
bash Fi/entrenar-noche.sh            # techo de 11 h (el Codespace vive como máximo 12 h)
```

El script compila, entrena hasta converger, hace commit y push al final de cada ciclo, e imprime un latido por minuto. La salida de terminal reinicia el contador de inactividad. Si el Codespace se apaga, ábrelo de nuevo y corre el mismo comando: continúa donde quedó.

Pruebas locales rápidas: `bash entrenar.sh 30` (lab A/B) o `dotnet run -c Release --project Entrenamiento -- --v2 --horas 0.3`.

## 4. Modelo de Seguridad Operacional, Resiliencia y ADRs

### Decisiones Arquitectónicas Clave (ADRs en 4 Cuadrantes)

| ID | Decisión Arquitectónica | Contexto y Alternativas Descartadas | Consecuencias e Impacto Medible |
| :--- | :--- | :--- | :--- |
| **ADR-01** | **Inferencia MLP en C# puro con pesos `static readonly` frente a modelo `.onnx` externo** | El SDK documenta que el `SentisWrapper` para `.onnx` aún no está habilitado en la Arena de Unity y que leer archivos en torneo está prohibido. | Garantiza **100% de compatibilidad** el día del torneo con latencia de inferencia $< 0.02\text{ ms}$ y cero dependencias externas. |
| **ADR-02** | **Preasignación de buffers por instancia frente a asignaciones por simulación** | La plantilla `MiAgente.cs` ejecuta `new bool[52]`, `new int[52]` y `new Card[5]` en cada llamada, generando presión sobre el recolector de basura (GC) de Mono. | `FI` reutiliza `_cartasUsadas`, `_mazoDisponible` y `_boardSimulado` como campos de instancia, logrando **0 bytes alojados por iteración** y estabilidad de latencia (`ms máx < 220 ms`). |
| **ADR-03** | **Búsqueda de Quietud + Red de Valor frente a MCCFR crudo sin red** | La evidencia experimental de *NoRegrets* ([GitHub NoRegrets](https://github.com/conorarmstrong/pluribus)) demuestra que truncar búsquedas en presupuestos cortos sin una red de valor degrada el rendimiento hasta en $-328\text{ mbb/g}$. | Combinar el cálculo de quietud hasta el Cap de 4 apuestas con la Red de Valor MLP `16 → 12 → 3` estabiliza las decisiones en calles tempranas. |
| **ADR-04** | **Controlador de Supervivencia Top-3 y protección de `StackHistory`** | En rondas de 30 manos donde avanzan los 3 primeros y los empates se dirimen por quién tuvo más fichas más recientemente (`TieBreakRule.StackHistory`), arriesgar el stack en la recta final (`o.HandNumber >= 16`) teniendo ventaja cómoda sobre la burbuja es subóptimo. | Incrementa directamente el porcentaje de clasificación (`Clasif%`) en `TableMatch` y torneos de eliminación por rondas. |

### Auditoría Forense contra el Validador `AgentLoader.cs`

El cargador del torneo (`tools/AgentsPoker.Sim/AgentLoader.cs`) inspecciona el código fuente buscando 14 cadenas prohibidas (`System.IO`, `File.`, `Directory.`, `System.Net`, `HttpClient`, `Socket`, `new Thread`, `Thread.Sleep`, `Task.Run`, `Parallel.`, `Process.`, `Environment.Exit`, `System.Reflection`, `Console.ReadLine`) incluso si aparecen dentro de comentarios. **`Agents/FI.cs` ha sido verificado programáticamente con 0 coincidencias en las 14 subcadenas**, 0 variables `static` mutables y 100% de adherencia a `LanguageVersion.CSharp9` + `.NET Standard 2.1`.

## 5. Guía Rápida de Instalación, Entrenamiento y Verificación pre-Entrega

1. **Ubicar los archivos en el SDK:**
   - Copia `FI.cs` dentro de `Kit_AgentsPoker_SDK/Agents/FI.cs`.
   - Copia `Program.cs` dentro de `Kit_AgentsPoker_SDK/Entrenamiento/Program.cs`.
2. **Verificar compilación estricta y ausencia de advertencias (C# 9 / .NET Standard 2.1):**
   ```powershell
   .\run.cmd check Agents\FI.cs
   .\run.cmd list
   ```
3. **Ejecutar el laboratorio de entrenamiento RL y validación (`bb/100` y `Clasif%` Top-3):**
   ```powershell
   .\entrenar.cmd 300
   ```
4. **Ejecutar el banco de pruebas oficial con el timeout real del torneo (`1000 ms`) frente al Jefe Final *"Archimago"*:**
   ```powershell
   .\run.cmd bench --agent FI --builtin Heuristic*5 --matches 200
   ```
5. **Simular el torneo completo en formato bracket hasta la Mesa Final:**
   ```powershell
   .\run.cmd tournament --all --builtin Heuristic*3 --builtin Station*2 --builtin Raiser --seed 42
   ```
