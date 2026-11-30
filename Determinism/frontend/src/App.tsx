import { useCallback, useEffect, useRef } from 'react'
import scenarioData from '@scenario'
import type { Scenario } from './types'
import { EmergencyControlEngine } from './engine/EmergencyControlEngine'
import { useSimStore } from './store/simStore'
import { BottomControls, LeftPanel, RightPanel } from './ui/HUD'
import { fetchPlan } from './lib/api'
import './App.css'

const scenario = scenarioData as Scenario

export default function App() {
  const viewportRef = useRef<HTMLDivElement | null>(null)
  const engineRef = useRef<EmergencyControlEngine | null>(null)
  const loadingRef = useRef(false)

  const loadScenario = useSimStore((s) => s.loadScenario)
  const setPlan = useSimStore((s) => s.setPlan)
  const setLoading = useSimStore((s) => s.setLoading)
  const appendLog = useSimStore((s) => s.appendLog)
  const setError = useSimStore((s) => s.setError)
  const syncFromEngine = useSimStore((s) => s.syncFromEngine)

  useEffect(() => {
    const container = viewportRef.current
    if (!container) return

    loadScenario(scenario)
    const engine = new EmergencyControlEngine()
    engineRef.current = engine

    engine.mount(container)
    engine.loadScenario(scenario)
    const unsubscribe = engine.subscribe((snapshot) => {
      syncFromEngine(snapshot)
    })

    return () => {
      unsubscribe()
      engine.dispose()
      if (engineRef.current === engine) {
        engineRef.current = null
      }
    }
  }, [loadScenario, syncFromEngine])

  const onExecute = useCallback(async () => {
    const engine = engineRef.current
    if (!engine || loadingRef.current) return

    loadingRef.current = true
    try {
      engine.loadScenario(scenario)
      loadScenario(scenario)
      setLoading(true)
      setError(null)
      appendLog({ text: '[---] Requesting plan from /api/solve ...', level: 'info' })

      const response = await fetchPlan(scenario)
      if (engineRef.current !== engine) return

      setPlan(response)
      if (!response.solution_found) {
        appendLog({
          text: `[---] FAILURE: ${response.message ?? 'no solution'}`,
          level: 'error',
        })
        engine.loadPlan(response, false)
        return
      }

      appendLog({
        text: `[---] Plan received — ${response.steps.length} steps, cost ${response.total_cost}`,
        level: 'ok',
      })
      engine.loadPlan(response, true)
    } catch (err) {
      if (engineRef.current !== engine) return
      const msg = err instanceof Error ? err.message : String(err)
      setError(msg)
      appendLog({ text: `[---] API ERROR: ${msg}`, level: 'error' })
    } finally {
      loadingRef.current = false
      if (engineRef.current === engine) {
        setLoading(false)
      }
    }
  }, [appendLog, loadScenario, setError, setLoading, setPlan])

  const onReset = useCallback(() => {
    engineRef.current?.reset()
  }, [])

  const onTogglePlay = useCallback(() => {
    engineRef.current?.togglePlay()
  }, [])

  const onStepBack = useCallback(() => {
    engineRef.current?.stepBackward()
  }, [])

  const onStepForward = useCallback(() => {
    engineRef.current?.stepForward()
  }, [])

  const onSeekProgress = useCallback((ratio: number) => {
    engineRef.current?.seekProgress(ratio)
  }, [])

  const onSpeedChange = useCallback((speed: number) => {
    engineRef.current?.setSpeed(speed)
  }, [])

  const onResetCamera = useCallback(() => {
    engineRef.current?.resetCamera()
  }, [])

  const onToggleMute = useCallback(() => {
    const engine = engineRef.current
    if (!engine) return
    engine.setMuted(!engine.getSnapshot().muted)
  }, [])

  return (
    <div className="app-shell">
      <div ref={viewportRef} className="viewport" />
      <LeftPanel />
      <RightPanel />
      <BottomControls
        onExecute={onExecute}
        onReset={onReset}
        onTogglePlay={onTogglePlay}
        onStepBack={onStepBack}
        onStepForward={onStepForward}
        onSeekProgress={onSeekProgress}
        onSpeedChange={onSpeedChange}
        onResetCamera={onResetCamera}
        onToggleMute={onToggleMute}
      />
    </div>
  )
}
