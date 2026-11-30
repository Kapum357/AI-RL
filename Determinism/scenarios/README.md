# Scenarios

Instancia de la misión que recibe el agente y el frontend.

El archivo de trabajo es `scenario.json`. Es la **fuente de verdad** de esta
misión; el profesor puede enviar otro JSON con las mismas reglas.

## Contenido del escenario

- 5 zonas: CONTROL, STORAGE, WORKSHOP, GENERATOR_BAY, COMMAND_DECK
- 3 puertas corredizas (cyan / yellow / magenta) + llaves del mismo color
- 3 herramientas (MULTITOOL, SOLDERING, WIRE_CUTTER) + materiales (FUSE, CHIP, CABLE)
- 3 paneles dañados y 3 estaciones (GENERATOR, COMMAND, ARTILLERY)
- 1 cargador en WORKSHOP
- **Capacidad de carga 3** (es intencional: obliga a `DROP` reales)
- Batería inicial 55 (el plan óptimo cuesta 79, así que necesita recargar)
- Grafo con costos distintos y rutas alternativas

## Cómo leer este mapa

Cinco zonas no quieren decir «cinco estados». Cada objeto que el robot puede
soltar tiene una posición, y `DROP` en cualquier casilla combina esas
posiciones. El plan del solver usa varios `DROP` precisamente porque la
capacidad es 3: hay que hacer hueco. Si la búsqueda se detiene sin
demostrar el óptimo, no suba la
capacidad ni borre objetos: refuerce la cota de búsqueda (ver `README.md`
de la raíz, §4.3).
