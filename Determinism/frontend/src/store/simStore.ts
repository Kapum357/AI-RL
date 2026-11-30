import { create } from 'zustand'
import type { EngineHudSnapshot } from '../engine/types'
import type {
  LogEntry,
  PlanStep,
  Scenario,
  SolveResponse,
  WorldRuntime,
} from '../types'

const INITIAL_LOG: LogEntry = {
  index: 0,
  text: '[000] System initialized. Awaiting plan...',
  level: 'info',
}

function buildRuntime(scenario: Scenario): WorldRuntime {
  const center = scenario.layout.centers[scenario.robot.start] ?? [0, 0, 0]
  const groundKeys: Record<string, string> = {}
  for (const k of scenario.keys) groundKeys[k.id] = k.zone
  const groundTools: Record<string, string> = {}
  for (const t of scenario.tools) groundTools[t.id] = t.zone
  const groundMaterials: Record<string, { type: 'FUSE' | 'CHIP' | 'CABLE'; count: number; zone: string }> = {}
  for (const m of scenario.materials) {
    groundMaterials[m.type] = { type: m.type, count: m.count, zone: m.zone }
  }
  const doors: Record<string, 'CLOSED' | 'OPEN'> = {}
  for (const d of scenario.doors) doors[d.id] = d.state
  const panels: Record<string, 'DAMAGED' | 'OK'> = {}
  for (const p of scenario.panels) panels[p.id] = p.state
  const stations: Record<string, 'OFFLINE' | 'ONLINE'> = {}
  for (const s of scenario.stations) stations[s.id] = s.state

  return {
    robotZone: scenario.robot.start,
    battery: scenario.robot.battery_start,
    energySpent: 0,
    payload: [],
    doors,
    panels,
    stations,
    groundKeys,
    groundTools,
    groundMaterials,
    robotPosition: [center[0], 0.35, center[2]],
    robotYaw: 0,
  }
}

interface SimState {
  scenario: Scenario | null
  runtime: WorldRuntime | null
  plan: PlanStep[]
  totalCost: number
  stepIndex: number
  totalSteps: number
  progress: number
  playing: boolean
  hasPlan: boolean
  loading: boolean
  speed: number
  muted: boolean
  log: LogEntry[]
  preambleLogs: LogEntry[]
  error: string | null
  goalCompleted: boolean

  loadScenario: (scenario: Scenario) => void
  reset: () => void
  setPlan: (response: SolveResponse) => void
  setLoading: (loading: boolean) => void
  setSpeed: (v: number) => void
  setMuted: (muted: boolean) => void
  appendLog: (entry: Omit<LogEntry, 'index'>) => void
  setError: (msg: string | null) => void
  syncFromEngine: (snapshot: EngineHudSnapshot) => void
}

function mergeLogs(preamble: LogEntry[], stepLogs: LogEntry[]): LogEntry[] {
  const combined: LogEntry[] = []
  let idx = 0
  for (const entry of preamble) {
    combined.push({ ...entry, index: idx++ })
  }
  for (const entry of stepLogs) {
    combined.push({ ...entry, index: idx++ })
  }
  return combined
}

export const useSimStore = create<SimState>((set, get) => ({
  scenario: null,
  runtime: null,
  plan: [],
  totalCost: 0,
  stepIndex: 0,
  totalSteps: 0,
  progress: 0,
  playing: false,
  hasPlan: false,
  loading: false,
  speed: 1,
  muted: true,
  log: [INITIAL_LOG],
  preambleLogs: [INITIAL_LOG],
  error: null,
  goalCompleted: false,

  loadScenario: (scenario) => {
    const runtime = buildRuntime(scenario)
    const preamble = [INITIAL_LOG]
    set({
      scenario,
      runtime,
      plan: [],
      totalCost: 0,
      stepIndex: 0,
      totalSteps: 0,
      progress: 0,
      playing: false,
      hasPlan: false,
      loading: false,
      error: null,
      goalCompleted: false,
      preambleLogs: preamble,
      log: preamble,
    })
  },

  reset: () => {
    const { scenario, hasPlan } = get()
    if (!scenario) return
    if (!hasPlan) {
      get().loadScenario(scenario)
      return
    }
    const runtime = buildRuntime(scenario)
    const preamble = get().preambleLogs
    set({
      runtime,
      stepIndex: 0,
      progress: 0,
      playing: false,
      error: null,
      goalCompleted: false,
      log: mergeLogs(preamble, []),
    })
  },

  setPlan: (response) => {
    set({
      plan: response.steps,
      totalCost: response.total_cost,
      totalSteps: response.steps.length,
      stepIndex: 0,
      progress: 0,
      hasPlan: response.solution_found && response.steps.length > 0,
      goalCompleted: false,
      error: response.solution_found ? null : (response.message ?? 'FAILURE'),
    })
  },

  setLoading: (loading) => set({ loading }),
  setSpeed: (speed) => set({ speed }),
  setMuted: (muted) => set({ muted }),
  setError: (error) => set({ error }),

  appendLog: (entry) => {
    const preamble = get().preambleLogs
    const nextPreamble = [...preamble, { ...entry, index: preamble.length }]
    const currentLogs = get().log
    const stepLogCount = Math.max(0, currentLogs.length - preamble.length)
    const stepLogs = stepLogCount > 0 ? currentLogs.slice(preamble.length) : []
    set({
      preambleLogs: nextPreamble,
      log: mergeLogs(nextPreamble, stepLogs),
    })
  },

  syncFromEngine: (snapshot) => {
    const state = get()
    const preamble =
      snapshot.stepLogs.length > 0 && snapshot.stepLogs[0]?.text.startsWith('[000]')
        ? []
        : state.preambleLogs
    set({
      runtime: snapshot.runtime ?? state.runtime,
      stepIndex: snapshot.stepIndex,
      totalSteps: snapshot.totalSteps,
      progress: snapshot.progress,
      playing: snapshot.playing,
      hasPlan: snapshot.hasPlan,
      totalCost: snapshot.totalCost,
      speed: snapshot.speed,
      muted: snapshot.muted,
      error: snapshot.error,
      goalCompleted: snapshot.goalCompleted,
      log: mergeLogs(preamble, snapshot.stepLogs),
    })
  },
}))

export { buildRuntime }
