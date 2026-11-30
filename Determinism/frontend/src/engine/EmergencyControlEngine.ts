import * as THREE from 'three'
import { AudioSystem } from './AudioSystem'
import { CameraController } from './CameraController'
import { EngineLoop } from './EngineLoop'
import { EventBus } from './EventBus'
import { ParticlePool } from './ParticlePool'
import { RobotRig } from './RobotRig'
import { SceneManager } from './SceneManager'
import {
  buildRuntime,
  collectEventsBetween,
  compileTimeline,
  evaluateTimeline,
} from './Timeline'
import type {
  EngineEvents,
  EngineHudSnapshot,
  TimelineData,
  TimelineEvalResult,
} from './types'
import type { Scenario, SolveResponse, WorldRuntime } from '../types'

const HUD_THROTTLE_SEC = 0.05

interface DiscreteTracker {
  stepIndex: number
  logCount: number
  zone: string
  battery: number
  energySpent: number
  payloadCount: number
  error: string | null
  goalCompleted: boolean
}

export class EmergencyControlEngine {
  private readonly bus = new EventBus<EngineEvents>()
  private readonly audio = new AudioSystem()

  private container: HTMLElement | null = null
  private renderer: THREE.WebGLRenderer | null = null
  private sceneManager: SceneManager | null = null
  private particlePool: ParticlePool | null = null
  private robotRig: RobotRig | null = null
  private cameraController: CameraController | null = null
  private loop: EngineLoop | null = null
  private resizeObserver: ResizeObserver | null = null

  private scenario: Scenario | null = null
  private idleRuntime: WorldRuntime | null = null
  private timeline: TimelineData | null = null
  private currentEval: TimelineEvalResult | null = null

  private timeSec = 0
  private speed = 1
  private playing = false
  private hasPlan = false
  private totalCost = 0
  private externalError: string | null = null

  private contextLost = false
  private wasPlayingBeforeContextLoss = false
  private disposed = false

  private hudEmitAccum = 0
  private lastDiscrete: DiscreteTracker | null = null

  private onContextLostHandler: ((e: Event) => void) | null = null
  private onContextRestoredHandler: (() => void) | null = null

  mount(container: HTMLElement): void {
    if (this.container === container && this.renderer) return
    if (this.container) {
      this.teardownRendererAndScene()
    }

    this.disposed = false
    this.container = container
    this.contextLost = false

    const width = Math.max(1, container.clientWidth)
    const height = Math.max(1, container.clientHeight)

    const renderer = new THREE.WebGLRenderer({
      antialias: true,
      powerPreference: 'high-performance',
    })
    renderer.shadowMap.enabled = false
    renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2))
    renderer.setSize(width, height)
    renderer.domElement.style.position = 'absolute'
    renderer.domElement.style.inset = '0'
    renderer.domElement.style.width = '100%'
    renderer.domElement.style.height = '100%'
    renderer.domElement.style.display = 'block'
    renderer.domElement.style.zIndex = '0'
    container.appendChild(renderer.domElement)
    this.renderer = renderer

    this.onContextLostHandler = (e: Event) => {
      e.preventDefault()
      this.contextLost = true
      this.wasPlayingBeforeContextLoss = this.playing
      if (this.playing) {
        this.playing = false
        this.emitHud()
      }
    }
    this.onContextRestoredHandler = () => {
      this.contextLost = false
      if (this.scenario && this.sceneManager) {
        this.sceneManager.buildScenario(this.scenario)
        this.syncVisuals(0, 0, true)
      }
      if (this.wasPlayingBeforeContextLoss && this.timeline) {
        this.playing = true
        this.emitHud()
      }
      this.wasPlayingBeforeContextLoss = false
    }
    renderer.domElement.addEventListener('webglcontextlost', this.onContextLostHandler)
    renderer.domElement.addEventListener(
      'webglcontextrestored',
      this.onContextRestoredHandler,
    )

    const sceneManager = new SceneManager(container)
    this.sceneManager = sceneManager

    this.particlePool = new ParticlePool(sceneManager.scene, 256)
    this.robotRig = new RobotRig(sceneManager.scene)

    const cameraController = new CameraController(renderer.domElement, width, height)
    this.cameraController = cameraController

    if (this.scenario) {
      sceneManager.buildScenario(this.scenario)
      this.syncVisuals(0, 0, true)
      const robotPos = this.getActiveRuntime()?.robotPosition
      if (robotPos) {
        cameraController.snapToFollow(robotPos)
      }
    }

    if (typeof ResizeObserver !== 'undefined') {
      this.resizeObserver = new ResizeObserver((entries) => {
        const entry = entries[0]
        const w = Math.max(1, Math.round(entry?.contentRect.width ?? container.clientWidth))
        const h = Math.max(1, Math.round(entry?.contentRect.height ?? container.clientHeight))
        this.handleResize(w, h)
      })
      this.resizeObserver.observe(container)
    }

    this.loop = new EngineLoop({
      onFixedUpdate: (fixedDt) => this.handleFixedUpdate(fixedDt),
      onRender: (rawDt, _alpha, elapsedSec) => this.handleRender(rawDt, elapsedSec),
    })
    this.loop.start()
  }

  loadScenario(scenario: Scenario): void {
    this.scenario = scenario
    this.idleRuntime = buildRuntime(scenario)
    this.timeline = null
    this.currentEval = null
    this.timeSec = 0
    this.playing = false
    this.hasPlan = false
    this.totalCost = 0
    this.externalError = null
    this.hudEmitAccum = 0
    this.lastDiscrete = null

    this.particlePool?.clear()
    this.sceneManager?.buildScenario(scenario)
    this.syncVisuals(0, this.loop?.getElapsedSec() ?? 0, true)
    this.cameraController?.snapToFollow(this.idleRuntime.robotPosition)
    this.emitHud()
  }

  loadPlan(response: SolveResponse, autoPlay = true): void {
    if (!this.scenario) return

    this.particlePool?.clear()
    this.playing = false
    this.timeSec = 0
    this.hudEmitAccum = 0

    if (!response.solution_found) {
      this.timeline = null
      this.currentEval = null
      this.idleRuntime = buildRuntime(this.scenario)
      this.hasPlan = false
      this.totalCost = response.total_cost ?? 0
      this.externalError = response.message ?? 'No solution found'
      this.syncVisuals(0, this.loop?.getElapsedSec() ?? 0, true)
      this.audio.playCue('error')
      this.bus.emit('error', this.externalError)
      this.emitHud()
      return
    }

    const compiled = compileTimeline(this.scenario, response.steps)
    this.timeline = compiled
    this.hasPlan = response.steps.length > 0
    this.totalCost = response.total_cost ?? compiled.totalCost
    this.externalError = compiled.compileError
    this.currentEval = evaluateTimeline(compiled, 0)
    this.syncVisuals(0, this.loop?.getElapsedSec() ?? 0, true)

    if (compiled.compileError) {
      this.bus.emit('error', compiled.compileError)
    }

    if (autoPlay && this.hasPlan && compiled.totalDuration > 0) {
      this.audio.unlock()
      this.playing = true
    }

    this.emitHud()
  }

  play(): void {
    if (!this.timeline || !this.hasPlan || this.disposed) return
    this.audio.unlock()

    if (this.timeSec >= this.timeline.totalDuration - 1e-6) {
      this.timeSec = 0
      this.particlePool?.clear()
      this.currentEval = evaluateTimeline(this.timeline, 0)
      this.syncVisuals(0, this.loop?.getElapsedSec() ?? 0, true)
    }

    this.playing = true
    this.hudEmitAccum = 0
    this.emitHud()
  }

  pause(): void {
    if (!this.playing) return
    this.playing = false
    this.emitHud()
  }

  togglePlay(): void {
    if (this.playing) {
      this.pause()
    } else {
      this.play()
    }
  }

  reset(): void {
    if (!this.scenario) return
    this.playing = false
    this.timeSec = 0
    this.hudEmitAccum = 0
    this.particlePool?.clear()

    if (this.timeline) {
      this.currentEval = evaluateTimeline(this.timeline, 0)
      this.externalError = this.timeline.compileError
    } else {
      this.idleRuntime = buildRuntime(this.scenario)
      this.currentEval = null
      this.externalError = null
    }

    this.syncVisuals(0, this.loop?.getElapsedSec() ?? 0, true)
    this.emitHud()
  }

  stepForward(): void {
    if (!this.timeline || this.timeline.snapshots.length === 0) return
    this.playing = false

    const snapshots = this.timeline.snapshots
    const target =
      snapshots.find((snap) => snap.timeSec > this.timeSec + 1e-4) ??
      snapshots[snapshots.length - 1]
    this.seekToTime(target.timeSec)
  }

  stepBackward(): void {
    if (!this.timeline || this.timeline.snapshots.length === 0) return
    this.playing = false

    const snapshots = this.timeline.snapshots
    let target = snapshots[0]
    for (let i = snapshots.length - 1; i >= 0; i--) {
      if (snapshots[i].timeSec < this.timeSec - 1e-4) {
        target = snapshots[i]
        break
      }
    }
    this.seekToTime(target.timeSec)
  }

  seekToStep(stepIndex: number): void {
    if (!this.timeline || this.timeline.snapshots.length === 0) return
    this.playing = false

    const snapshots = this.timeline.snapshots
    const clamped = Math.max(0, Math.min(snapshots.length - 1, Math.round(stepIndex)))
    const target = snapshots.find((s) => s.stepIndex === clamped) ?? snapshots[clamped]
    this.seekToTime(target.timeSec)
  }

  seekProgress(ratio: number): void {
    if (!this.timeline) return
    this.playing = false
    const clamped = Number.isFinite(ratio) ? Math.max(0, Math.min(1, ratio)) : 0
    this.seekToTime(clamped * this.timeline.totalDuration)
  }

  setSpeed(speed: number): void {
    const next = Number.isFinite(speed) ? Math.max(0.25, Math.min(4, speed)) : 1
    if (next === this.speed) return
    this.speed = next
    this.emitHud()
  }

  resetCamera(): void {
    this.cameraController?.resetToFollow()
  }

  setMuted(muted: boolean): void {
    this.audio.setMuted(muted)
    this.emitHud()
  }

  subscribe(listener: (snapshot: EngineHudSnapshot) => void): () => void {
    const unsub = this.bus.on('hud', listener)
    listener(this.getSnapshot())
    return unsub
  }

  on<K extends keyof EngineEvents>(
    event: K,
    listener: (payload: EngineEvents[K]) => void,
  ): () => void {
    return this.bus.on(event, listener)
  }

  getSnapshot(): EngineHudSnapshot {
    const runtime = this.currentEval?.runtime ?? this.idleRuntime
    const totalDuration = this.timeline?.totalDuration ?? 0
    const progress =
      totalDuration > 0 ? Math.max(0, Math.min(1, this.timeSec / totalDuration)) : 0

    return {
      runtime,
      stepIndex: this.currentEval?.stepIndex ?? 0,
      totalSteps: this.timeline?.totalSteps ?? 0,
      progress,
      timeSec: this.timeSec,
      totalDuration,
      playing: this.playing,
      hasPlan: this.hasPlan,
      totalCost: this.totalCost,
      speed: this.speed,
      muted: this.audio.isMuted(),
      error: this.externalError ?? this.currentEval?.error ?? null,
      stepLogs: this.currentEval?.stepLogs ?? [],
      goalCompleted: this.currentEval?.goalCompleted ?? false,
    }
  }

  dispose(): void {
    this.disposed = true
    this.playing = false
    this.teardownRendererAndScene()
    this.audio.dispose()
    this.bus.clear()
  }

  private seekToTime(targetTimeSec: number): void {
    if (!this.timeline) return
    this.particlePool?.clear()
    this.timeSec = Math.max(0, Math.min(this.timeline.totalDuration, targetTimeSec))
    this.currentEval = evaluateTimeline(this.timeline, this.timeSec)
    this.hudEmitAccum = 0
    this.syncVisuals(0, this.loop?.getElapsedSec() ?? 0, true)
    this.emitHud()
  }

  private handleResize(width: number, height: number): void {
    if (!this.renderer || !this.sceneManager || !this.cameraController) return
    this.renderer.setSize(width, height)
    this.sceneManager.resize(width, height)
    this.cameraController.resize(width, height)
  }

  private handleFixedUpdate(fixedDt: number): void {
    if (!this.playing || !this.timeline || this.contextLost || this.disposed) return

    const prevTime = this.timeSec
    const totalDuration = this.timeline.totalDuration
    const nextTime = Math.min(totalDuration, prevTime + fixedDt * this.speed)
    this.timeSec = nextTime

    const evalResult = evaluateTimeline(this.timeline, nextTime)
    this.currentEval = evalResult

    const events = collectEventsBetween(this.timeline, prevTime, nextTime)
    if (events.length > 0) {
      const elapsedSec = this.loop?.getElapsedSec() ?? 0
      for (const ev of events) {
        if (ev.cue) {
          this.audio.playCue(ev.cue)
          this.bus.emit('audio', ev.cue)
        }
        if (ev.kind === 'action' && ev.step && this.particlePool && this.sceneManager) {
          let targetPos: [number, number, number]
          if (ev.step.op === 'PICKUP') {
            // Query item world coordinates before syncRuntime hides the picked-up mesh
            targetPos = this.sceneManager.getStepTargetPosition(ev.step, evalResult.runtime)
          } else if (ev.step.op === 'DROP') {
            // Sync runtime first so newly dropped item resolves its truthful zone slot
            this.sceneManager.syncRuntime(evalResult.runtime, 0, elapsedSec, true)
            targetPos = this.sceneManager.getStepTargetPosition(ev.step, evalResult.runtime)
          } else {
            targetPos = this.sceneManager.getStepTargetPosition(ev.step, evalResult.runtime)
          }
          const colorHex = this.sceneManager.getStepVfxColor(ev.step)
          this.particlePool.emitActionVfx(ev.step, targetPos, colorHex)
        } else if (ev.kind === 'error' && this.particlePool) {
          this.particlePool.emitActionVfx(
            ev.step ?? { op: 'INTERACT', cost: 0 },
            ev.position,
            '#f87171',
          )
        }
        this.bus.emit('action', ev)
      }
    }

    if (nextTime >= totalDuration) {
      this.playing = false
      if (evalResult.error) {
        this.bus.emit('error', evalResult.error)
      } else {
        this.bus.emit('complete', {
          totalCost: this.timeline.totalCost,
          energySpent: evalResult.runtime.energySpent,
          goalCompleted: evalResult.goalCompleted,
        })
      }
      this.emitHud()
      return
    }

    this.hudEmitAccum += fixedDt
    if (this.hasDiscreteChanged(evalResult) || this.hudEmitAccum >= HUD_THROTTLE_SEC) {
      this.hudEmitAccum = 0
      this.emitHud()
    }
  }

  private handleRender(rawDt: number, elapsedSec: number): void {
    if (
      this.disposed ||
      this.contextLost ||
      !this.renderer ||
      !this.sceneManager ||
      !this.cameraController
    ) {
      return
    }

    this.particlePool?.update(rawDt)
    this.syncVisuals(rawDt, elapsedSec, false)

    const robotPos = this.getActiveRuntime()?.robotPosition ?? [0, 0.35, 0]
    this.cameraController.update(rawDt, robotPos)

    this.renderer.render(this.sceneManager.scene, this.cameraController.camera)
    this.sceneManager.renderLabels(this.cameraController.camera)
  }

  private getActiveRuntime(): WorldRuntime | null {
    return this.currentEval?.runtime ?? this.idleRuntime
  }

  private syncVisuals(dt: number, elapsedSec: number, immediate: boolean): void {
    const runtime = this.getActiveRuntime()
    if (!runtime) return

    this.sceneManager?.syncRuntime(runtime, dt, elapsedSec, immediate)

    if (this.robotRig) {
      const pos = this.currentEval?.robotPosition ?? runtime.robotPosition
      const yaw = this.currentEval?.robotYaw ?? runtime.robotYaw
      const isMoving = Boolean(this.playing && this.currentEval?.isMoving)
      const batMax = this.scenario?.robot.battery_max ?? 100
      this.robotRig.setPose(pos, yaw, isMoving, dt)
      this.robotRig.syncCargo(runtime.payload)
      this.robotRig.setBatteryRatio(batMax > 0 ? runtime.battery / batMax : 1)
    }
  }

  private hasDiscreteChanged(evalResult: TimelineEvalResult): boolean {
    const prev = this.lastDiscrete
    const rt = evalResult.runtime
    if (!prev) return true
    return (
      prev.stepIndex !== evalResult.stepIndex ||
      prev.logCount !== evalResult.stepLogs.length ||
      prev.zone !== rt.robotZone ||
      prev.battery !== rt.battery ||
      prev.energySpent !== rt.energySpent ||
      prev.payloadCount !== rt.payload.length ||
      prev.error !== evalResult.error ||
      prev.goalCompleted !== evalResult.goalCompleted
    )
  }

  private emitHud(): void {
    const snap = this.getSnapshot()
    if (snap.runtime) {
      this.lastDiscrete = {
        stepIndex: snap.stepIndex,
        logCount: snap.stepLogs.length,
        zone: snap.runtime.robotZone,
        battery: snap.runtime.battery,
        energySpent: snap.runtime.energySpent,
        payloadCount: snap.runtime.payload.length,
        error: snap.error,
        goalCompleted: snap.goalCompleted,
      }
    }
    this.bus.emit('hud', snap)
  }

  private teardownRendererAndScene(): void {
    this.loop?.dispose()
    this.loop = null

    this.resizeObserver?.disconnect()
    this.resizeObserver = null

    this.cameraController?.dispose()
    this.cameraController = null

    this.particlePool?.dispose()
    this.particlePool = null

    this.robotRig?.dispose()
    this.robotRig = null

    this.sceneManager?.dispose()
    this.sceneManager = null

    if (this.renderer) {
      const dom = this.renderer.domElement
      if (this.onContextLostHandler) {
        dom.removeEventListener('webglcontextlost', this.onContextLostHandler)
      }
      if (this.onContextRestoredHandler) {
        dom.removeEventListener('webglcontextrestored', this.onContextRestoredHandler)
      }
      dom.remove()
      this.renderer.dispose()
      this.renderer = null
    }

    this.onContextLostHandler = null
    this.onContextRestoredHandler = null
    this.container = null
  }
}
