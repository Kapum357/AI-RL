import type { LogEntry, PlanStep, Scenario, WorldRuntime } from '../types'

export type AudioCue =
  | 'moveTick'
  | 'pickup'
  | 'drop'
  | 'openDoor'
  | 'repair'
  | 'activate'
  | 'recharge'
  | 'error'
  | 'complete'

export interface TimelineSnapshot {
  stepIndex: number
  timeSec: number
  runtime: WorldRuntime
  step: PlanStep | null
  logEntry: LogEntry | null
  stepLogs: LogEntry[]
  goalCompleted: boolean
  error: string | null
}

export interface MoveWaypointSubsegment {
  kind: 'turn' | 'translate'
  startTime: number
  endTime: number
  fromPos: [number, number, number]
  toPos: [number, number, number]
  fromYaw: number
  toYaw: number
  cellIndex: number
}

export interface TimelineMoveSegment {
  kind: 'MOVE'
  stepIndex: number
  step: PlanStep
  startTime: number
  endTime: number
  commitTime: number
  pathCells: [number, number][]
  subsegments: MoveWaypointSubsegment[]
  startYaw: number
  endYaw: number
  startPos: [number, number, number]
  endPos: [number, number, number]
}

export type DiscreteActionKind =
  | 'PICKUP'
  | 'DROP'
  | 'OPEN_DOOR'
  | 'REPAIR'
  | 'ACTIVATE'
  | 'RECHARGE'
  | 'ERROR'

export interface TimelineActionSegment {
  kind: 'ACTION'
  actionKind: DiscreteActionKind
  stepIndex: number
  step: PlanStep
  startTime: number
  endTime: number
  commitTime: number
  cue: AudioCue
  targetPosition: [number, number, number]
  robotPosition: [number, number, number]
  robotYaw: number
  failed?: boolean
  error?: string
}

export type TimelineSegment = TimelineMoveSegment | TimelineActionSegment

export type ActionEventKind = 'moveTick' | 'action' | 'stepComplete' | 'error' | 'complete'

export interface ActionEvent {
  kind: ActionEventKind
  timeSec: number
  stepIndex: number
  step: PlanStep | null
  cue: AudioCue | null
  position: [number, number, number]
  action?: DiscreteActionKind
  error?: string
}

export interface TimelineData {
  scenario: Scenario
  steps: PlanStep[]
  snapshots: TimelineSnapshot[]
  segments: TimelineSegment[]
  events: ActionEvent[]
  totalSteps: number
  totalDuration: number
  totalCost: number
  goalCompleted: boolean
  compileError: string | null
}

export interface TimelineEvalResult {
  timeSec: number
  stepIndex: number
  runtime: WorldRuntime
  robotPosition: [number, number, number]
  robotYaw: number
  isMoving: boolean
  activeSegment: TimelineSegment | null
  segmentProgress: number
  goalCompleted: boolean
  error: string | null
  stepLogs: LogEntry[]
}

export interface EngineHudSnapshot {
  runtime: WorldRuntime | null
  stepIndex: number
  totalSteps: number
  progress: number
  timeSec: number
  totalDuration: number
  playing: boolean
  hasPlan: boolean
  totalCost: number
  speed: number
  muted: boolean
  error: string | null
  stepLogs: LogEntry[]
  goalCompleted: boolean
}

export interface EngineEvents {
  hud: EngineHudSnapshot
  action: ActionEvent
  audio: AudioCue
  error: string
  complete: {
    totalCost: number
    energySpent: number
    goalCompleted: boolean
  }
}
