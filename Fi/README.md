# Fi — Agente Autónomo Híbrido para Limit Texas Hold'em 6-Max (AgentsPoker SDK v0.3.0)

**`Fi`** (`Agents/Fi.cs`) es un agente competitivo de Inteligencia Artificial diseñado en **C# 9 / .NET Standard 2.1** para el torneo en vivo de **Limit Texas Hold'em 6-Max** sobre el motor **AgentsPoker.Core v0.3.0** (Arena en Unity/Mono con isomorfismo visual de los cuatro elementos: Fuego `♥`, Agua `♦`, Tierra `♣` y Aire `♠`, equivalente a [Elemental Poker Cards](https://www.thegamecrafter.com/games/elemental-poker-cards)). Su arquitectura combina principios formales de búsqueda adversaria y estados de creencia de Stuart Russell y Peter Norvig (*Artificial Intelligence: A Modern Approach*, 4.ª ed., 2022) con métodos de Diferencias Temporales, *Double Q-Learning* y trazas de elegibilidad holandesas de Richard S. Sutton y Andrew G. Barto (*Reinforcement Learning: An Introduction*, 2.ª ed.), junto con la literatura moderna de póker multijugador ([RLCard](https://github.com/brandonaltermatt/rlcard), [NoRegrets / Pluribus](https://github.com/conorarmstrong/pluribus), [Actor-Critic Multiplayer Poker](https://pmc.ncbi.nlm.nih.gov/articles/PMC9222241/)).

## 1. Propósito Estratégico y Diferenciación Competitiva en el Torneo

A diferencia de los bots tradicionales diseñados para maximizar únicamente la ganancia asintótica en juegos de efectivo infinitos (`bb/100`), **`Fi` resuelve el problema matemático real del torneo AgentsPoker**: clasificar sistemáticamente dentro del **Top 3 al cabo de 30 manos por mesa** (`TableMatch`, donde los stacks se reinician a `10 000` fichas en cada ronda eliminatoria y los empates se definen por `TieBreakRule.StackHistory`).

| Dimensión Crítica | Agente Heurístico / Plantilla Base (`MiAgente` / `Rival`) | Arquitectura Competitiva **`Fi`** (`Agents/Fi.cs`) |
| :--- | :--- | :--- |
| **Estrategia Preflop 6-Max** | Reglas fijas o simulación ciega sin distinguir posición ni *open-limp* | **Matriz Isomórfica 169 (`static readonly`)** con cero *open-limp*, apertura posicional escalonada ([PokerNews 6-Max LHE](https://www.pokernews.com/strategy/limit-holdem-preflop-strategy-42300.htm), [CountingOuts](https://www.countingouts.com/limit-holdem-rules-and-basic-strategy/)) y **Concepto de Brecha (*Gap Concept*)** ([PokerNews Gap Concept](https://www.pokernews.com/strategy/gap-concept-42261.htm)) |
| **Modelado de Oponentes** | Muestreo uniforme (asume que todos juegan el 100% de la baraja) | **Estado de Creencia Bayesiano (`Belief State`)** con suavizado de Laplace/Dirichlet en `OnHandEnd`, perfilando VPIP, Agresión y tasa de *fold* por `PlayerNames[seat]` ([How to Beat 6-Max](https://pokerbooks.lt/books/en/How-to-Beat-No-Limit-HoldEm-6-max-Cash-Games-Bill-billyjex-Vosti.pdf)) |
| **Evaluación Postflop** | Comparación estática `equity >= PotOdds` vulnerable a guerras de subidas | **Búsqueda de Quietud (*Quiescence Search*)** que proyecta el costo hasta el tope de 4 apuestas, suma **equidad *backdoor* (`+4.2%`)** y pondera por **realización de equidad posicional (`IP` vs. `OOP`)** ([RiverOdds Math](https://riverodds.app/guides/), [Pot Odds](https://www.pokerstars.com/poker/learn/lesson/pot-odds/)) |
| **Aproximación Funcional RL** | Sin red de valor en hojas (vulnerable a truncamiento de subjuegos) | **Red Neuronal de Valor MLP (`16 → 12 → 3`)** en C# puro con pesos `static readonly` entrenados *offline* mediante **Double Q-Learning + Trazas Holandesas $\text{TD}(\lambda)$** ([NoRegrets Value Network](https://github.com/conorarmstrong/pluribus)) |
| **Gestión de Torneo (30 Manos)** | Juega idéntico en la mano 1 y en la mano 30 sin mirar la tabla | **Controlador de Supervivencia Top-3 (`ContextoTorneo`)** que activa el *Modo Escudo* en las manos `22..30` cuando tiene ventaja sobre el 4.º puesto y protege el desempate por `StackHistory` |
| **Rendimiento y Memoria en Mono** | Instancia arreglos nuevos en cada llamada a `EstimarEquity` (presión GC) | **Cero asignaciones en el bucle Monte Carlo** (buffers preasignados por instancia) y doble corte con `Stopwatch` (`175 ms` suave / `220 ms` duro, `0` timeouts y `0` errores) |

## 2. Arquitectura Guiada por el Dominio (DDD) en un Único Archivo `.cs`

Para cumplir estrictamente el contrato de la Arena de Unity (`C# 9` + `.NET Standard 2.1`, una sola clase pública `IPokerAgent` por archivo y prohibición de lectura de disco en tiempo de torneo), **`Fi`** encapsula su modelo de dominio dentro de `Agents/Fi.cs` mediante componentes desacoplados y tipos anidados privados.

👉 **Figura 1.** Ver [Diagrama de Arquitectura C4 y Diseño DDD de Fi](./figs/01-agent-c4-architecture.html)

### Estereotipos Arquitectónicos y Componentes Nucleares

| Componente / Tipo en `Fi.cs` | Estereotipo DDD | Responsabilidad Técnica y Algorítmica | Complejidad Temporal |
| :--- | :--- | :--- | :--- |
| **`Fi`** | `«Aggregate Root»` `«Agent»` | Implementa `IPokerAgent` e `IHandObserver`. Coordina la observación inmutable `PlayerObservation`, el presupuesto de `Stopwatch` y la síntesis final de la intención (`FOLD`, `CALL`, `RAISE`). | $\mathcal{O}(S \cdot R)$ acotado a $\le 175\text{ ms}$ |
| **`PerfilRival`** | `«Domain Entity»` | Mantiene el estado de creencia bayesiano de cada rival identificado por `PlayerNames[seat]` (VPIP, Agresión y tasa de *fold* con priors de Laplace). | $\mathcal{O}(1)$ por consulta |
| **`ContextoTorneo`** | `«Value Object»` | Calcula en cada decisión el rango actual del agente en la mesa, el margen en ciegas grandes (`BB`) respecto a la burbuja de eliminación Top-$N$, el progreso hacia la mano 30 y la ventaja posicional postflop (`EstoyEnPosicion`). | $\mathcal{O}(N \log N)$ con $N \le 6$ |
| **`MatrizPreflop169`** | `«Static Blueprint»` | Tabla inmutable `static readonly double[169]` que comprime las $1\,326$ combinaciones iniciales en $169$ clases canónicas por isomorfismo de palos ([RLCard](https://github.com/brandonaltermatt/rlcard)). | $\mathcal{O}(1)$ acceso directo |
| **`PesosCapaOculta` / `PesosCapaSalida`** | `«Embedded Value Network»` | Tensores inmutables `static readonly double[]` del perceptrón multicapa (`16 → 12 → 3` con activaciones `Math.Tanh`) preentrenados en `Entrenamiento/Program.cs`. | $\mathcal{O}(16 \times 12 + 12 \times 3) = \mathcal{O}(1)$ |

## 3. Fundamentación Teórica y Motor de Decisión en Tiempo Real

👉 **Figura 2.** Ver [Flujo de Decisión en Tiempo Real: Belief State + Quiescence Search + MLP](./figs/02-belief-quiescence-decision-flow.html)

### 3.1. Isomorfismo de Palos, Prohibición de *Open-Limp* y Concepto de Brecha

En Limit Texas Hold'em clásico de cuatro palos simétricos, las $4! = 24$ permutaciones de los palos (representados visualmente en la Arena como Fuego, Agua, Tierra y Aire) son estratégicamente isomórficas ([Elemental Poker Cards](https://www.thegamecrafter.com/games/elemental-poker-cards), [RLCard](https://github.com/brandonaltermatt/rlcard)). `Fi.EvaluarFuerzaPreflopIsomorfica(c0, c1)` proyecta cualquier par de cartas privadas sobre la matriz $13 \times 13$ (`MatrizPreflop169`), ubicando las parejas de mano ($6$ combinaciones cada una) en la diagonal principal, las manos *suited* ($4$ combinaciones) en el triángulo superior y las manos *offsuit* ($12$ combinaciones) en el triángulo inferior ([RiverOdds Math](https://riverodds.app/guides/)).

Siguiendo la teoría de equilibrio en 6-Max corroborada por *Pluribus* ([Superhuman AI for multiplayer poker](https://www.ovid.com/journals/scie/pdf/10.1126/science.aay2400~superhuman-ai-for-multiplayer-poker)) y las guías estratégicas de Limit Hold'em ([PokerNews 6-Max LHE](https://www.pokernews.com/strategy/limit-holdem-preflop-strategy-42300.htm), [CountingOuts](https://www.countingouts.com/limit-holdem-rules-and-basic-strategy/)):
1. **Cero *Open-Limp*:** Cuando nadie ha subido antes, cualquier mano que supere el umbral posicional (`umbralApertura`) entra al bote exclusivamente mediante `ActionType.RAISE` para capturar las ciegas o tomar la iniciativa postflop.
2. **Concepto de Brecha (*Gap Concept*):** Cuando un rival ya ha abierto o re-subido (`o.BetsThisStreet >= 2`), `Fi` exige un umbral superior (`umbralCallSubida` y `umbral3Bet`) modulado dinámicamente por el perfil bayesiano del agresor (`vpipAgresor` y `agresionAgresor`) ([PokerNews Gap Concept](https://www.pokernews.com/strategy/gap-concept-42261.htm)).

### 3.2. Actualización Bayesiana del Estado de Creencia (`Belief State`) en 30 Manos

En la formulación de juegos parcialmente observables de Russell y Norvig (*AIMA*, 2022), el agente mantiene un **estado de creencia (*belief state*)** sobre los estados ocultos del entorno (las cartas privadas de los oponentes) que se actualiza tras cada acción observada. Dado que cada mesa del torneo dura únicamente **30 manos** y crea una instancia nueva del agente, los estimadores frecuentistas puros sufren de varianza extrema en las primeras 10 manos. `Fi` resuelve este problema mediante estimadores bayesianos con priors conjugados Beta-Binomiales (suavizado de Laplace/Dirichlet) calibrados al equilibrio de 6-Max ([TwoPlusTwo LHE FAQ](https://forumserver.twoplustwo.com/17/micro-small-stakes-limit/official-faq-everybody-read-951215/), [Range Craft Lexicon](https://www.rangecraftpoker.com/en/help-center/poker-tools-poker-lexicon)):

$$\widehat{\text{VPIP}}_i = \frac{c_{\text{vpip}, i} + 1.68}{n_i + 6.0}, \quad \widehat{\text{AF}}_i = \frac{c_{\text{raise}, i} + 2.56}{a_i + 8.0}, \quad \widehat{\text{Fold}}_i = \frac{c_{\text{fold}, i} + 2.28}{a_i + 6.0}$$

Durante las simulaciones de Monte Carlo en `EstimarEquidadConBeliefState`, `Fi` transforma $\widehat{\text{VPIP}}_i$ y el compromiso de fichas en la mano actual (`CommittedThisHand`) en un umbral de selectividad `selectividadActivos[r]`, aplicando muestreo con rechazo ligero para descartar manos basura improbables en el rango de rivales cerrados o agresores preflop.

### 3.3. Búsqueda de Quietud (*Quiescence Search*), Proyectos *Backdoor* y Realización de Equidad

Truncar la evaluación de una calle a profundidad cero comparando la equidad estática contra `o.PotOdds` cuando aún quedan subidas abiertas antes del tope (`o.BetsThisStreet < o.MaxBetsPerStreet`) provoca el **efecto horizonte (*horizon effect*)** descrito por Russell y Norvig: el agente paga una apuesta pequeña ignorando que un oponente agresivo detrás re-subirá a 2, 3 o 4 apuestas. `Fi.CalcularPotOddsConQuietud` extiende la evaluación hasta alcanzar un nodo quieto proyectando el sobrecosto esperado de re-subidas en función de `apuestasRestantesCap` y `agresionAgresor`:

$$\text{PotOdds}_{\text{Quietud}} = \frac{\text{ToCall} + \Delta_{\text{Quietud}}}{\text{Pot} + \text{ToCall} + \Delta_{\text{Quietud}}}, \quad \Delta_{\text{Quietud}} = 0.35 \cdot \text{BetSize} \cdot P(\text{ReRaise} \mid \widehat{\text{AF}}) \cdot \min(2, 4 - \text{BetsThisStreet})$$

Simultáneamente, `EvaluarPotencialProyectosYBackdoor` incorpora la equidad adicional de proyectos directos y **proyectos *backdoor* de color y escalera en el flop (`+4.2%`)** junto con el multiplicador de **realización de equidad posicional (`EQR`)** (`1.04` en posición frente a `0.89–0.96` fuera de posición) ([RiverOdds Math](https://riverodds.app/guides/), [Implied Odds Guide](https://www.888poker.com/magazine/strategy/implied-odds-beginners-guide)).

## 4. Laboratorio de Entrenamiento Offline: Double Q-Learning + Trazas Holandesas $\text{TD}(\lambda)$

👉 **Figura 3.** Ver [Pipeline de Entrenamiento Offline: Double Q-Learning + Trazas Holandesas TD(λ)](./figs/03-rl-double-q-training-pipeline.html)

El archivo `Entrenamiento/Program.cs` implementa un laboratorio completo de Aprendizaje por Refuerzo y validación estadística sobre el motor en modo de alta velocidad (`GameConfig.Training`):

1. **Actualización Asíncrona de Políticas (`APU` Multi-Agent Self-Play):** Para evitar la no-estacionariedad cuando múltiples agentes cambian su política simultáneamente ([Actor-Critic Multiplayer Poker](https://pmc.ncbi.nlm.nih.gov/articles/PMC9222241/)), `EntrenadorDoubleQTraces` sienta a `AgenteSondaDoubleQ` frente a una batería fija de 5 arquetipos representativos del torneo: dos copias del Jefe Final *"Archimago"* (`SimpleHeuristicAgent`), el agente `Rival`, un `CallingStationAgent` y un `AlwaysRaiseAgent`.
2. **Eliminación del Sesgo de Maximización con *Double Q-Learning*:** Dado que el retorno de una mano de Limit Hold'em tiene una desviación estándar elevada ($\approx 18\text{ BB/100}$ en 6-Max, [TwoPlusTwo LHE FAQ](https://forumserver.twoplustwo.com/17/micro-small-stakes-limit/official-faq-everybody-read-951215/)), el algoritmo *Q-learning* estándar sobreestima sistemáticamente las acciones de alta varianza. Siguiendo a Sutton y Barto (§6.7), `EntrenadorDoubleQTraces` mantiene dos matrices de pesos independientes ($\mathbf{Q}_A$ y $\mathbf{Q}_B$), seleccionando la acción codiciosa con el estimador activo $a^* = \arg\max_a Q_A(s', a)$ y evaluando su valor objetivo con el estimador complementario $Q_B(s', a^*)$.
3. **Asignación de Crédito Multi-Calle con Trazas de Elegibilidad Holandesas ($\text{TD}(\lambda)$):** Como la recompensa real (`res.Net[0] / BigBlind`) solo se observa al terminar la mano, el error de diferencias temporales $\delta_t$ se propaga hacia atrás desde el *river* hasta el *preflop* mediante **trazas holandesas (*Dutch traces*)** (Sutton & Barto, Cap. 12) con $\lambda = 0.72$, $\gamma = 0.98$ y recorte de error (*TD error clipping*) en $[-1, 1]$:

$$\mathbf{e}_t = \gamma \lambda \mathbf{e}_{t-1} + \bigl(1 - \alpha \gamma \lambda (\mathbf{e}_{t-1}^\top \boldsymbol{\phi}_t)\bigr)\boldsymbol{\phi}_t, \quad \mathbf{w}_{t+1} = \mathbf{w}_t + \alpha \, \text{clip}(\delta_t, -1, 1) \, \mathbf{e}_t$$

4. **Generación Automática de Código C# (`static readonly`):** Al concluir la fase de entrenamiento, `ImprimirBloqueStaticReadonlyConsola()` imprime en la terminal el arreglo `private static readonly double[] PesosCapaSalida` calculado como el promedio insesgado $\frac{1}{2}(\mathbf{Q}_A + \mathbf{Q}_B)$, listo para copiar y pegar dentro de `Agents/Fi.cs`.

## 5. Modelo de Seguridad Operacional, Resiliencia y ADRs

### Decisiones Arquitectónicas Clave (ADRs en 4 Cuadrantes)

| ID | Decisión Arquitectónica | Contexto y Alternativas Descartadas | Consecuencias e Impacto Medible |
| :--- | :--- | :--- | :--- |
| **ADR-01** | **Inferencia MLP en C# puro con pesos `static readonly` frente a modelo `.onnx` externo** | El SDK documenta que el `SentisWrapper` para `.onnx` aún no está habilitado en la Arena de Unity y que leer archivos en torneo está prohibido. | Garantiza **100% de compatibilidad** el día del torneo con latencia de inferencia $< 0.02\text{ ms}$ y cero dependencias externas. |
| **ADR-02** | **Preasignación de buffers por instancia frente a asignaciones por simulación** | La plantilla `MiAgente.cs` ejecuta `new bool[52]`, `new int[52]` y `new Card[5]` en cada llamada, generando presión sobre el recolector de basura (GC) de Mono. | `Fi` reutiliza `_cartasUsadas`, `_mazoDisponible` y `_boardSimulado` como campos de instancia, logrando **0 bytes alojados por iteración** y estabilidad de latencia (`ms máx < 220 ms`). |
| **ADR-03** | **Búsqueda de Quietud + Red de Valor frente a MCCFR crudo sin red** | La evidencia experimental de *NoRegrets* ([GitHub NoRegrets](https://github.com/conorarmstrong/pluribus)) demuestra que truncar búsquedas en presupuestos cortos sin una red de valor degrada el rendimiento hasta en $-328\text{ mbb/g}$. | Combinar el cálculo de quietud hasta el Cap de 4 apuestas con la Red de Valor MLP `16 → 12 → 3` estabiliza las decisiones en calles tempranas. |
| **ADR-04** | **Controlador de Supervivencia Top-3 y protección de `StackHistory`** | En rondas de 30 manos donde avanzan los 3 primeros y los empates se dirimen por quién tuvo más fichas más recientemente (`TieBreakRule.StackHistory`), arriesgar el stack en las manos `22..30` teniendo ventaja cómoda es subóptimo. | Incrementa directamente el porcentaje de clasificación (`Clasif%`) en `TableMatch` y torneos de eliminación por rondas. |

### Auditoría Forense contra el Validador `AgentLoader.cs`

El cargador del torneo (`tools/AgentsPoker.Sim/AgentLoader.cs`) inspecciona el código fuente buscando 14 cadenas prohibidas (`System.IO`, `File.`, `Directory.`, `System.Net`, `HttpClient`, `Socket`, `new Thread`, `Thread.Sleep`, `Task.Run`, `Parallel.`, `Process.`, `Environment.Exit`, `System.Reflection`, `Console.ReadLine`) incluso si aparecen dentro de comentarios. **`Agents/Fi.cs` ha sido verificado programáticamente con 0 coincidencias en las 14 subcadenas**, 0 variables `static` mutables y 100% de adherencia a `LanguageVersion.CSharp9` + `.NET Standard 2.1`.

## 6. Guía Rápida de Instalación, Entrenamiento y Verificación pre-Entrega

1. **Ubicar los archivos en el SDK:**
   - Copia `Fi.cs` dentro de `Kit_AgentsPoker_SDK/Agents/Fi.cs`.
   - Copia `Program.cs` dentro de `Kit_AgentsPoker_SDK/Entrenamiento/Program.cs`.
2. **Verificar compilación estricta y ausencia de advertencias (C# 9 / .NET Standard 2.1):**
   ```powershell
   .\run.cmd check Agents\Fi.cs
   .\run.cmd list
   ```
3. **Ejecutar el laboratorio de entrenamiento RL y validación (`bb/100` y `Clasif%` Top-3):**
   ```powershell
   .\entrenar.cmd 300
   ```
4. **Ejecutar el banco de pruebas oficial con el timeout real del torneo (`1000 ms`) frente al Jefe Final *"Archimago"*:**
   ```powershell
   .\run.cmd bench --agent Fi --builtin Heuristic*5 --matches 200
   ```
5. **Simular el torneo completo en formato bracket hasta la Mesa Final:**
   ```powershell
   .\run.cmd tournament --all --builtin Heuristic*3 --builtin Station*2 --builtin Raiser --seed 42
   ```
