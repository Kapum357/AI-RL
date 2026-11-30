import { applyStep, checkGoal, cloneRuntime } from '../lib/executor'
import { cellToWorld } from '../lib/grid'
import type {
  DoorState,
  LogEntry,
  MaterialType,
  PanelState,
  PlanStep,
  Scenario,
  StationState,
  WorldRuntime,
} from '../types'
import type {
  ActionEvent,
  AudioCue,
  DiscreteActionKind,
  MoveWaypointSubsegment,
  TimelineActionSegment,
  TimelineData,
  TimelineEvalResult,
  TimelineMoveSegment,
  TimelineSegment,
  TimelineSnapshot,
} from './types'

/** Base milliseconds to cross one grid cell at speed 1x. */
export const MS_PER_CELL = 420
/** Base milliseconds per radian of yaw rotation at speed 1x. */
export const MS_PER_RAD = 220

export const ACTION_DURATIONS_SEC: Record<DiscreteActionKind, number> = {
  PICKUP: 0.42,
  DROP: 0.42,
  OPEN_DOOR: 0.56,
  REPAIR: 0.62,
  ACTIVATE: 0.6,
  RECHARGE: 0.68,
  ERROR: 0.4,
}

function normalizeAngle(angle: number): number {
  let a = angle
  while (a > Math.PI) a -= Math.PI * 2
  while (a < -Math.PI) a += Math.PI * 2
  return a
}

function lerp(a: number, b: number, t: number): number {
  return a + (b - a) * t
}

function clamp(value: number, min: number, max: number): number {
  if (!Number.isFinite(value)) return min
  return Math.max(min, Math.min(max, value))
}

/**
 * Construct the initial deterministic WorldRuntime from a Scenario definition.
 */
export function buildRuntime(scenario: Scenario): WorldRuntime {
  const center = scenario.layout.centers[scenario.robot.start] ?? [0, 0, 0]
  const groundKeys: Record<string, string> = {}
  for (const k of scenario.keys) groundKeys[k.id] = k.zone

  const groundTools: Record<string, string> = {}
  for (const t of scenario.tools) groundTools[t.id] = t.zone

  const groundMaterials: Record<
    string,
    { type: MaterialType; count: number; zone: string }
  > = {}
  for (const m of scenario.materials) {
    groundMaterials[m.type] = { type: m.type, count: m.count, zone: m.zone }
  }

  const doors: Record<string, DoorState> = {}
  for (const d of scenario.doors) doors[d.id] = d.state

  const panels: Record<string, PanelState> = {}
  for (const p of scenario.panels) panels[p.id] = p.state

  const stations: Record<string, StationState> = {}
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

export const buildInitialRuntime = buildRuntime

function resolveActionMeta(step: PlanStep): {
  actionKind: DiscreteActionKind
  cue: AudioCue
  durationSec: number
} {
  if (step.op === 'PICKUP') {
    return { actionKind: 'PICKUP', cue: 'pickup', durationSec: ACTION_DURATIONS_SEC.PICKUP }
  }
  if (step.op === 'DROP') {
    return { actionKind: 'DROP', cue: 'drop', durationSec: ACTION_DURATIONS_SEC.DROP }
  }
  if (step.op === 'INTERACT') {
    switch (step.action) {
      case 'OPEN_DOOR':
        return {
          actionKind: 'OPEN_DOOR',
          cue: 'openDoor',
          durationSec: ACTION_DURATIONS_SEC.OPEN_DOOR,
        }
      case 'REPAIR':
        return {
          actionKind: 'REPAIR',
          cue: 'repair',
          durationSec: ACTION_DURATIONS_SEC.REPAIR,
        }
      case 'ACTIVATE':
        return {
          actionKind: 'ACTIVATE',
          cue: 'activate',
          durationSec: ACTION_DURATIONS_SEC.ACTIVATE,
        }
      case 'RECHARGE':
        return {
          actionKind: 'RECHARGE',
          cue: 'recharge',
          durationSec: ACTION_DURATIONS_SEC.RECHARGE,
        }
      default:
        break
    }
  }
  return { actionKind: 'ERROR', cue: 'error', durationSec: ACTION_DURATIONS_SEC.ERROR }
}

function resolveActionTargetPosition(
  scenario: Scenario,
  runtime: WorldRuntime,
  step: PlanStep,
): [number, number, number] {
  const cs = scenario.layout.cell_size
  if (step.op === 'PICKUP' && step.item) {
    const id = step.item
    const keyDef = scenario.keys.find((k) => k.id === id)
    const toolDef = scenario.tools.find((t) => t.id === id)
    const matDef = scenario.materials.find((m) => m.type === id)
    const inStartZone =
      (keyDef && runtime.groundKeys[id] === keyDef.zone) ||
      (toolDef && runtime.groundTools[id] === toolDef.zone) ||
      (matDef && runtime.groundMaterials[id]?.zone === matDef.zone)
    const cell = inStartZone ? scenario.layout.item_cells[id] : undefined
    if (cell) return cellToWorld(cell[0], cell[1], cs, 0.4)
  }

  if (step.op === 'INTERACT' && step.target) {
    if (step.action === 'OPEN_DOOR') {
      const doorPos = scenario.layout.door_positions[step.target]
      if (doorPos) return cellToWorld(doorPos.gx, doorPos.gz, cs, doorPos.height * 0.5)
    }
    const cell = scenario.layout.item_cells[step.target]
    if (cell) return cellToWorld(cell[0], cell[1], cs, 0.7)
  }

  return [...runtime.robotPosition] as [number, number, number]
}

function buildMoveSubsegments(
  pathCells: [number, number][],
  cellSize: number,
  startTime: number,
  startYaw: number,
): {
  subsegments: MoveWaypointSubsegment[]
  endTime: number
  endYaw: number
  startPos: [number, number, number]
  endPos: [number, number, number]
  tickEvents: { timeSec: number; position: [number, number, number] }[]
} {
  const points = pathCells.map(
    ([gx, gz]) => cellToWorld(gx, gz, cellSize, 0.35) as [number, number, number],
  )
  const subsegments: MoveWaypointSubsegment[] = []
  const tickEvents: { timeSec: number; position: [number, number, number] }[] = []

  let t = startTime
  let yaw = normalizeAngle(startYaw)

  for (let i = 0; i < points.length - 1; i++) {
    const a = points[i]
    const b = points[i + 1]
    const dx = b[0] - a[0]
    const dz = b[2] - a[2]
    const targetYaw = Math.atan2(dx, dz)
    const delta = normalizeAngle(targetYaw - yaw)

    if (Math.abs(delta) >= 0.01) {
      const turnDur = (Math.abs(delta) * MS_PER_RAD) / 1000
      subsegments.push({
        kind: 'turn',
        startTime: t,
        endTime: t + turnDur,
        fromPos: [...a],
        toPos: [...a],
        fromYaw: yaw,
        toYaw: yaw + delta,
        cellIndex: i,
      })
      t += turnDur
    }

    yaw = targetYaw
    const moveDur = MS_PER_CELL / 1000
    subsegments.push({
      kind: 'translate',
      startTime: t,
      endTime: t + moveDur,
      fromPos: [...a],
      toPos: [...b],
      fromYaw: yaw,
      toYaw: yaw,
      cellIndex: i + 1,
    })

    // Offset slightly past subsegment start so t=0 boundary still triggers reliably on forward playback
    tickEvents.push({
      timeSec: t + Math.min(0.02, moveDur * 0.25),
      position: [lerp(a[0], b[0], 0.25), a[1], lerp(a[2], b[2], 0.25)],
    })
    t += moveDur
  }

  return {
    subsegments,
    endTime: Math.max(startTime + 0.01, t),
    endYaw: yaw,
    startPos: [...points[0]],
    endPos: [...points[points.length - 1]],
    tickEvents,
  }
}

/**
 * Compile a discrete scenario + plan step sequence into deterministic snapshots,
 * continuous motion/action segments, and ordered playback events.
 */
export function compileTimeline(scenario: Scenario, steps: PlanStep[]): TimelineData {
  const initialRuntime = buildRuntime(scenario)
  const snapshots: TimelineSnapshot[] = [
    {
      stepIndex: 0,
      timeSec: 0,
      runtime: cloneRuntime(initialRuntime),
      step: null,
      logEntry: null,
      stepLogs: [],
      goalCompleted: checkGoal(scenario, initialRuntime),
      error: null,
    },
  ]

  const segments: TimelineSegment[] = []
  const events: ActionEvent[] = []
  let currentRuntime = cloneRuntime(initialRuntime)
  let currentYaw = currentRuntime.robotYaw
  let cursorTime = 0
  let stepLogs: LogEntry[] = []
  let compileError: string | null = null

  for (let i = 0; i < steps.length; i++) {
    const step = steps[i]
    const idxLabel = String(i + 1).padStart(3, '0')
    const result = applyStep(scenario, currentRuntime, step)

    if (!result.ok) {
      const durationSec = ACTION_DURATIONS_SEC.ERROR
      const startTime = cursorTime
      const endTime = startTime + durationSec
      const commitTime = startTime + durationSec * 0.5
      const targetPosition = resolveActionTargetPosition(scenario, currentRuntime, step)

      const errSeg: TimelineActionSegment = {
        kind: 'ACTION',
        actionKind: 'ERROR',
        stepIndex: i,
        step,
        startTime,
        endTime,
        commitTime,
        cue: 'error',
        targetPosition,
        robotPosition: [...currentRuntime.robotPosition],
        robotYaw: currentYaw,
        failed: true,
        error: result.message,
      }
      segments.push(errSeg)

      const errLog: LogEntry = {
        index: stepLogs.length,
        text: `[${idxLabel}] ERROR: ${result.message}`,
        level: 'error',
      }
      stepLogs = [...stepLogs, errLog]

      const failRuntime = cloneRuntime(currentRuntime)
      failRuntime.robotYaw = currentYaw

      snapshots.push({
        stepIndex: i,
        timeSec: endTime,
        runtime: failRuntime,
        step,
        logEntry: errLog,
        stepLogs,
        goalCompleted: checkGoal(scenario, failRuntime),
        error: result.message,
      })

      events.push({
        kind: 'error',
        timeSec: commitTime,
        stepIndex: i,
        step,
        cue: 'error',
        position: targetPosition,
        action: 'ERROR',
        error: result.message,
      })

      cursorTime = endTime
      compileError = result.message
      break
    }

    const isLastStep = i === steps.length - 1
    const okLog: LogEntry = {
      index: stepLogs.length,
      text: `[${idxLabel}] ${result.message}`,
      level: 'ok',
    }
    stepLogs = [...stepLogs, okLog]

    if (step.op === 'MOVE' && result.pathCells && result.pathCells.length >= 2) {
      const built = buildMoveSubsegments(
        result.pathCells,
        scenario.layout.cell_size,
        cursorTime,
        currentYaw,
      )
      const nextRuntime = cloneRuntime(result.runtime)
      nextRuntime.robotYaw = built.endYaw
      currentYaw = built.endYaw

      const moveSeg: TimelineMoveSegment = {
        kind: 'MOVE',
        stepIndex: i,
        step,
        startTime: cursorTime,
        endTime: built.endTime,
        commitTime: built.endTime,
        pathCells: result.pathCells.map(([gx, gz]) => [gx, gz]),
        subsegments: built.subsegments,
        startYaw: built.subsegments[0]?.fromYaw ?? currentYaw,
        endYaw: built.endYaw,
        startPos: built.startPos,
        endPos: [...nextRuntime.robotPosition],
      }
      segments.push(moveSeg)

      for (const tick of built.tickEvents) {
        events.push({
          kind: 'moveTick',
          timeSec: tick.timeSec,
          stepIndex: i,
          step,
          cue: 'moveTick',
          position: tick.position,
        })
      }

      events.push({
        kind: 'stepComplete',
        timeSec: built.endTime,
        stepIndex: i + 1,
        step,
        cue: null,
        position: [...nextRuntime.robotPosition],
      })

      const goalOk = checkGoal(scenario, nextRuntime)
      if (isLastStep) {
        stepLogs = [
          ...stepLogs,
          goalOk
            ? {
                index: stepLogs.length,
                text: `[***] MISSION COMPLETE — all stations ONLINE (spent ${nextRuntime.energySpent})`,
                level: 'ok',
              }
            : {
                index: stepLogs.length,
                text: '[***] Plan finished but goal NOT satisfied',
                level: 'warn',
              },
        ]
      }

      snapshots.push({
        stepIndex: i + 1,
        timeSec: built.endTime,
        runtime: nextRuntime,
        step,
        logEntry: okLog,
        stepLogs,
        goalCompleted: goalOk,
        error: null,
      })

      currentRuntime = nextRuntime
      cursorTime = built.endTime
    } else {
      const meta = resolveActionMeta(step)
      const startTime = cursorTime
      const endTime = startTime + meta.durationSec
      const commitTime = startTime + meta.durationSec * 0.5
      const targetPosition = resolveActionTargetPosition(scenario, currentRuntime, step)
      const nextRuntime = cloneRuntime(result.runtime)
      nextRuntime.robotYaw = currentYaw

      const actionSeg: TimelineActionSegment = {
        kind: 'ACTION',
        actionKind: meta.actionKind,
        stepIndex: i,
        step,
        startTime,
        endTime,
        commitTime,
        cue: meta.cue,
        targetPosition,
        robotPosition: [...currentRuntime.robotPosition],
        robotYaw: currentYaw,
      }
      segments.push(actionSeg)

      events.push({
        kind: 'action',
        timeSec: commitTime,
        stepIndex: i + 1,
        step,
        cue: meta.cue,
        position: targetPosition,
        action: meta.actionKind,
      })

      const goalOk = checkGoal(scenario, nextRuntime)
      if (isLastStep) {
        stepLogs = [
          ...stepLogs,
          goalOk
            ? {
                index: stepLogs.length,
                text: `[***] MISSION COMPLETE — all stations ONLINE (spent ${nextRuntime.energySpent})`,
                level: 'ok',
              }
            : {
                index: stepLogs.length,
                text: '[***] Plan finished but goal NOT satisfied',
                level: 'warn',
              },
        ]
      }

      snapshots.push({
        stepIndex: i + 1,
        timeSec: endTime,
        runtime: nextRuntime,
        step,
        logEntry: okLog,
        stepLogs,
        goalCompleted: goalOk,
        error: null,
      })

      currentRuntime = nextRuntime
      cursorTime = endTime
    }
  }

  const lastSnapshot = snapshots[snapshots.length - 1]
  const totalDuration = cursorTime
  if (!compileError && steps.length > 0 && lastSnapshot.goalCompleted) {
    events.push({
      kind: 'complete',
      timeSec: totalDuration,
      stepIndex: steps.length,
      step: null,
      cue: 'complete',
      position: [...lastSnapshot.runtime.robotPosition],
    })
  }

  events.sort((a, b) => a.timeSec - b.timeSec)

  return {
    scenario,
    steps: [...steps],
    snapshots,
    segments,
    events,
    totalSteps: steps.length,
    totalDuration,
    totalCost: lastSnapshot.runtime.energySpent,
    goalCompleted: lastSnapshot.goalCompleted,
    compileError,
  }
}

function findSegmentAtTime(segments: TimelineSegment[], timeSec: number): TimelineSegment | null {
  let lo = 0
  let hi = segments.length - 1
  while (lo <= hi) {
    const mid = (lo + hi) >> 1
    const seg = segments[mid]
    if (timeSec < seg.startTime) {
      hi = mid - 1
    } else if (timeSec >= seg.endTime) {
      lo = mid + 1
    } else {
      return seg
    }
  }
  return null
}

function findMoveSubsegment(
  subsegments: MoveWaypointSubsegment[],
  timeSec: number,
): MoveWaypointSubsegment | null {
  if (subsegments.length === 0) return null
  let lo = 0
  let hi = subsegments.length - 1
  while (lo <= hi) {
    const mid = (lo + hi) >> 1
    const sub = subsegments[mid]
    if (timeSec < sub.startTime) {
      hi = mid - 1
    } else if (timeSec >= sub.endTime) {
      lo = mid + 1
    } else {
      return sub
    }
  }
  return subsegments[subsegments.length - 1]
}

/**
 * Deterministically evaluate world runtime, robot pose, and logs at any timeSec in [0, totalDuration].
 */
export function evaluateTimeline(timeline: TimelineData, timeSec: number): TimelineEvalResult {
  const clamped = clamp(timeSec, 0, timeline.totalDuration)

  if (timeline.segments.length === 0 || clamped <= 0) {
    const initialSnap = timeline.snapshots[0]
    const firstSeg = timeline.segments[0] ?? null
    return {
      timeSec: 0,
      stepIndex: initialSnap.stepIndex,
      runtime: cloneRuntime(initialSnap.runtime),
      robotPosition: [...initialSnap.runtime.robotPosition],
      robotYaw: initialSnap.runtime.robotYaw,
      isMoving: false,
      activeSegment: firstSeg,
      segmentProgress: 0,
      goalCompleted: initialSnap.goalCompleted,
      error: initialSnap.error,
      stepLogs: initialSnap.stepLogs,
    }
  }

  if (clamped >= timeline.totalDuration) {
    const finalSnap = timeline.snapshots[timeline.snapshots.length - 1]
    return {
      timeSec: timeline.totalDuration,
      stepIndex: finalSnap.stepIndex,
      runtime: cloneRuntime(finalSnap.runtime),
      robotPosition: [...finalSnap.runtime.robotPosition],
      robotYaw: finalSnap.runtime.robotYaw,
      isMoving: false,
      activeSegment: null,
      segmentProgress: 1,
      goalCompleted: finalSnap.goalCompleted,
      error: finalSnap.error,
      stepLogs: finalSnap.stepLogs,
    }
  }

  const seg = findSegmentAtTime(timeline.segments, clamped)
  if (!seg) {
    const finalSnap = timeline.snapshots[timeline.snapshots.length - 1]
    return {
      timeSec: clamped,
      stepIndex: finalSnap.stepIndex,
      runtime: cloneRuntime(finalSnap.runtime),
      robotPosition: [...finalSnap.runtime.robotPosition],
      robotYaw: finalSnap.runtime.robotYaw,
      isMoving: false,
      activeSegment: null,
      segmentProgress: 1,
      goalCompleted: finalSnap.goalCompleted,
      error: finalSnap.error,
      stepLogs: finalSnap.stepLogs,
    }
  }

  const segDur = seg.endTime - seg.startTime
  const segmentProgress = segDur > 0 ? clamp((clamped - seg.startTime) / segDur, 0, 1) : 1

  if (seg.kind === 'MOVE') {
    const sub = findMoveSubsegment(seg.subsegments, clamped)
    let robotPosition: [number, number, number] = [...seg.endPos]
    let robotYaw = seg.endYaw
    if (sub) {
      const subDur = sub.endTime - sub.startTime
      const u = subDur > 0 ? clamp((clamped - sub.startTime) / subDur, 0, 1) : 1
      robotPosition = [
        lerp(sub.fromPos[0], sub.toPos[0], u),
        lerp(sub.fromPos[1], sub.toPos[1], u),
        lerp(sub.fromPos[2], sub.toPos[2], u),
      ]
      robotYaw = normalizeAngle(lerp(sub.fromYaw, sub.toYaw, u))
    }

    const baseSnap = timeline.snapshots[seg.stepIndex]
    const runtime = cloneRuntime(baseSnap.runtime)
    runtime.robotPosition = [...robotPosition]
    runtime.robotYaw = robotYaw

    return {
      timeSec: clamped,
      stepIndex: baseSnap.stepIndex,
      runtime,
      robotPosition,
      robotYaw,
      isMoving: true,
      activeSegment: seg,
      segmentProgress,
      goalCompleted: baseSnap.goalCompleted,
      error: baseSnap.error,
      stepLogs: baseSnap.stepLogs,
    }
  }

  const committed = clamped >= seg.commitTime
  const snapIdx = committed ? seg.stepIndex + 1 : seg.stepIndex
  const snap = timeline.snapshots[snapIdx] ?? timeline.snapshots[timeline.snapshots.length - 1]
  const runtime = cloneRuntime(snap.runtime)
  runtime.robotPosition = [...seg.robotPosition]
  runtime.robotYaw = seg.robotYaw

  return {
    timeSec: clamped,
    stepIndex: snap.stepIndex,
    runtime,
    robotPosition: [...seg.robotPosition],
    robotYaw: seg.robotYaw,
    isMoving: false,
    activeSegment: seg,
    segmentProgress,
    goalCompleted: snap.goalCompleted,
    error: snap.error,
    stepLogs: snap.stepLogs,
  }
}

/**
 * Return ordered ActionEvents crossed during forward playback in (prevTime, nextTime].
 * Skipped when seeking or scrubbing backwards/discontinuously.
 */
export function collectEventsBetween(
  timeline: TimelineData,
  prevTime: number,
  nextTime: number,
): ActionEvent[] {
  if (!Number.isFinite(prevTime) || !Number.isFinite(nextTime) || nextTime <= prevTime) {
    return []
  }
  const matched: ActionEvent[] = []
  for (const event of timeline.events) {
    if (event.timeSec > prevTime && event.timeSec <= nextTime) {
      matched.push(event)
    }
  }
  return matched
}
