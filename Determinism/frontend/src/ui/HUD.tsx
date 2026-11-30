import type { CSSProperties, ReactNode } from 'react'
import type { PayloadItem } from '../types'
import { COLOR_MAP } from '../types'
import { useSimStore } from '../store/simStore'

const EMPTY_PAYLOAD: PayloadItem[] = []

function PanelShell({
  title,
  children,
  className = '',
}: {
  title: string
  children: ReactNode
  className?: string
}) {
  return (
    <div className={`hud-panel ${className}`}>
      <div className="hud-panel-title">{title}</div>
      {children}
    </div>
  )
}

export function LeftPanel() {
  const battery = useSimStore((s) => s.runtime?.battery ?? 0)
  const batteryMax = useSimStore((s) => s.scenario?.robot.battery_max ?? 100)
  const payload = useSimStore((s) => s.runtime?.payload ?? EMPTY_PAYLOAD)
  const capacity = useSimStore((s) => s.scenario?.robot.cargo_capacity ?? 3)
  const pct = Math.round((battery / batteryMax) * 100)

  return (
    <aside className="hud-left">
      <div className="brand">
        <div className="brand-kicker">EMERGENCY CONTROL</div>
        <div className="brand-title">AI OPERATIONS UNIT</div>
      </div>

      <PanelShell title="POWER CORE">
        <div className="battery-row">
          <div className="battery-track">
            <div
              className="battery-fill"
              style={{
                width: `${pct}%`,
                background:
                  pct > 40 ? 'linear-gradient(90deg,#22d3ee,#06b6d4)' : 'linear-gradient(90deg,#f87171,#ef4444)',
              }}
            />
          </div>
          <span className="battery-pct">{pct}%</span>
        </div>
        <div className="muted">Battery {battery}/{batteryMax}</div>
      </PanelShell>

      <PanelShell title="PAYLOAD">
        <div className="payload-slots">
          {Array.from({ length: capacity }).map((_, i) => {
            const item = payload[i]
            return (
              <div key={i} className={`payload-slot ${item ? 'filled' : ''}`}>
                {item ? <PayloadLabel item={item} /> : <span className="muted">empty</span>}
              </div>
            )
          })}
        </div>
        {payload.length === 0 && <div className="muted">No items equipped.</div>}
      </PanelShell>

      <PanelShell title="MAP LEGEND">
        <ul className="legend">
          <li><span className="dot" style={{ background: COLOR_MAP.yellow }} /> Keys</li>
          <li><span className="dot" style={{ background: COLOR_MAP.cyan }} /> Doors (translucent)</li>
          <li><span className="dot" style={{ background: COLOR_MAP.blue }} /> Panel OK</li>
          <li><span className="dot" style={{ background: COLOR_MAP.red }} /> Panel DAMAGED / Station OFFLINE</li>
          <li><span className="dot" style={{ background: COLOR_MAP.green }} /> Station ONLINE</li>
          <li><span className="dot" style={{ background: '#fbbf24' }} /> Charger</li>
          <li><span className="dot" style={{ background: '#fb923c' }} /> Tools</li>
          <li className="legend-cost">
            <span className="cost-bar" /> Floor tint = corridor MOVE cost (each cost = distinct color)
          </li>
        </ul>
      </PanelShell>
    </aside>
  )
}

function PayloadLabel({ item }: { item: PayloadItem }) {
  if (item.kind === 'key') {
    return (
      <span style={{ color: COLOR_MAP[item.color] ?? '#fff' }}>
        KEY {item.id}
      </span>
    )
  }
  if (item.kind === 'tool') {
    return <span style={{ color: '#fb923c' }}>{item.id}</span>
  }
  return <span style={{ color: '#a78bfa' }}>{item.type}</span>
}

export function RightPanel() {
  const energySpent = useSimStore((s) => s.runtime?.energySpent ?? 0)
  const totalCost = useSimStore((s) => s.totalCost)
  const log = useSimStore((s) => s.log)
  const stepIndex = useSimStore((s) => s.stepIndex)
  const planLen = useSimStore((s) => s.plan.length)
  const error = useSimStore((s) => s.error)

  return (
    <aside className="hud-right">
      <PanelShell title="ENERGY COST" className="energy-cost">
        <div className="energy-big">{energySpent}</div>
        {totalCost > 0 && <div className="muted">Plan total: {totalCost}</div>}
      </PanelShell>

      <PanelShell title="EXECUTION LOG" className="log-panel">
        <div className="step-counter">
          STEP {stepIndex}/{planLen || 0}
        </div>
        {error && <div className="log-error-banner">{error}</div>}
        <div className="log-scroll">
          {log.map((e) => (
            <div key={e.index} className={`log-line log-${e.level}`}>
              {e.text}
            </div>
          ))}
        </div>
      </PanelShell>
    </aside>
  )
}

export interface BottomControlsProps {
  onExecute: () => void
  onReset: () => void
  onTogglePlay: () => void
  onStepBack: () => void
  onStepForward: () => void
  onSeekProgress: (ratio: number) => void
  onSpeedChange: (speed: number) => void
  onResetCamera: () => void
  onToggleMute: () => void
}

export function BottomControls({
  onExecute,
  onReset,
  onTogglePlay,
  onStepBack,
  onStepForward,
  onSeekProgress,
  onSpeedChange,
  onResetCamera,
  onToggleMute,
}: BottomControlsProps) {
  const loading = useSimStore((s) => s.loading)
  const playing = useSimStore((s) => s.playing)
  const hasPlan = useSimStore((s) => s.hasPlan)
  const stepIndex = useSimStore((s) => s.stepIndex)
  const totalSteps = useSimStore((s) => s.totalSteps)
  const progress = useSimStore((s) => s.progress)
  const speed = useSimStore((s) => s.speed)
  const muted = useSimStore((s) => s.muted)
  const zone = useSimStore((s) => s.runtime?.robotZone)
  const zoneName = useSimStore(
    (s) => s.scenario?.zones.find((z) => z.id === s.runtime?.robotZone)?.name,
  )

  const clampedProgress = Math.max(0, Math.min(1, progress))
  const progressPct = (clampedProgress * 100).toFixed(2)
  const speedPct = (((Math.max(0.25, Math.min(4, speed)) - 0.25) / (4 - 0.25)) * 100).toFixed(2)
  const isAtEnd = hasPlan && !playing && clampedProgress >= 0.9999

  return (
    <footer className="hud-bottom">
      <button type="button" className="btn btn-primary" onClick={onExecute} disabled={loading}>
        ▶ EXECUTE PLAN
      </button>

      {hasPlan && (
        <div className="transport-group" role="group" aria-label="Playback controls">
          <button
            type="button"
            className="btn btn-secondary btn-icon"
            onClick={onStepBack}
            disabled={loading || (stepIndex <= 0 && clampedProgress <= 0)}
            aria-label="Step back"
            title="Step back"
          >
            ⏮
          </button>
          <button
            type="button"
            className="btn btn-secondary btn-icon"
            onClick={onTogglePlay}
            disabled={loading}
            aria-label={playing ? 'Pause' : isAtEnd ? 'Replay' : 'Play'}
            title={playing ? 'Pause' : isAtEnd ? 'Replay' : 'Play'}
          >
            {playing ? '⏸' : '▶'}
          </button>
          <button
            type="button"
            className="btn btn-secondary btn-icon"
            onClick={onStepForward}
            disabled={loading || totalSteps === 0 || (stepIndex >= totalSteps && clampedProgress >= 0.9999)}
            aria-label="Step forward"
            title="Step forward"
          >
            ⏭
          </button>
          <input
            type="range"
            className="hud-range timeline-scrubber"
            min={0}
            max={1}
            step={0.001}
            value={clampedProgress}
            disabled={loading || totalSteps === 0}
            aria-label="Timeline scrubber"
            aria-valuetext={`Step ${stepIndex} of ${totalSteps}`}
            style={{ '--control-value': `${progressPct}%` } as CSSProperties}
            onChange={(e) => onSeekProgress(Number(e.target.value))}
          />
        </div>
      )}

      <button type="button" className="btn btn-secondary" onClick={onReset} disabled={loading}>
        ↺ RESET
      </button>

      <label className="speed-control">
        <span>SPEED</span>
        <input
          type="range"
          className="hud-range speed-range"
          min={0.25}
          max={4}
          step={0.25}
          value={speed}
          aria-label="Playback speed"
          style={{ '--control-value': `${speedPct}%` } as CSSProperties}
          onChange={(e) => onSpeedChange(Number(e.target.value))}
        />
        <span className="speed-value">{speed.toFixed(2)}x</span>
      </label>

      <button
        type="button"
        className="btn btn-secondary btn-icon"
        onClick={onResetCamera}
        aria-label="Reset camera to follow robot"
        title="Reset camera to Follow"
      >
        <svg
          width="15"
          height="15"
          viewBox="0 0 24 24"
          fill="none"
          stroke="currentColor"
          strokeWidth="2"
          strokeLinecap="round"
          strokeLinejoin="round"
          aria-hidden="true"
        >
          <circle cx="12" cy="12" r="3" />
          <circle cx="12" cy="12" r="8" />
          <line x1="12" y1="2" x2="12" y2="5" />
          <line x1="12" y1="19" x2="12" y2="22" />
          <line x1="2" y1="12" x2="5" y2="12" />
          <line x1="19" y1="12" x2="22" y2="12" />
        </svg>
      </button>

      <button
        type="button"
        className={`btn btn-secondary btn-icon mute-btn ${muted ? 'is-muted' : 'is-unmuted'}`}
        onClick={onToggleMute}
        aria-label={muted ? 'Unmute audio' : 'Mute audio'}
        aria-pressed={!muted}
        title={muted ? 'Audio muted (click to unmute)' : 'Audio unmuted (click to mute)'}
      >
        {muted ? '🔇' : '🔊'}
      </button>

      <div className="zone-badge">
        ZONE <strong>{zone}</strong> · {zoneName}
      </div>
    </footer>
  )
}
