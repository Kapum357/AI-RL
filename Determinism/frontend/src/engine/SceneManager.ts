import * as THREE from 'three'
import {
  CSS2DObject,
  CSS2DRenderer,
} from 'three/examples/jsm/renderers/CSS2DRenderer.js'
import {
  buildWalkable,
  cellKey,
  cellToWorld,
  generateWalls,
  itemWorldPos,
} from '../lib/grid'
import {
  COLOR_MAP,
  type MaterialType,
  type PlanStep,
  type Scenario,
  type WorldRuntime,
} from '../types'

const ROOM_FLOOR = '#e8edf2'

const MATERIAL_COLORS: Record<string, string> = {
  FUSE: '#fbbf24',
  CHIP: '#34d399',
  CABLE: '#a78bfa',
}

// Deterministic non-overlapping slot offsets around zone center for dropped items
const DROP_SLOT_OFFSETS: readonly [number, number][] = [
  [0, 0.72],
  [-0.72, 0],
  [0.72, 0],
  [-0.68, 0.68],
  [0.68, 0.68],
  [-0.68, -0.68],
  [0.68, -0.68],
  [0, -0.72],
  [-1.15, 0.4],
  [1.15, 0.4],
  [-1.15, -0.4],
  [1.15, -0.4],
]

/** Corridor MOVE cost -> distinct floor tint. */
export function costToFloorColor(cost: number): string {
  const palette: Record<number, string> = {
    3: '#7dd3fc',
    4: '#86efac',
    5: '#fde047',
    6: '#fdba74',
    8: '#f472b6',
    12: '#c084fc',
    14: '#a78bfa',
  }
  if (palette[cost]) return palette[cost]

  const t = Math.min(1, Math.max(0, (cost - 1) / 19))
  const hue = 190 - t * 190
  return `hsl(${hue} 75% 65%)`
}

function buildCellCostMap(scenario: Scenario): Map<string, number> {
  const map = new Map<string, number>()
  const corridorSet = new Set(
    scenario.layout.corridor_cells.map(([x, z]) => cellKey(x, z)),
  )

  for (const c of scenario.corridors) {
    const path =
      scenario.layout.paths[`${c.from}-${c.to}`] ??
      scenario.layout.paths[`${c.to}-${c.from}`]
    if (!path) continue
    for (const [gx, gz] of path) {
      const key = cellKey(gx, gz)
      if (!corridorSet.has(key)) continue
      const prev = map.get(key)
      if (prev === undefined || c.cost < prev) {
        map.set(key, c.cost)
      }
    }
  }
  return map
}

interface LabelEntry {
  obj: CSS2DObject
  el: HTMLDivElement
  name: string
  lastState: string
  lastColor: string
  lastVisible: boolean
}

interface DoorVisual {
  group: THREE.Group
  closedY: number
  openY: number
  color: string
  label: LabelEntry
}

interface PanelVisual {
  group: THREE.Group
  material: THREE.MeshStandardMaterial
  label: LabelEntry
}

interface StationVisual {
  group: THREE.Group
  indicatorMat: THREE.MeshStandardMaterial
  label: LabelEntry
}

interface ChargerVisual {
  group: THREE.Group
  spinner: THREE.Group
  label: LabelEntry
}

interface KeyVisual {
  group: THREE.Group
  startingZone: string
  homePos: [number, number, number]
  color: string
  label: LabelEntry
}

interface ToolVisual {
  group: THREE.Group
  startingZone: string
  homePos: [number, number, number]
  label: LabelEntry
}

interface MaterialVisual {
  group: THREE.Group
  type: MaterialType
  startingZone: string
  homePos: [number, number, number]
  color: string
  cubes: THREE.Mesh[]
  label: LabelEntry
}

export class SceneManager {
  readonly scene: THREE.Scene
  readonly labelRenderer: CSS2DRenderer

  private readonly worldRoot = new THREE.Group()
  private readonly disposablesGeo = new Set<THREE.BufferGeometry>()
  private readonly disposablesMat = new Set<THREE.Material>()

  private scenario: Scenario | null = null

  private readonly doors = new Map<string, DoorVisual>()
  private readonly panels = new Map<string, PanelVisual>()
  private readonly stations = new Map<string, StationVisual>()
  private readonly chargers = new Map<string, ChargerVisual>()
  private readonly keys = new Map<string, KeyVisual>()
  private readonly tools = new Map<string, ToolVisual>()
  private readonly materials = new Map<string, MaterialVisual>()
  private readonly labels: LabelEntry[] = []

  // Static entity positions per zone so dropped items avoid overlapping stations/panels/chargers
  private readonly zoneObstacles = new Map<string, [number, number][]>()

  // Reusable per-sync collections to avoid unnecessary churn
  private readonly droppedByZone = new Map<string, { kind: 'key' | 'tool' | 'mat'; id: string }[]>()

  constructor(container: HTMLElement) {
    this.scene = new THREE.Scene()
    this.scene.background = new THREE.Color('#dbe4ee')
    this.worldRoot.name = 'ScenarioWorld'
    this.scene.add(this.worldRoot)

    // Lighting — NO shadow maps anywhere
    const ambient = new THREE.AmbientLight(0xffffff, 0.85)
    const directional = new THREE.DirectionalLight(0xffffff, 0.9)
    directional.position.set(14, 20, 10)
    const hemi = new THREE.HemisphereLight('#f8fafc', '#94a3b8', 0.4)
    this.scene.add(ambient, directional, hemi)

    this.labelRenderer = new CSS2DRenderer()
    this.labelRenderer.domElement.className = 'css2d-layer'
    this.labelRenderer.domElement.style.position = 'absolute'
    this.labelRenderer.domElement.style.inset = '0'
    this.labelRenderer.domElement.style.pointerEvents = 'none'
    this.labelRenderer.domElement.style.zIndex = '1'

    const width = Math.max(1, container.clientWidth)
    const height = Math.max(1, container.clientHeight)
    this.labelRenderer.setSize(width, height)
    container.appendChild(this.labelRenderer.domElement)
  }

  private trackGeo<T extends THREE.BufferGeometry>(geo: T): T {
    this.disposablesGeo.add(geo)
    return geo
  }

  private trackMat<T extends THREE.Material>(mat: T): T {
    this.disposablesMat.add(mat)
    return mat
  }

  private createLabel(
    name: string,
    state: string,
    position: [number, number, number],
    color: string,
  ): LabelEntry {
    const el = document.createElement('div')
    el.className = 'css2d-label'
    el.style.fontFamily = "'JetBrains Mono', monospace"
    el.style.fontSize = '11px'
    el.style.fontWeight = '700'
    el.style.letterSpacing = '0.04em'
    el.style.color = color
    el.style.textShadow = '0 0 6px rgba(0,0,0,0.85), 0 1px 2px rgba(0,0,0,0.9)'
    el.style.whiteSpace = 'nowrap'
    el.style.userSelect = 'none'
    el.style.pointerEvents = 'none'
    el.textContent = `${name}[${state}]`

    const obj = new CSS2DObject(el)
    obj.position.set(position[0], position[1], position[2])

    const entry: LabelEntry = {
      obj,
      el,
      name,
      lastState: state,
      lastColor: color,
      lastVisible: true,
    }
    this.labels.push(entry)
    return entry
  }

  private setLabelState(
    entry: LabelEntry,
    visible: boolean,
    state?: string,
    color?: string,
  ): void {
    if (entry.lastVisible !== visible) {
      entry.lastVisible = visible
      entry.obj.visible = visible
      entry.el.style.display = visible ? '' : 'none'
    }
    if (!visible) return
    if (state !== undefined && state !== entry.lastState) {
      entry.lastState = state
      entry.el.textContent = `${entry.name}[${state}]`
    }
    if (color !== undefined && color !== entry.lastColor) {
      entry.lastColor = color
      entry.el.style.color = color
    }
  }

  private clearScenario(): void {
    for (const label of this.labels) {
      label.obj.removeFromParent()
      label.el.remove()
    }
    this.labels.length = 0

    this.worldRoot.clear()
    this.doors.clear()
    this.panels.clear()
    this.stations.clear()
    this.chargers.clear()
    this.keys.clear()
    this.tools.clear()
    this.materials.clear()
    this.zoneObstacles.clear()

    for (const geo of this.disposablesGeo) geo.dispose()
    for (const mat of this.disposablesMat) mat.dispose()
    this.disposablesGeo.clear()
    this.disposablesMat.clear()
  }

  buildScenario(scenario: Scenario): void {
    this.clearScenario()
    this.scenario = scenario

    const { layout } = scenario
    const cs = layout.cell_size

    // 1. Floors
    const walkable = buildWalkable(layout)
    const costs = buildCellCostMap(scenario)
    const floorGeo = this.trackGeo(new THREE.BoxGeometry(cs * 0.98, 0.1, cs * 0.98))
    const floorMaterials = new Map<string, THREE.MeshStandardMaterial>()

    for (const key of walkable) {
      const [gx, gz] = key.split(',').map(Number)
      const [x, , z] = cellToWorld(gx, gz, cs, 0)
      const cost = costs.get(key)
      const color = cost !== undefined ? costToFloorColor(cost) : ROOM_FLOOR
      let mat = floorMaterials.get(color)
      if (!mat) {
        mat = this.trackMat(new THREE.MeshStandardMaterial({ color, roughness: 0.85 }))
        floorMaterials.set(color, mat)
      }
      const tile = new THREE.Mesh(floorGeo, mat)
      tile.position.set(x, -0.05, z)
      this.worldRoot.add(tile)
    }

    // 2. Walls
    const walls = generateWalls(layout)
    const wallMat = this.trackMat(
      new THREE.MeshStandardMaterial({ color: '#c5ccd6', roughness: 0.65 }),
    )
    for (const w of walls) {
      const geo = this.trackGeo(new THREE.BoxGeometry(w.w, w.h, w.d))
      const mesh = new THREE.Mesh(geo, wallMat)
      mesh.position.set(w.x, w.y, w.z)
      this.worldRoot.add(mesh)
    }

    // 3. Zone Markers
    const markerGeo = this.trackGeo(new THREE.CircleGeometry(0.3, 16))
    const markerMat = this.trackMat(
      new THREE.MeshBasicMaterial({
        color: '#94a3b8',
        transparent: true,
        opacity: 0.3,
      }),
    )
    for (const z of scenario.zones) {
      const c = layout.centers[z.id]
      if (!c) continue
      const marker = new THREE.Mesh(markerGeo, markerMat)
      marker.position.set(c[0], 0.02, c[2])
      marker.rotation.x = -Math.PI / 2
      this.worldRoot.add(marker)
      this.zoneObstacles.set(z.id, [])
    }

    const recordObstacle = (zoneId: string, pos: [number, number, number]) => {
      const list = this.zoneObstacles.get(zoneId) ?? []
      list.push([pos[0], pos[2]])
      this.zoneObstacles.set(zoneId, list)
    }

    // 4. Sliding Doors
    for (const door of scenario.doors) {
      const pos = layout.door_positions[door.id]
      if (!pos) continue
      const hex = COLOR_MAP[door.color] ?? door.color
      const height = pos.height ?? 1.55
      const [wx, , wz] = cellToWorld(pos.gx, pos.gz, cs, 0)
      const closedY = height / 2
      const openY = -height / 2 - 0.05

      const group = new THREE.Group()
      group.position.set(wx, door.state === 'OPEN' ? openY : closedY, wz)

      const size: [number, number, number] =
        pos.axis === 'x' ? [0.18, height, cs * 0.92] : [cs * 0.92, height, 0.18]
      const doorGeo = this.trackGeo(new THREE.BoxGeometry(...size))
      const doorMat = this.trackMat(
        new THREE.MeshStandardMaterial({
          color: hex,
          transparent: true,
          opacity: 0.5,
          emissive: hex,
          emissiveIntensity: 0.25,
          roughness: 0.2,
          metalness: 0.4,
        }),
      )
      group.add(new THREE.Mesh(doorGeo, doorMat))

      const label = this.createLabel(
        door.id,
        door.state,
        [0, height / 2 + 0.35, 0],
        hex,
      )
      group.add(label.obj)
      this.worldRoot.add(group)
      this.doors.set(door.id, { group, closedY, openY, color: hex, label })
    }

    // 5. Panels
    const panelGeo = this.trackGeo(new THREE.BoxGeometry(0.15, 0.7, 0.55))
    for (const panel of scenario.panels) {
      const offset = itemWorldPos(layout, panel.id, 0.9)
      if (!offset) continue
      recordObstacle(panel.zone, offset)

      const hex = panel.state === 'OK' ? COLOR_MAP.blue : COLOR_MAP.red
      const group = new THREE.Group()
      group.position.set(...offset)

      const mat = this.trackMat(
        new THREE.MeshStandardMaterial({
          color: hex,
          emissive: hex,
          emissiveIntensity: 0.55,
        }),
      )
      group.add(new THREE.Mesh(panelGeo, mat))

      const label = this.createLabel(panel.id, panel.state, [0.4, 0.6, 0], hex)
      group.add(label.obj)
      this.worldRoot.add(group)
      this.panels.set(panel.id, { group, material: mat, label })
    }

    // 6. Stations
    for (const station of scenario.stations) {
      const offset = itemWorldPos(layout, station.id, 0)
      if (!offset) continue
      recordObstacle(station.zone, offset)

      const hex = station.state === 'ONLINE' ? COLOR_MAP.green : COLOR_MAP.red
      const group = new THREE.Group()
      group.position.set(...offset)

      const indicatorMat = this.trackMat(
        new THREE.MeshStandardMaterial({
          color: hex,
          emissive: hex,
          emissiveIntensity:
            station.kind === 'generator'
              ? 0.9
              : station.kind === 'command'
                ? 0.8
                : 0.6,
        }),
      )

      if (station.kind === 'generator') {
        const bodyGeo = this.trackGeo(new THREE.CylinderGeometry(0.35, 0.4, 0.9, 8))
        const bodyMat = this.trackMat(
          new THREE.MeshStandardMaterial({ color: '#64748b', metalness: 0.5 }),
        )
        const body = new THREE.Mesh(bodyGeo, bodyMat)
        body.position.set(0, 0.45, 0)

        const orbGeo = this.trackGeo(new THREE.SphereGeometry(0.22, 12, 12))
        const orb = new THREE.Mesh(orbGeo, indicatorMat)
        orb.position.set(0, 1.0, 0)
        group.add(body, orb)
      } else if (station.kind === 'command') {
        const deskGeo = this.trackGeo(new THREE.BoxGeometry(0.7, 0.7, 0.5))
        const deskMat = this.trackMat(
          new THREE.MeshStandardMaterial({ color: '#475569' }),
        )
        const desk = new THREE.Mesh(deskGeo, deskMat)
        desk.position.set(0, 0.35, 0)

        const screenGeo = this.trackGeo(new THREE.BoxGeometry(0.5, 0.25, 0.08))
        const screen = new THREE.Mesh(screenGeo, indicatorMat)
        screen.position.set(0, 0.75, 0.1)
        group.add(desk, screen)
      } else {
        const baseGeo = this.trackGeo(new THREE.BoxGeometry(0.55, 0.5, 0.55))
        const baseMat = this.trackMat(
          new THREE.MeshStandardMaterial({ color: '#334155' }),
        )
        const base = new THREE.Mesh(baseGeo, baseMat)
        base.position.set(0, 0.25, 0)

        const barrelGeo = this.trackGeo(new THREE.CylinderGeometry(0.08, 0.1, 0.8, 8))
        const barrel = new THREE.Mesh(barrelGeo, indicatorMat)
        barrel.position.set(0, 0.7, 0)
        barrel.rotation.z = Math.PI / 2
        group.add(base, barrel)
      }

      const label = this.createLabel(station.id, station.state, [0, 1.5, 0], hex)
      group.add(label.obj)
      this.worldRoot.add(group)
      this.stations.set(station.id, { group, indicatorMat, label })
    }

    // 7. Chargers
    const chargerBaseGeo = this.trackGeo(new THREE.CylinderGeometry(0.35, 0.4, 0.3, 8))
    const chargerBaseMat = this.trackMat(
      new THREE.MeshStandardMaterial({ color: '#1e293b' }),
    )
    const boltVGeo = this.trackGeo(new THREE.BoxGeometry(0.12, 0.35, 0.08))
    const boltHGeo = this.trackGeo(new THREE.BoxGeometry(0.2, 0.1, 0.08))
    const boltMat = this.trackMat(
      new THREE.MeshStandardMaterial({
        color: '#fbbf24',
        emissive: '#f59e0b',
        emissiveIntensity: 1,
      }),
    )

    for (const charger of scenario.chargers) {
      const offset = itemWorldPos(layout, charger.id, 0)
      if (!offset) continue
      recordObstacle(charger.zone, offset)

      const group = new THREE.Group()
      group.position.set(...offset)

      const base = new THREE.Mesh(chargerBaseGeo, chargerBaseMat)
      base.position.set(0, 0.15, 0)

      const spinner = new THREE.Group()
      spinner.position.set(0, 0.55, 0)
      const boltV = new THREE.Mesh(boltVGeo, boltMat)
      const boltH = new THREE.Mesh(boltHGeo, boltMat)
      boltH.position.set(0.08, -0.12, 0)
      spinner.add(boltV, boltH)

      const label = this.createLabel(charger.id, 'READY', [0, 1.1, 0], '#fbbf24')
      group.add(base, spinner, label.obj)
      this.worldRoot.add(group)
      this.chargers.set(charger.id, { group, spinner, label })
    }

    // 8. Ground Keys
    const keyGeo = this.trackGeo(new THREE.OctahedronGeometry(0.22, 0))
    for (const k of scenario.keys) {
      const homePos =
        itemWorldPos(layout, k.id, 0.4) ??
        ([layout.centers[k.zone]?.[0] ?? 0, 0.4, layout.centers[k.zone]?.[2] ?? 0] as [
          number,
          number,
          number,
        ])
      const hex = COLOR_MAP[k.color] ?? k.color

      const group = new THREE.Group()
      group.position.set(...homePos)

      const mat = this.trackMat(
        new THREE.MeshStandardMaterial({
          color: hex,
          emissive: hex,
          emissiveIntensity: 0.7,
        }),
      )
      group.add(new THREE.Mesh(keyGeo, mat))

      const label = this.createLabel(k.id, k.color.toUpperCase(), [0, 0.55, 0], hex)
      group.add(label.obj)
      this.worldRoot.add(group)
      this.keys.set(k.id, {
        group,
        startingZone: k.zone,
        homePos,
        color: hex,
        label,
      })
    }

    // 9. Ground Tools
    const toolBodyGeo = this.trackGeo(new THREE.BoxGeometry(0.35, 0.2, 0.15))
    const toolHandleGeo = this.trackGeo(new THREE.BoxGeometry(0.1, 0.25, 0.08))
    const toolBodyMat = this.trackMat(
      new THREE.MeshStandardMaterial({
        color: '#94a3b8',
        metalness: 0.6,
        roughness: 0.3,
      }),
    )
    const toolHandleMat = this.trackMat(
      new THREE.MeshStandardMaterial({ color: '#f97316' }),
    )

    for (const tool of scenario.tools) {
      const homePos =
        itemWorldPos(layout, tool.id, 0.35) ??
        ([
          layout.centers[tool.zone]?.[0] ?? 0,
          0.35,
          layout.centers[tool.zone]?.[2] ?? 0,
        ] as [number, number, number])

      const group = new THREE.Group()
      group.position.set(...homePos)
      const body = new THREE.Mesh(toolBodyGeo, toolBodyMat)
      const handle = new THREE.Mesh(toolHandleGeo, toolHandleMat)
      handle.position.set(0.15, 0.12, 0)
      group.add(body, handle)

      const label = this.createLabel(tool.id, 'READY', [0, 0.5, 0], '#fb923c')
      group.add(label.obj)
      this.worldRoot.add(group)
      this.tools.set(tool.id, {
        group,
        startingZone: tool.zone,
        homePos,
        label,
      })
    }

    // 10. Ground Materials
    const matBoxGeo = this.trackGeo(new THREE.BoxGeometry(0.18, 0.12, 0.18))
    for (const matStack of scenario.materials) {
      const homePos =
        itemWorldPos(layout, matStack.type, 0.3) ??
        ([
          layout.centers[matStack.zone]?.[0] ?? 0,
          0.3,
          layout.centers[matStack.zone]?.[2] ?? 0,
        ] as [number, number, number])
      const hex = MATERIAL_COLORS[matStack.type] ?? '#ffffff'

      const group = new THREE.Group()
      group.position.set(...homePos)
      const mat = this.trackMat(
        new THREE.MeshStandardMaterial({
          color: hex,
          emissive: hex,
          emissiveIntensity: 0.3,
        }),
      )

      const cubes: THREE.Mesh[] = []
      for (let i = 0; i < 3; i++) {
        const cube = new THREE.Mesh(matBoxGeo, mat)
        cube.position.set(i * 0.12, i * 0.08, 0)
        cube.visible = i < matStack.count
        group.add(cube)
        cubes.push(cube)
      }

      const label = this.createLabel(
        matStack.type,
        `x${matStack.count}`,
        [0, 0.45, 0],
        hex,
      )
      group.add(label.obj)
      this.worldRoot.add(group)
      this.materials.set(matStack.type, {
        group,
        type: matStack.type,
        startingZone: matStack.zone,
        homePos,
        color: hex,
        cubes,
        label,
      })
    }
  }

  private resolveDroppedSlotPosition(
    zoneId: string,
    slotIndex: number,
    y: number,
  ): [number, number, number] {
    const center = this.scenario?.layout.centers[zoneId] ?? [0, 0, 0]
    const obstacles = this.zoneObstacles.get(zoneId) ?? []

    let validCount = 0
    for (let ring = 0; ring < 3; ring++) {
      const scale = 1 + ring * 0.55
      for (let i = 0; i < DROP_SLOT_OFFSETS.length; i++) {
        const [ox, oz] = DROP_SLOT_OFFSETS[i]
        const wx = center[0] + ox * scale
        const wz = center[2] + oz * scale

        let blocked = false
        for (let j = 0; j < obstacles.length; j++) {
          const dx = wx - obstacles[j][0]
          const dz = wz - obstacles[j][1]
          if (dx * dx + dz * dz < 0.28) {
            blocked = true
            break
          }
        }
        if (blocked) continue

        if (validCount === slotIndex) {
          return [wx, y, wz]
        }
        validCount++
      }
    }

    const fallback = DROP_SLOT_OFFSETS[slotIndex % DROP_SLOT_OFFSETS.length]
    return [center[0] + fallback[0], y, center[2] + fallback[1]]
  }

  syncRuntime(
    runtime: WorldRuntime,
    dt: number,
    elapsedSec = 0,
    immediate = false,
  ): void {
    const safeDt = Math.min(Math.max(dt, 0), 0.1)
    const lerpAlpha = immediate ? 1 : Math.min(1, safeDt * 5)

    // Doors
    for (const [id, entry] of this.doors) {
      const state = runtime.doors[id] ?? 'CLOSED'
      const targetY = state === 'OPEN' ? entry.openY : entry.closedY
      entry.group.position.y += (targetY - entry.group.position.y) * lerpAlpha
      this.setLabelState(entry.label, true, state, entry.color)
    }

    // Panels
    for (const [id, entry] of this.panels) {
      const state = runtime.panels[id] ?? 'DAMAGED'
      const hex = state === 'OK' ? COLOR_MAP.blue : COLOR_MAP.red
      entry.material.color.set(hex)
      entry.material.emissive.set(hex)
      this.setLabelState(entry.label, true, state, hex)
    }

    // Stations
    for (const [id, entry] of this.stations) {
      const state = runtime.stations[id] ?? 'OFFLINE'
      const hex = state === 'ONLINE' ? COLOR_MAP.green : COLOR_MAP.red
      entry.indicatorMat.color.set(hex)
      entry.indicatorMat.emissive.set(hex)
      this.setLabelState(entry.label, true, state, hex)
    }

    // Chargers
    for (const entry of this.chargers.values()) {
      entry.spinner.rotation.y = elapsedSec
    }

    // Collect items dropped away from their starting zone for deterministic slot layout
    this.droppedByZone.clear()

    for (const [id, entry] of this.keys) {
      const zone = runtime.groundKeys[id]
      if (!zone) {
        entry.group.visible = false
        this.setLabelState(entry.label, false)
        continue
      }
      entry.group.visible = true
      entry.group.rotation.y = elapsedSec * 1.5
      this.setLabelState(entry.label, true)
      if (zone === entry.startingZone) {
        entry.group.position.set(
          entry.homePos[0],
          entry.homePos[1] + Math.sin(elapsedSec * 2) * 0.08,
          entry.homePos[2],
        )
      } else {
        const list = this.droppedByZone.get(zone) ?? []
        list.push({ kind: 'key', id })
        this.droppedByZone.set(zone, list)
      }
    }

    for (const [id, entry] of this.tools) {
      const zone = runtime.groundTools[id]
      if (!zone) {
        entry.group.visible = false
        this.setLabelState(entry.label, false)
        continue
      }
      entry.group.visible = true
      this.setLabelState(entry.label, true)
      if (zone === entry.startingZone) {
        entry.group.position.set(...entry.homePos)
      } else {
        const list = this.droppedByZone.get(zone) ?? []
        list.push({ kind: 'tool', id })
        this.droppedByZone.set(zone, list)
      }
    }

    for (const [type, entry] of this.materials) {
      const mat = runtime.groundMaterials[type]
      if (!mat || mat.count <= 0) {
        entry.group.visible = false
        this.setLabelState(entry.label, false)
        continue
      }
      entry.group.visible = true
      for (let i = 0; i < entry.cubes.length; i++) {
        entry.cubes[i].visible = i < mat.count
      }
      this.setLabelState(entry.label, true, `x${mat.count}`, entry.color)
      if (mat.zone === entry.startingZone) {
        entry.group.position.set(...entry.homePos)
      } else {
        const list = this.droppedByZone.get(mat.zone) ?? []
        list.push({ kind: 'mat', id: type })
        this.droppedByZone.set(mat.zone, list)
      }
    }

    // Assign deterministic non-overlapping slots for all items dropped in another zone
    for (const [zone, items] of this.droppedByZone) {
      items.sort((a, b) => a.id.localeCompare(b.id))
      for (let idx = 0; idx < items.length; idx++) {
        const ref = items[idx]
        if (ref.kind === 'key') {
          const entry = this.keys.get(ref.id)
          if (entry) {
            const [wx, wy, wz] = this.resolveDroppedSlotPosition(
              zone,
              idx,
              entry.homePos[1] + Math.sin(elapsedSec * 2) * 0.08,
            )
            entry.group.position.set(wx, wy, wz)
          }
        } else if (ref.kind === 'tool') {
          const entry = this.tools.get(ref.id)
          if (entry) {
            const [wx, wy, wz] = this.resolveDroppedSlotPosition(
              zone,
              idx,
              entry.homePos[1],
            )
            entry.group.position.set(wx, wy, wz)
          }
        } else {
          const entry = this.materials.get(ref.id)
          if (entry) {
            const [wx, wy, wz] = this.resolveDroppedSlotPosition(
              zone,
              idx,
              entry.homePos[1],
            )
            entry.group.position.set(wx, wy, wz)
          }
        }
      }
    }
  }

  getStepTargetPosition(
    step: PlanStep,
    runtime: WorldRuntime,
  ): [number, number, number] {
    if (!this.scenario) return [...runtime.robotPosition]
    const layout = this.scenario.layout

    if (step.op === 'PICKUP' && step.item) {
      const k = this.keys.get(step.item)
      if (k && k.group.visible) {
        return [k.group.position.x, k.group.position.y, k.group.position.z]
      }
      const t = this.tools.get(step.item)
      if (t && t.group.visible) {
        return [t.group.position.x, t.group.position.y, t.group.position.z]
      }
      const m = this.materials.get(step.item)
      if (m && m.group.visible) {
        return [m.group.position.x, m.group.position.y, m.group.position.z]
      }
      const pos = itemWorldPos(layout, step.item, 0.4)
      if (pos) return pos
    }

    if (step.op === 'DROP' && step.item) {
      const k = this.keys.get(step.item)
      if (k && k.group.visible) {
        return [k.group.position.x, k.group.position.y, k.group.position.z]
      }
      const t = this.tools.get(step.item)
      if (t && t.group.visible) {
        return [t.group.position.x, t.group.position.y, t.group.position.z]
      }
      const m = this.materials.get(step.item)
      if (m && m.group.visible) {
        return [m.group.position.x, m.group.position.y, m.group.position.z]
      }
    }

    if (step.op === 'INTERACT' && step.target) {
      if (step.action === 'OPEN_DOOR') {
        const doorPos = layout.door_positions[step.target]
        if (doorPos) {
          const [wx, , wz] = cellToWorld(doorPos.gx, doorPos.gz, layout.cell_size, 0)
          return [wx, (doorPos.height ?? 1.55) * 0.5, wz]
        }
      }
      if (step.action === 'REPAIR') {
        return itemWorldPos(layout, step.target, 0.9) ?? [...runtime.robotPosition]
      }
      if (step.action === 'ACTIVATE') {
        return itemWorldPos(layout, step.target, 0.75) ?? [...runtime.robotPosition]
      }
      if (step.action === 'RECHARGE') {
        return itemWorldPos(layout, step.target, 0.6) ?? [...runtime.robotPosition]
      }
    }

    return [...runtime.robotPosition]
  }

  getStepVfxColor(step: PlanStep): string {
    if (!this.scenario) return '#22d3ee'
    if (step.op === 'PICKUP' || step.op === 'DROP') {
      const key = this.scenario.keys.find((k) => k.id === step.item)
      if (key) return COLOR_MAP[key.color] ?? key.color
      if (step.item && MATERIAL_COLORS[step.item]) return MATERIAL_COLORS[step.item]
      return '#fb923c'
    }
    if (step.op === 'INTERACT') {
      if (step.action === 'OPEN_DOOR') {
        const door = this.scenario.doors.find((d) => d.id === step.target)
        return door ? (COLOR_MAP[door.color] ?? door.color) : COLOR_MAP.cyan
      }
      if (step.action === 'REPAIR') return COLOR_MAP.blue
      if (step.action === 'ACTIVATE') return COLOR_MAP.green
      if (step.action === 'RECHARGE') return '#fbbf24'
    }
    return '#22d3ee'
  }

  renderLabels(camera: THREE.Camera): void {
    this.labelRenderer.render(this.scene, camera)
  }

  resize(width: number, height: number): void {
    this.labelRenderer.setSize(Math.max(1, width), Math.max(1, height))
  }

  dispose(): void {
    this.clearScenario()
    this.scene.remove(this.worldRoot)
    this.labelRenderer.domElement.remove()
    this.scenario = null
  }
}
