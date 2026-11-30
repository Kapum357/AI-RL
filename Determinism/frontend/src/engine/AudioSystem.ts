import type { AudioCue } from './types'

const DEFAULT_MASTER_VOLUME = 0.45

/**
 * Zero-asset procedural Web Audio synthesizer routed as:
 * GainNode -> DynamicsCompressorNode -> AudioContext.destination.
 * Starts muted by default and lazily initializes AudioContext on user gesture.
 */
export class AudioSystem {
  private muted = true
  private masterVolume = DEFAULT_MASTER_VOLUME
  private disposed = false

  private ctx: AudioContext | null = null
  private masterGain: GainNode | null = null
  private compressor: DynamicsCompressorNode | null = null
  private noiseBuffer: AudioBuffer | null = null

  isMuted(): boolean {
    return this.muted
  }

  setMuted(muted: boolean): void {
    this.muted = muted
    if (!muted) {
      this.unlock()
    }
    if (this.ctx && this.masterGain) {
      const target = muted ? 0 : this.masterVolume
      this.masterGain.gain.setTargetAtTime(target, this.ctx.currentTime, 0.015)
    }
  }

  /**
   * Lazily create and resume AudioContext in response to a user gesture.
   */
  unlock(): void {
    if (this.disposed) return
    const ctx = this.ensureContext()
    if (!ctx) return
    if (ctx.state === 'suspended') {
      void ctx.resume().catch(() => {})
    }
  }

  playCue(cue: AudioCue): void {
    if (this.disposed || this.muted) return
    const ctx = this.ensureContext()
    if (!ctx || !this.masterGain) return
    if (ctx.state === 'suspended') {
      void ctx.resume().catch(() => {})
    }

    const now = ctx.currentTime
    switch (cue) {
      case 'moveTick':
        this.playTone(ctx, now, {
          type: 'triangle',
          freqStart: 165,
          freqEnd: 110,
          duration: 0.04,
          gain: 0.08,
        })
        break

      case 'pickup':
        this.playTone(ctx, now, {
          type: 'sine',
          freqStart: 520,
          freqEnd: 780,
          duration: 0.08,
          gain: 0.22,
        })
        this.playTone(ctx, now + 0.06, {
          type: 'sine',
          freqStart: 780,
          freqEnd: 1040,
          duration: 0.1,
          gain: 0.2,
        })
        break

      case 'drop':
        this.playTone(ctx, now, {
          type: 'triangle',
          freqStart: 420,
          freqEnd: 185,
          duration: 0.14,
          gain: 0.24,
        })
        break

      case 'openDoor':
        this.playFilteredNoise(ctx, now, 0.24, 950, 260, 0.18)
        this.playTone(ctx, now + 0.02, {
          type: 'sawtooth',
          freqStart: 240,
          freqEnd: 130,
          duration: 0.24,
          gain: 0.14,
          filterFreq: 800,
        })
        this.playTone(ctx, now + 0.12, {
          type: 'sine',
          freqStart: 660,
          freqEnd: 880,
          duration: 0.12,
          gain: 0.16,
        })
        break

      case 'repair':
        this.playFilteredNoise(ctx, now, 0.2, 2200, 1200, 0.2)
        this.playTone(ctx, now, {
          type: 'square',
          freqStart: 960,
          freqEnd: 460,
          duration: 0.11,
          gain: 0.12,
          filterFreq: 1800,
        })
        this.playTone(ctx, now + 0.11, {
          type: 'triangle',
          freqStart: 540,
          freqEnd: 1080,
          duration: 0.14,
          gain: 0.18,
        })
        break

      case 'activate':
        this.playTone(ctx, now, {
          type: 'sine',
          freqStart: 330,
          freqEnd: 660,
          duration: 0.3,
          gain: 0.22,
        })
        this.playTone(ctx, now + 0.05, {
          type: 'triangle',
          freqStart: 495,
          freqEnd: 990,
          duration: 0.28,
          gain: 0.16,
        })
        break

      case 'recharge':
        this.playTone(ctx, now, {
          type: 'sine',
          freqStart: 220,
          freqEnd: 880,
          duration: 0.36,
          gain: 0.24,
        })
        this.playTone(ctx, now + 0.04, {
          type: 'triangle',
          freqStart: 440,
          freqEnd: 1320,
          duration: 0.32,
          gain: 0.12,
        })
        break

      case 'error':
        this.playTone(ctx, now, {
          type: 'sawtooth',
          freqStart: 195,
          freqEnd: 155,
          duration: 0.13,
          gain: 0.24,
          filterFreq: 700,
        })
        this.playTone(ctx, now + 0.14, {
          type: 'sawtooth',
          freqStart: 155,
          freqEnd: 115,
          duration: 0.16,
          gain: 0.24,
          filterFreq: 600,
        })
        break

      case 'complete': {
        const notes = [523.25, 659.25, 783.99, 1046.5]
        notes.forEach((freq, idx) => {
          const offset = idx * 0.085
          this.playTone(ctx, now + offset, {
            type: 'sine',
            freqStart: freq,
            freqEnd: freq,
            duration: idx === notes.length - 1 ? 0.32 : 0.14,
            gain: 0.2,
          })
          this.playTone(ctx, now + offset, {
            type: 'triangle',
            freqStart: freq * 0.5,
            freqEnd: freq * 0.5,
            duration: idx === notes.length - 1 ? 0.32 : 0.14,
            gain: 0.1,
          })
        })
        break
      }
    }
  }

  dispose(): void {
    this.disposed = true
    try {
      this.masterGain?.disconnect()
      this.compressor?.disconnect()
    } catch {
      // Ignore disconnect errors during teardown
    }
    if (this.ctx && this.ctx.state !== 'closed') {
      void this.ctx.close().catch(() => {})
    }
    this.ctx = null
    this.masterGain = null
    this.compressor = null
    this.noiseBuffer = null
  }

  private ensureContext(): AudioContext | null {
    if (this.disposed || typeof window === 'undefined') return null
    if (this.ctx) return this.ctx

    const AudioCtx =
      window.AudioContext ??
      (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext
    if (!AudioCtx) return null

    try {
      const ctx = new AudioCtx()
      const masterGain = ctx.createGain()
      const compressor = ctx.createDynamicsCompressor()

      compressor.threshold.setValueAtTime(-14, ctx.currentTime)
      compressor.knee.setValueAtTime(18, ctx.currentTime)
      compressor.ratio.setValueAtTime(6, ctx.currentTime)
      compressor.attack.setValueAtTime(0.003, ctx.currentTime)
      compressor.release.setValueAtTime(0.15, ctx.currentTime)

      masterGain.gain.setValueAtTime(this.muted ? 0 : this.masterVolume, ctx.currentTime)
      masterGain.connect(compressor)
      compressor.connect(ctx.destination)

      this.ctx = ctx
      this.masterGain = masterGain
      this.compressor = compressor
      return ctx
    } catch {
      return null
    }
  }

  private playTone(
    ctx: AudioContext,
    startTime: number,
    opts: {
      type: OscillatorType
      freqStart: number
      freqEnd: number
      duration: number
      gain: number
      filterFreq?: number
    },
  ): void {
    if (!this.masterGain) return
    const osc = ctx.createOscillator()
    const env = ctx.createGain()

    osc.type = opts.type
    osc.frequency.setValueAtTime(Math.max(20, opts.freqStart), startTime)
    if (opts.freqEnd !== opts.freqStart) {
      osc.frequency.exponentialRampToValueAtTime(
        Math.max(20, opts.freqEnd),
        startTime + opts.duration,
      )
    }

    env.gain.setValueAtTime(0.0001, startTime)
    env.gain.linearRampToValueAtTime(opts.gain, startTime + Math.min(0.012, opts.duration * 0.25))
    env.gain.exponentialRampToValueAtTime(0.0001, startTime + opts.duration)

    if (opts.filterFreq) {
      const filter = ctx.createBiquadFilter()
      filter.type = 'lowpass'
      filter.frequency.setValueAtTime(opts.filterFreq, startTime)
      osc.connect(filter)
      filter.connect(env)
    } else {
      osc.connect(env)
    }

    env.connect(this.masterGain)
    osc.onended = () => {
      try {
        osc.disconnect()
        env.disconnect()
      } catch {
        // Ignore cleanup errors
      }
    }
    osc.start(startTime)
    osc.stop(startTime + opts.duration + 0.01)
  }

  private playFilteredNoise(
    ctx: AudioContext,
    startTime: number,
    duration: number,
    freqStart: number,
    freqEnd: number,
    gainLevel: number,
  ): void {
    if (!this.masterGain) return
    if (!this.noiseBuffer) {
      const length = Math.max(1, Math.floor(ctx.sampleRate * 0.5))
      const buffer = ctx.createBuffer(1, length, ctx.sampleRate)
      const data = buffer.getChannelData(0)
      for (let i = 0; i < length; i++) {
        data[i] = Math.random() * 2 - 1
      }
      this.noiseBuffer = buffer
    }

    const src = ctx.createBufferSource()
    src.buffer = this.noiseBuffer

    const filter = ctx.createBiquadFilter()
    filter.type = 'bandpass'
    filter.Q.setValueAtTime(1.8, startTime)
    filter.frequency.setValueAtTime(Math.max(40, freqStart), startTime)
    filter.frequency.exponentialRampToValueAtTime(Math.max(40, freqEnd), startTime + duration)

    const env = ctx.createGain()
    env.gain.setValueAtTime(0.0001, startTime)
    env.gain.linearRampToValueAtTime(gainLevel, startTime + 0.015)
    env.gain.exponentialRampToValueAtTime(0.0001, startTime + duration)

    src.connect(filter)
    filter.connect(env)
    env.connect(this.masterGain)

    src.onended = () => {
      try {
        src.disconnect()
        filter.disconnect()
        env.disconnect()
      } catch {
        // Ignore cleanup errors
      }
    }
    src.start(startTime)
    src.stop(startTime + duration + 0.01)
  }
}
