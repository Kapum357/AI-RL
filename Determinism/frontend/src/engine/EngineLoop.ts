export const FIXED_DT = 1 / 60
export const MAX_RAW_DT = 0.1

export interface EngineLoopCallbacks {
  onFixedUpdate: (fixedDt: number) => void
  onRender?: (rawDt: number, alpha: number, elapsedSec: number) => void
}

/**
 * Fixed-timestep simulation loop backed by requestAnimationFrame.
 * Automatically pauses when the document tab is hidden and resets timestamps cleanly on resume.
 */
export class EngineLoop {
  private readonly onFixedUpdate: (fixedDt: number) => void
  private readonly onRender?: (rawDt: number, alpha: number, elapsedSec: number) => void

  private active = false
  private disposed = false
  private pausedByVisibility = false
  private rafId: number | null = null
  private lastTimestamp: number | null = null
  private accumulator = 0
  private elapsedSec = 0
  private visibilityListenerAttached = false

  constructor(
    callbacks: EngineLoopCallbacks | ((fixedDt: number) => void),
    onRender?: (rawDt: number, alpha: number, elapsedSec: number) => void,
  ) {
    if (typeof callbacks === 'function') {
      this.onFixedUpdate = callbacks
      this.onRender = onRender
    } else {
      this.onFixedUpdate = callbacks.onFixedUpdate
      this.onRender = callbacks.onRender ?? onRender
    }
  }

  start(): void {
    if (this.disposed || this.active) return
    this.active = true
    this.lastTimestamp = null
    this.accumulator = 0
    this.attachVisibilityListener()
    this.pausedByVisibility = typeof document !== 'undefined' && document.hidden
    if (!this.pausedByVisibility) {
      this.scheduleFrame()
    }
  }

  stop(): void {
    this.active = false
    this.cancelFrame()
    this.lastTimestamp = null
    this.accumulator = 0
  }

  isRunning(): boolean {
    return this.active && !this.pausedByVisibility && !this.disposed
  }

  isPausedByVisibility(): boolean {
    return this.pausedByVisibility
  }

  getElapsedSec(): number {
    return this.elapsedSec
  }

  resetTiming(): void {
    this.lastTimestamp = null
    this.accumulator = 0
  }

  dispose(): void {
    this.stop()
    this.disposed = true
    this.detachVisibilityListener()
  }

  private scheduleFrame(): void {
    if (this.rafId !== null || typeof requestAnimationFrame === 'undefined') return
    this.rafId = requestAnimationFrame(this.tick)
  }

  private cancelFrame(): void {
    if (this.rafId === null || typeof cancelAnimationFrame === 'undefined') return
    cancelAnimationFrame(this.rafId)
    this.rafId = null
  }

  private readonly tick = (now: number): void => {
    this.rafId = null
    if (!this.active || this.pausedByVisibility || this.disposed) return

    let rawDt = 0
    if (this.lastTimestamp === null) {
      this.lastTimestamp = now
    } else {
      rawDt = Math.max(0, Math.min(MAX_RAW_DT, (now - this.lastTimestamp) / 1000))
      this.lastTimestamp = now
    }

    this.elapsedSec += rawDt
    this.accumulator += rawDt

    while (this.accumulator >= FIXED_DT) {
      this.onFixedUpdate(FIXED_DT)
      this.accumulator -= FIXED_DT
    }

    const alpha = this.accumulator / FIXED_DT
    this.onRender?.(rawDt, alpha, this.elapsedSec)

    if (this.active && !this.pausedByVisibility && !this.disposed) {
      this.scheduleFrame()
    }
  }

  private readonly handleVisibilityChange = (): void => {
    if (this.disposed || typeof document === 'undefined') return
    if (document.hidden) {
      this.pausedByVisibility = true
      this.cancelFrame()
      this.resetTiming()
      return
    }
    this.pausedByVisibility = false
    this.resetTiming()
    if (this.active) {
      this.scheduleFrame()
    }
  }

  private attachVisibilityListener(): void {
    if (this.visibilityListenerAttached || typeof document === 'undefined') return
    document.addEventListener('visibilitychange', this.handleVisibilityChange)
    this.visibilityListenerAttached = true
  }

  private detachVisibilityListener(): void {
    if (!this.visibilityListenerAttached || typeof document === 'undefined') return
    document.removeEventListener('visibilitychange', this.handleVisibilityChange)
    this.visibilityListenerAttached = false
  }
}
