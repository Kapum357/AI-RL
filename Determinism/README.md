# Emergency Control — Agente Planificador Informado ($A^*$)

## 1. Visión general y caracterización del entorno

**Emergency Control** es un sistema de planificación determinista y visualización 3D voxel en el que un robot autónomo debe restaurar las estaciones críticas de una instalación (`GENERATOR`, `COMMAND` y `ARTILLERY`) bajo restricciones estrictas de energía, capacidad de carga y dependencias secuenciales. El sistema acopla un motor de búsqueda informada **$A^*$** en Python (**FastAPI**) con un simulador de validación formal y una interfaz de ejecución paso a paso en **React + React Three Fiber (R3F)**.

### 1.1 Marco PEAS y propiedades del entorno

Siguiendo la taxonomía de *Artificial Intelligence: A Modern Approach* (Russell & Norvig, 2022, Caps. 2–3), el agente se formula como un **agente resolutor de problemas basado en metas con búsqueda informada** definido por su especificación PEAS:

| Componente PEAS | Especificación en Emergency Control |
| :--- | :--- |
| **Performance (Desempeño)** | Minimizar el costo total acumulado $g(n)$ hasta llevar todas las estaciones objetivo a estado `ONLINE` respetando los límites de batería (`battery >= 0`) y capacidad (`cargo_capacity = 3`). |
| **Environment (Entorno)** | Instalación discreta modelada en `scenarios/scenario.json`: 5 zonas (`Z1`–`Z5`), 12 corredores dirigidos con costos heterogéneos, 3 puertas bloqueadas con llave, 3 paneles dañados, 3 estaciones, 1 cargador en `Z3`, herramientas y materiales consumibles. |
| **Actuators (Actuadores)** | Las 4 operaciones del contrato de ejecución (`MOVE`, `PICKUP`, `DROP`, `INTERACT`), donde `INTERACT` encapsula `OPEN_DOOR`, `REPAIR`, `ACTIVATE` y `RECHARGE`. |
| **Sensors (Sensores)** | Lectura directa y completa de la instancia JSON del escenario y seguimiento exacto del estado interno durante la planificación. |

Las propiedades estructurales del entorno determinan la elección del algoritmo:

- **Totalmente observable:** El escenario JSON expone todas las zonas, corredores, costos, puertas, recursos, paneles, estaciones y dependencias sin incertidumbre perceptiva.
- **Determinista:** Cada acción legal $a \in \text{Actions}(s)$ produce un único estado sucesor $s' = \mathcal{T}(s, a)$.
- **Estático:** El grafo de corredores, los costos y las ubicaciones externas no cambian mientras el agente planifica.
- **Discreto:** Zonas finitas, batería entera, inventario acotado y catálogo finito de acciones.
- **Agente único:** Solo el robot transforma el estado del mundo.

### 1.2 Frontera teórica: por qué $A^*$ y no aprendizaje por refuerzo

De acuerdo con *Russell & Norvig (2022, Cap. 3)*, en un entorno determinista, estático, discreto y totalmente observable con función de transición conocida $\mathcal{T}(s, a)$ y costos estrictamente positivos, la búsqueda informada en grafos con **$A^*$** y heurística admisible y consistente garantiza **completitud y optimalidad exacta** en una sola corrida de planificación.

Desde la perspectiva de *Reinforcement Learning: An Introduction* (Sutton & Barto, 2ª ed., Caps. 3 y 8), un proceso de decisión de Markov (MDP) y los algoritmos *model-free* o de aprendizaje por interacción cobran sentido cuando la dinámica de transición $p(s', r \mid s, a)$ es estocástica o desconocida y debe estimarse por muestreo. En **Emergency Control**, el modelo exacto viene dado en `scenario.json` sin estocasticidad; por tanto, planificar directamente con $A^*$ evita la sobrecarga de exploración y converge de forma exacta al plan de costo mínimo $C^*$.

## 2. Arquitectura del sistema y contrato `/api/solve`

### 2.1 Estructura mínima del repositorio

El repositorio mantiene la menor cantidad posible de archivos separando con claridad la capa de visualización 3D, el servidor de planificación y el escenario fuente de verdad:

```text
project/
├── README.md                  # Especificación arquitectónica, matemática y operativa
├── scenarios/
│   ├── README.md              # Descripción del escenario base
│   └── scenario.json          # Instancia fuente de verdad
├── backend/
│   ├── requirements.txt       # Dependencias Python (FastAPI, Uvicorn)
│   ├── src/
│   │   ├── main.py            # API FastAPI (/api/health, /api/scenario, /api/solve)
│   │   ├── solver.py          # Motor A*, _ScenarioIndex, Floyd-Warshall y dominancia Pareto
│   │   └── simulator.py       # Validador formal de legalidad y simulación de estados
│   └── tests/
│       └── test_solver.py     # Suite pytest contra simulator.py y casos borde
└── frontend/                  # Aplicación React + R3F (simulación 3D voxel)
```

### 2.2 Pipeline de planificación y contrato de operaciones

El frontend envía el escenario JSON mediante `POST /api/solve` (proxy Vite hacia el puerto `8000`) y ejecuta paso a paso el plan devuelto por `solver.py`.

```mermaid
flowchart LR
    Scenario["📄 scenario.json<br/>Fuente de verdad"] --> Index["🗺️ _ScenarioIndex<br/>Grafo + Floyd-Warshall"]
    Index --> AStar["⭐ Motor A* anytime<br/>f(n) = g(n) + w·h(s)"]
    AStar --> Pareto["🔋 Dominancia Pareto<br/>Etiquetas (g, battery)"]
    Pareto --> AStar
    AStar --> Plan["📋 Plan de Pasos<br/>MOVE · PICKUP · DROP · INTERACT"]
    Plan --> Sim["🛡️ simulator.py<br/>Validación de legalidad"]
    Plan --> API["🌐 FastAPI /api/solve"]
    API --> Frontend["🎮 Frontend React + R3F<br/>Ejecución 3D voxel"]

    classDef data fill:#E6E6FA,stroke:#333,stroke-width:2px,color:#1a1a2e
    classDef compute fill:#87CEEB,stroke:#333,stroke-width:2px,color:#002b5c
    classDef verify fill:#90EE90,stroke:#333,stroke-width:2px,color:#004d00
    classDef accent fill:#FFD700,stroke:#333,stroke-width:2px,color:#1a1a1a

    class Scenario,Plan data
    class Index,AStar,API,Frontend compute
    class Sim verify
    class Pareto accent
```

El endpoint `POST /api/solve` respeta el contrato consumido por `frontend/src/types.ts`:

```json
{
  "solution_found": true,
  "total_cost": 79,
  "steps": [
    { "op": "PICKUP", "item": "KEY1", "cost": 1 },
    { "op": "INTERACT", "target": "DOOR1", "action": "OPEN_DOOR", "cost": 2 },
    { "op": "MOVE", "from": "Z1", "to": "Z2", "cost": 4 },
    { "op": "INTERACT", "target": "PANEL_A", "action": "REPAIR", "consumes": "FUSE", "cost": 2 }
  ]
}
```

Las 4 operaciones visuales admitidas por el ejecutor son `MOVE`, `PICKUP`, `DROP` e `INTERACT`. Las acciones `OPEN_DOOR`, `REPAIR`, `ACTIVATE` y `RECHARGE` se serializan siempre dentro del campo `action` de un paso `INTERACT`. Si no existe solución legal, o si la búsqueda se detiene por tiempo sin mejora antes de hallar alguna, el endpoint devuelve `solution_found: false`, `total_cost: 0`, `steps: []` y un campo `message` descriptivo. En los planes encontrados, `message` indica si el costo quedó demostrado óptimo o si es el mejor candidato hallado.

### 2.3 Topología de zonas, corredores y dependencias

En `scenarios/scenario.json`, las cinco zonas conforman un grafo bidireccional con costos heterogéneos, tres puertas con llave, un único cargador en `Z3` y una cadena estricta de dependencias para alcanzar la meta:

```mermaid
flowchart TB
    subgraph Mapa["🗺️ Topología de Zonas y Corredores"]
        Z1["🏠 Z1: CONTROL<br/>Inicio (b=55) · KEY1"]
        Z2["📦 Z2: STORAGE<br/>KEY2 · FUSE(2) · CHIP · CABLE"]
        Z3["🔧 Z3: WORKSHOP<br/>⚡ CHARGER_1 · KEY3<br/>MULTITOOL · SOLDERING · WIRE_CUTTER"]
        Z4["⚙️ Z4: GENERATOR_BAY<br/>PANEL_A · GENERATOR"]
        Z5["🎯 Z5: COMMAND_DECK<br/>PANEL_B · PANEL_C<br/>COMMAND · ARTILLERY"]

        Z1 <-->|"costo 4 · 🔐 DOOR1 (KEY1)"| Z2
        Z2 <-->|"costo 6 · 🔐 DOOR2 (KEY2)"| Z3
        Z1 <-->|"costo 8 · libre"| Z4
        Z3 <-->|"costo 5 · libre"| Z4
        Z4 <-->|"costo 3 · 🔐 DOOR3 (KEY3)"| Z5
        Z2 <-->|"costo 12 · libre"| Z5
    end

    subgraph Deps["🔗 Cadena de Dependencias hacia la Meta"]
        PA["🛠️ PANEL_A (Z4)<br/>MULTITOOL + FUSE"] --> GEN["⚡ GENERATOR (Z4)"]
        PB["🛠️ PANEL_B (Z5)<br/>SOLDERING + CHIP"] --> CMD["🖥️ COMMAND (Z5)"]
        PC["🛠️ PANEL_C (Z5)<br/>WIRE_CUTTER + CABLE"] --> ART["🛡️ ARTILLERY (Z5)"]
        GEN --> CMD
        GEN --> ART
    end

    classDef zone fill:#87CEEB,stroke:#333,stroke-width:2px,color:#002b5c
    classDef charger fill:#FFD700,stroke:#333,stroke-width:2px,color:#1a1a1a
    classDef panel fill:#FFB6C1,stroke:#8B0000,stroke-width:2px,color:#1a1a1a
    classDef station fill:#90EE90,stroke:#006400,stroke-width:2px,color:#003300

    class Z1,Z2,Z4,Z5 zone
    class Z3 charger
    class PA,PB,PC panel
    class GEN,CMD,ART station
```

## 3. Formulación formal del problema ($\mathcal{S}, \mathcal{A}, \mathcal{T}, \mathcal{G}, \mathcal{C}$)

### 3.1 Espacio de estados ($\mathcal{S}$), estado canónico y objetos muertos

Un estado del mundo se define formalmente como la tupla:

$$s = \langle z, b, \text{payload}, \text{floor}, \text{doors}, \text{panels}, \text{stations} \rangle \in \mathcal{S}$$

- **$z \in \{Z1, Z2, Z3, Z4, Z5\}$:** Zona actual del robot (abstracción de alto nivel independiente de la cuadrícula voxel).
- **$b \in \{0, 1, \ldots, B_{\max}\}$:** Batería restante (`battery_start = 55`, `battery_max = 100`).
- **$\text{payload}$:** Multiconjunto de objetos cargados cuyo peso acumulado cumple $\sum_{r \in \text{payload}} w(r) \le C_{\max}$ (`cargo_capacity = 3`).
- **$\text{floor}$:** Ubicación de llaves (`ground_keys`), herramientas (`ground_tools`) y materiales (`ground_materials`) disponibles en el suelo.
- **$\text{doors}, \text{panels}, \text{stations}$:** Mapas binarios monotónicos (`CLOSED/OPEN`, `DAMAGED/OK`, `OFFLINE/ONLINE`).

El grafo de corredores, costos de acciones, capacidad máxima, batería máxima y requisitos de paneles/estaciones son constantes estructurales del escenario encapsuladas en `_ScenarioIndex`, no dimensiones del estado. Tampoco `energy_spent`, `g(n)`, `parent` ni `action` forman parte de la clave del estado.

**Clave física canónica (`_state_key`) y objetos muertos (`_is_dead_item`):**

- `_state_key(state, index)` construye una tupla inmutable y ordenada con `(zone, payload_ordenado, suelo_relevante, doors, panels, stations)` **excluyendo la batería $b$**.
- Los materiales se representan por `(type, count, zone)` sin identificadores artificiales para eliminar permutaciones simétricas.
- Dado que el escenario es monotónico (las puertas abiertas no se cierran, los paneles reparados no se dañan y las estaciones `ONLINE` no vuelven a `OFFLINE`), `_is_dead_item` ignora en la clave del suelo cualquier recurso que ya no pueda habilitar ninguna acción futura:
  - Una llave cuya puerta asociada ya está `OPEN`.
  - Una herramienta cuyo panel asociado ya está `OK`.
  - Un material excedente cuando todos los paneles que lo requieren ya están `OK`.

### 3.2 Dominancia Pareto `(g, battery)`

Al dejar la batería fuera de `_state_key`, dos rutas distintas pueden alcanzar exactamente la misma configuración física con distinto costo $g$ y distinta batería restante $b$. Para preservar optimalidad y evitar la explosión del espacio de estados, el solver mantiene un diccionario `labels[state_key]` con la frontera de Pareto de pares `(g, b)`:

- Una etiqueta $(g_1, b_1)$ **domina** a $(g_2, b_2)$ para la misma clave física si y solo si:

$$g_1 \le g_2 \quad \land \quad b_1 \ge b_2$$

- Si al generar o extraer un nodo existe ya una etiqueta dominante en `labels[state_key]`, el nodo se poda con seguridad matemática, pues cualquier sufijo factible desde $(g_2, b_2)$ también es factible desde $(g_1, b_1)$ con costo total menor o igual.
- Al aceptar una nueva etiqueta no dominada, se descartan las etiquetas previas que queden dominadas por ella.

### 3.3 Catálogo de acciones ($\mathcal{A}$) y `DROP` libre

Para un estado $s$, el conjunto de acciones aplicables es $\text{Actions}(s) = \{a \in \mathcal{A} \mid \text{Precond}(a, s)\}$. Toda transición exige batería suficiente ($b \ge c(a)$) antes de descontar el costo.

| Operador | Precondiciones | Efectos | Costo |
| :--- | :--- | :--- | :--- |
| `MOVE(z, z')` | Corredor $(z, z')$ existente; puerta asociada `OPEN` si existe; $b \ge c(z, z')$. | `zone = z'`, $b \leftarrow b - c(z, z')$. | Costo del corredor (`3`–`12`). |
| `PICKUP(r)` | Recurso `r` útil en el suelo de `z`; peso en `payload` $+ w(r) \le C_{\max}$; $b \ge 1$. | Pasa `r` del suelo a `payload`; $b \leftarrow b - 1$. | `action_costs.pickup` (`1`). |
| `DROP(r)` | `r` en `payload`, en cualquier zona (salvo las dos reglas de abajo); $b \ge 1$. | Pasa `r` de `payload` al suelo de `z`; $b \leftarrow b - 1$. | `action_costs.drop` (`1`). |
| `OPEN_DOOR(d)` | $z \in \text{between}(d)$; puerta `d` en `CLOSED`; llave de `d` en `payload`; $b \ge 2$. | `doors[d] = OPEN`; $b \leftarrow b - 2$. | `action_costs.interact` (`2`). |
| `REPAIR(p)` | Panel `p` en `z` y `DAMAGED`; herramienta y material requeridos en `payload`; $b \ge 2$. | `panels[p] = OK`; consume 1 unidad del material; $b \leftarrow b - 2$. | `action_costs.interact` (`2`). |
| `ACTIVATE(st)` | Estación `st` en `z` y `OFFLINE`; paneles y estaciones prerequisito satisfechos; $b \ge 2$. | `stations[st] = ONLINE`; $b \leftarrow b - 2$. | `action_costs.interact` (`2`). |
| `RECHARGE(c)` | Cargador `c` en `z`; $b < B_{\max}$; $b \ge 3$. | Paga costo `3` y restaura $b \leftarrow B_{\max}$. | `action_costs.recharge` (`3`). |

**`DROP` libre:**

El robot puede soltar cualquier objeto vivo en cualquier zona, aunque no esté lleno. Esto permite relevos: en la misión oficial, dejar `CHIP` y `CABLE` en `Z4` de camino a `Z3` baja el costo de 80 a 79. Solo se aplican dos reglas:

1. **Objetos muertos:** se sueltan únicamente si impiden recoger un recurso útil de la zona, o en una zona con cargador antes de recargar. No se pierde optimalidad: soltar un objeto muerto siempre puede aplazarse hasta uno de esos dos momentos con el mismo costo y la misma batería final.
2. **Invariante con `simulator.py`:** `ground_materials` guarda una sola zona por tipo de material. Se prohíbe soltar un material de tipo $m$ en una zona $z$ si ya existe otra unidad de $m$ en el suelo de una zona $z' \neq z$, para no sobrescribir stock.

La optimalidad se entiende bajo esa invariante y recogiendo solo unidades de material que aún se necesitan.

### 3.4 Modelo de transición ($\mathcal{T}$) y máquina de estados de ejecución

La función de transición parcial determinista $\mathcal{T} : \mathcal{S} \times \mathcal{A} \rightarrow \mathcal{S}$ clona los contenedores mutables del estado padre y aplica los efectos atómicos de cada operador sin mutación lateral. Una vez que el solver emite el plan, el agente ejecutor sigue el ciclo de estados mostrado a continuación:

```mermaid
stateDiagram-v2
    [*] --> CargandoPlan : Recibe pasos desde /api/solve

    state "📥 Cargando plan" as CargandoPlan {
        [*] --> GuardarPasos : Almacenar lista de operaciones
        GuardarPasos --> IniciarContador : Establecer índice i = 0
        IniciarContador --> [*]
    }

    CargandoPlan --> RevisandoPaso : Iniciar ejecución

    state "🔍 Revisando paso actual" as RevisandoPaso {
        [*] --> LeerPaso : Inspeccionar op y parámetros
        LeerPaso --> VerificarPrecondiciones : Validar zona, batería y carga
        VerificarPrecondiciones --> [*]
    }

    RevisandoPaso --> RealizandoAccion : Precondiciones válidas
    RevisandoPaso --> ManejoImprevistos : Precondición incumplida

    state "⚙️ Realizando acción" as RealizandoAccion {
        [*] --> DespacharOp : Clasificar operación

        DespacharOp --> Desplazamiento : MOVE
        DespacharOp --> ManejoCarga : PICKUP / DROP
        DespacharOp --> RecargaEnergia : INTERACT RECHARGE
        DespacharOp --> InteraccionEntorno : INTERACT OPEN_DOOR / REPAIR / ACTIVATE

        state "🚜 Desplazamiento" as Desplazamiento {
            [*] --> TrazarRutaLocal : Leer celdas de layout.paths
            TrazarRutaLocal --> MoverRobot : Rotar yaw y trasladar por celda
            MoverRobot --> LlegadaZona : Actualizar zone y descontar costo
            LlegadaZona --> [*]
        }

        state "🦾 Manejo de carga" as ManejoCarga {
            [*] --> ActualizarInventario : Transferir ítem entre suelo y payload
            ActualizarInventario --> ConfirmarPeso : Verificar cargo_capacity
            ConfirmarPeso --> [*]
        }

        state "🔋 Recarga de energía" as RecargaEnergia {
            [*] --> AcoplarCargador : Verificar CHARGER_1 en Z3
            AcoplarCargador --> RestaurarBateria : Pagar costo y fijar battery = battery_max
            RestaurarBateria --> [*]
        }

        state "🔘 Interacción con entorno" as InteraccionEntorno {
            [*] --> AplicarCambio : Abrir puerta, reparar panel o activar estación
            AplicarCambio --> ConfirmarEstado : Actualizar doors / panels / stations
            ConfirmarEstado --> [*]
        }

        Desplazamiento --> ValidarPaso
        ManejoCarga --> ValidarPaso
        RecargaEnergia --> ValidarPaso
        InteraccionEntorno --> ValidarPaso

        state "📊 Validar resultado del paso" as ValidarPaso {
            [*] --> RegistrarLog : Emitir traza en HUD y actualizar runtime
            RegistrarLog --> [*]
        }
    }

    RealizandoAccion --> EvaluandoSiguiente : Paso completado
    RealizandoAccion --> ManejoImprevistos : Error de ejecución

    state "🔄 Evaluando siguiente acción" as EvaluandoSiguiente {
        [*] --> AvanzarIndice : Incrementar i = i + 1
        AvanzarIndice --> VerificarRestantes : ¿Quedan pasos en el plan?
        VerificarRestantes --> [*]
    }

    EvaluandoSiguiente --> RevisandoPaso : Sí, continuar plan
    EvaluandoSiguiente --> RevisionMeta : No, fin del plan

    state "🏁 Revisión de meta final" as RevisionMeta {
        [*] --> ComprobarEstaciones : ¿GENERATOR, COMMAND y ARTILLERY ONLINE?
        ComprobarEstaciones --> [*]
    }

    RevisionMeta --> MisionCompletada : Todas las estaciones ONLINE
    RevisionMeta --> ManejoImprevistos : Meta incompleta

    state "🛑 Manejo de imprevistos" as ManejoImprevistos {
        [*] --> DetenerEjecucion : Pausar animación y marcar error
        DetenerEjecucion --> NotificarEstado : Reportar causa en el log
        NotificarEstado --> [*]
    }

    ManejoImprevistos --> [*]
    MisionCompletada : 🏆 Misión completada
    MisionCompletada --> [*]
```

### 3.5 Prueba de meta ($\mathcal{G}$) y función de costo ($\mathcal{C}$)

La prueba de meta evalúa únicamente el estado de las estaciones objetivo declaradas en `scenario["goal"]["stations_online"]`:

$$\text{Goal}(s) \iff \forall st \in \text{goal.stations\_online},\quad s.\text{stations}[st] = \text{ONLINE}$$

Todos los costos de paso son estrictamente positivos ($c(s, a, s') \ge \epsilon = 1 > 0$) y el costo acumulado de un camino $\langle a_1, \ldots, a_k \rangle$ es:

$$g(n) = \sum_{i=1}^{k} c(s_{i-1}, a_i, s_i)$$

En $A^*$, la prueba de meta se ejecuta **al extraer el nodo mínimo de la frontera** (nunca al generarlo), garantizando que ningún otro nodo pendiente pueda alcanzar la meta con un costo menor.

## 4. Estrategia de búsqueda informada ($A^*$) y heurística $h_{\text{rel}}(s)$

### 4.1 Definición formal de $f(n)$ y $h_{\text{rel}}(s)$

El algoritmo $A^*$ ordena la cola de prioridad (`heapq`) por la función de evaluación:

$$f(n) = g(n) + h_{\text{rel}}(s)$$

Para construir $h_{\text{rel}}(s)$, `_ScenarioIndex` precomputa una única vez la matriz de distancias mínimas entre zonas $\text{dist}_{\min}(u, v)$ mediante **Floyd-Warshall** sobre el grafo de corredores relajado (ignorando cerraduras de puertas y capacidad de carga). Con esa matriz, la heurística se define como:

$$h_{\text{rel}}(s) = h_{\text{act}}(s) + h_{\text{move}}(s)$$

donde:

1. **Componente de acciones obligatorias restantes ($h_{\text{act}}(s)$):**

$$h_{\text{act}}(s) = c_{\text{interact}} \cdot |\text{St}_{\text{off}}(s)| + c_{\text{interact}} \cdot |\text{Pa}_{\text{dmg}}(s)| + c_{\text{pickup}} \cdot |\text{Mat}_{\text{req\_ground}}(s)|$$

- $\text{St}_{\text{off}}(s)$: conjunto de estaciones necesarias para la meta (objetivo y sus prerequisitos transitivos) que siguen `OFFLINE`.
- $\text{Pa}_{\text{dmg}}(s)$: conjunto de paneles requeridos por las estaciones pendientes que siguen `DAMAGED`.
- $\text{Mat}_{\text{req\_ground}}(s)$: cantidad mínima de unidades de material requeridas por $\text{Pa}_{\text{dmg}}(s)$ que **no están actualmente en `payload`** (es decir, $\sum_{m} \max(0, \text{req}(m, s) - \text{in\_payload}(m, s))$).

2. **Componente de desplazamiento relajado ($h_{\text{move}}(s)$):**

Sea $Z_{\text{sub}}(s)$ el conjunto de zonas que contienen al menos un panel en $\text{Pa}_{\text{dmg}}(s)$ o una estación en $\text{St}_{\text{off}}(s)$. Entonces:

$$h_{\text{move}}(s) = \begin{cases} 0 & \text{si } Z_{\text{sub}}(s) = \emptyset \\ \max_{z_g \in Z_{\text{sub}}(s)} \text{dist}_{\min}(z, z_g) & \text{en caso contrario} \end{cases}$$

En la instancia oficial (`scenario.json`), las distancias mínimas relajadas precomputadas con Floyd-Warshall son:

| Desde \ Hasta | `Z1` | `Z2` | `Z3` | `Z4` | `Z5` |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **`Z1`** | 0 | 4 | 10 | 8 | 11 |
| **`Z2`** | 4 | 0 | 6 | 11 | 12 |
| **`Z3`** | 10 | 6 | 0 | 5 | 8 |
| **`Z4`** | 8 | 11 | 5 | 0 | 3 |
| **`Z5`** | 11 | 12 | 8 | 3 | 0 |

### 4.2 Demostración de admisibilidad y consistencia

**Teorema 1 (Admisibilidad: $h_{\text{rel}}(s) \le h^*(s)$):**

Sea $\pi^*$ cualquier plan óptimo válido desde $s$ hasta un estado meta $s^*$.
- Todo plan $\pi^*$ debe ejecutar exactamente un `ACTIVATE` por cada estación en $\text{St}_{\text{off}}(s)$, un `REPAIR` por cada panel en $\text{Pa}_{\text{dmg}}(s)$ y al menos un `PICKUP` por cada unidad de material faltante en `payload` para cubrir $\text{Pa}_{\text{dmg}}(s)$. Los costos de estas acciones son disjuntos de los costos de desplazamiento `MOVE`, por lo que la suma de costos no-`MOVE` en $\pi^*$ es al menos $h_{\text{act}}(s)$.
- Además, $\pi^*$ debe visitar cada zona $z_g \in Z_{\text{sub}}(s)$ (en particular, la más lejana desde $z$). Como el grafo relajado ignora puertas cerradas y restricciones de carga/batería, el costo total de los pasos `MOVE` en $\pi^*$ es al menos $\max_{z_g \in Z_{\text{sub}}(s)} \text{dist}_{\min}(z, z_g) = h_{\text{move}}(s)$.
- Al sumar costos disjuntos (acciones de manipulación/interacción vs. desplazamientos `MOVE`), se cumple:

$$h_{\text{rel}}(s) = h_{\text{act}}(s) + h_{\text{move}}(s) \le \text{cost}_{\text{no-move}}(\pi^*) + \text{cost}_{\text{move}}(\pi^*) = h^*(s)$$

**Teorema 2 (Consistencia / Monotonicidad: $h_{\text{rel}}(s) \le c(s, a, s') + h_{\text{rel}}(s')$):**

Verificamos caso por caso para cada operador $a \in \text{Actions}(s)$:
- **`MOVE(z, z')` con costo $c(z, z')$:** $h_{\text{act}}$ no cambia. Por la desigualdad triangular de caminos mínimos en Floyd-Warshall, para todo $z_g \in Z_{\text{sub}}(s)$, $\text{dist}_{\min}(z, z_g) \le c(z, z') + \text{dist}_{\min}(z', z_g)$, luego $h_{\text{move}}(s) \le c(z, z') + h_{\text{move}}(s')$.
- **`PICKUP(r)` con costo $c_{\text{pickup}}$:** Si `r` es un material faltante, $h_{\text{act}}$ disminuye a lo sumo en $c_{\text{pickup}}$ y $h_{\text{move}}$ no cambia; en otro caso $\Delta h_{\text{rel}} = 0 \le c_{\text{pickup}}$.
- **`DROP(r)` con costo $c_{\text{drop}}$:** $h_{\text{act}}$ permanece igual o aumenta (si se suelta un material requerido), y $h_{\text{move}}$ no cambia; luego $h_{\text{rel}}(s) - h_{\text{rel}}(s') \le 0 < c_{\text{drop}}$.
- **`OPEN_DOOR(d)` y `RECHARGE(c)`:** No modifican $\text{St}_{\text{off}}$, $\text{Pa}_{\text{dmg}}$, `payload` ni $z$; por tanto $h_{\text{rel}}(s) = h_{\text{rel}}(s') < c(a) + h_{\text{rel}}(s')$.
- **`REPAIR(p)` y `ACTIVATE(st)` con costo $c_{\text{interact}}$:** El robot ya se encuentra en $z = z_p$ o $z = z_{st}$, por lo que $\text{dist}_{\min}(z, z_p) = 0$. Al completar el panel o estación, $Z_{\text{sub}}(s') \subseteq Z_{\text{sub}}(s)$ solo pierde un elemento a distancia $0$, por lo que $h_{\text{move}}(s') = h_{\text{move}}(s)$ (o ambos son $0$). Además, $h_{\text{act}}$ disminuye exactamente en $c_{\text{interact}}$ (en `REPAIR`, el material consumido reduce en $1$ tanto la demanda como `in_payload`, dejando $\max(0, \text{req} - \text{in\_payload})$ invariante). Así, $h_{\text{rel}}(s) - h_{\text{rel}}(s') = c_{\text{interact}} = c(a)$.

Al ser consistente y existir costos positivos con dominancia Pareto exacta, $A^*$ garantiza encontrar una solución óptima de costo $C^*$ (Russell & Norvig, 2022, Cap. 3.5).

### 4.3 Cota de búsqueda reforzada

La cola usa una cota $h(s) \ge h_{\text{rel}}(s)$ (`_search_bound`) que añade tres términos obligatorios, también admisibles y consistentes:

- **Herramientas en el suelo:** un `PICKUP` por cada herramienta de un panel pendiente que no esté en `payload`.
- **Transporte:** si un panel pendiente $p$ necesita un objeto que está en el suelo en $z_r$, el robot debe recorrer al menos $\text{dist}_{\min}(z, z_r) + \text{dist}_{\min}(z_r, z_p)$. Para materiales es inevitable porque todo su stock está en una sola zona.
- **Recarga:** si la batería no cubre la cota, se suma el costo de una recarga y la distancia al cargador más cercano; si tampoco alcanza para llegar a él y recargar, el estado es un callejón sin salida y se descarta.

### 4.4 Búsqueda *anytime* con límite de tiempo sin mejora

Un $A^*$ simple no tiene ningún candidato hasta que termina. Por eso la búsqueda se hace por etapas con $f_w(n) = g(n) + w \cdot h(s)$ y pesos $w = 5, 3, 2, 1$: las primeras hallan pronto un buen candidato y la última es $A^*$ puro.

```text
SOLVE(scenario, paciencia):
    mejor <- ninguno (costo infinito)
    reloj <- ahora

    para w en (5, 3, 2, 1):
        plan <- ETAPA(w, mejor.costo)
        si plan es ninguno: terminar            # espacio agotado
        mejor <- plan;  reloj <- ahora          # hubo mejora: se reinicia el reloj

    retornar mejor (óptimo demostrado), o "sin solución" si no hay candidato

ETAPA(w, costo_mejor):
    frontera <- min-heap por (g + w*h, g, -batería, tie_id);  labels <- {}
    mientras frontera no esté vacía:
        extraer nodo; descartar si su etiqueta (g, b) fue dominada
        si cumple la meta: retornar plan
        si ahora - reloj > paciencia: detener todo y devolver el mejor candidato
        para cada sucesor no dominado con g + h < costo_mejor:
            actualizar labels (frontera de Pareto) e insertar en la frontera
    retornar ninguno
```

Cada etapa solo poda nodos con $g + h \ge$ `costo_mejor`. Como $h$ es admisible, agotar la frontera demuestra que no existe un plan más barato. La etapa $w = 1$ devuelve directamente un óptimo.

Los empates se resuelven por menor $g$, mayor batería y un contador `tie_id`, así que el recorrido es siempre el mismo. El momento del corte por tiempo sí depende de la velocidad de la máquina.

## 5. Análisis del espacio de estados y complejidad

### 5.1 Cota estructural y complejidad de $A^*$

Una cota superior estructural del espacio de estados físico-energético viene dada por:

$$|\mathcal{S}| \le |Z| \cdot (B_{\max} + 1) \cdot |P| \cdot |F| \cdot 2^{|D| + |P_a| + |S_t|}$$

donde $|Z|=5$, $B_{\max}=100$, $|P|$ acota las combinaciones de carga con capacidad $3$, $|F|$ las distribuciones válidas del suelo y $|D|=|P_a|=|S_t|=3$.

En el peor caso teórico, la complejidad en tiempo y memoria de $A^*$ es exponencial respecto al error absoluto de la heurística, $O(b^{d_{\text{eff}}})$ con $d_{\text{eff}} = \lfloor C^* / \epsilon \rfloor$. Sin embargo, en búsqueda de grafos con estado canónico y $h_{\text{rel}}(s)$, la complejidad efectiva depende únicamente del número de **claves físicas alcanzables con $f(n) \le C^*$** y del tamaño reducido de la frontera de Pareto `(g, battery)` por clave.

### 5.2 Fuentes de explosión y mecanismos de mitigación

| Fuente de explosión combinatoria | Mitigación implementada en el diseño |
| :--- | :--- |
| `DROP` libre en cualquier zona | Cota reforzada (transporte y recarga), poda contra el mejor candidato y aplazamiento de `DROP` de objetos muertos. |
| Objetos sin utilidad futura en la clave del estado | `_is_dead_item` descarta llaves de puertas `OPEN`, herramientas de paneles `OK` y materiales sobrantes de `_state_key`. |
| Permutaciones de inventario o IDs artificiales | `_state_key` normaliza y ordena `payload` y agrupa materiales por `(type, count, zone)`. |
| Multiplicación por $B_{\max}+1$ niveles de batería | Dominancia Pareto `(g, battery)` en `labels[state_key]`, reteniendo solo etiquetas no dominadas. |
| Exploración circular sin guía de meta | Heurística consistente $h_{\text{rel}}(s)$ con Floyd-Warshall, priorizando nodos con menor $f(n)=g(n)+h_{\text{rel}}(s)$. |

### 5.3 Criterio de parada

No hay límite de expansiones. La búsqueda termina siempre: con costos positivos y cota consistente, cada clave física se expande en la etapa $w = 1$ como máximo $B_{\max} + 1$ veces, porque sus etiquetas tienen batería entera y estrictamente creciente. Con $K$ claves físicas, $E \le K \cdot (B_{\max} + 1)$. Esa cota garantiza el fin, pero es demasiado grande para usarla como tope.

El corte práctico es `PATIENCE_SECONDS`: segundos seguidos sin mejorar el mejor candidato. El reloj se reinicia con cada mejora.

| Hito en `scenario.json` (equipo de desarrollo) | Expansiones acumuladas | Tiempo |
| :--- | :---: | :---: |
| Primer candidato, costo 84 | 438 | < 0.1 s |
| Mejora a 82 | 6 139 | 0.4 s |
| Mejora a 79 | 14 838 | 1.1 s |
| Óptimo 79 demostrado | 200 229 | 15.3 s |

La espera sin mejora más larga es la demostración final, unos 14 s. El valor por defecto, 30 s, la duplica. En un equipo más de dos veces más lento el plan devuelto seguiría siendo el de 79, pero con el aviso de que la optimalidad no quedó demostrada.

## 6. Guía de ejecución y verificación

### 6.1 Levantar backend y frontend

Abre dos terminales desde la raíz del proyecto:

**Terminal 1 — Backend (FastAPI + Solver $A^*$):**

```bash
cd project/backend
pip install -r requirements.txt
py -m uvicorn src.main:app --reload
```

Verificación rápida de salud: `http://127.0.0.1:8000/api/health`.

**Terminal 2 — Frontend (React + R3F):**

```bash
cd project/frontend
npm install
npm run dev
```

Abre `http://localhost:5173` y pulsa **EXECUTE PLAN** para invocar `POST /api/solve` y visualizar la ejecución 3D casilla a casilla.

### 6.2 Suite de pruebas automatizadas (`pytest`)

Ejecuta la verificación formal del solver $A^*$ contra `simulator.py` y los casos borde desde `project/backend`:

```bash
cd project/backend
py -m pytest tests/test_solver.py -v
```

La suite valida que el plan devuelto por `/api/solve`:
1. Cumple el contrato JSON exacto (`solution_found`, `total_cost`, `steps`, `message`).
2. Es 100% legal al reproducirse con `simulator.simulate(scenario, steps)` y satisface `goal_satisfied`.
3. Iguala el costo acumulado real `energy_spent` reportado por el simulador.
4. Cumple admisibilidad y consistencia de $h_{\text{rel}}(s)$, dominancia Pareto y casos borde de carga (`DROP` de objetos muertos y vivos).
5. Respeta el límite de tiempo sin mejora (con un reloj simulado) y solo declara óptimo lo que quedó demostrado.
