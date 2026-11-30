import type { Scenario, SolveResponse } from '../types'

const API_URL = '/api/solve'

export async function fetchPlan(scenario: Scenario): Promise<SolveResponse> {
  const res = await fetch(API_URL, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(scenario),
  })
  if (!res.ok) {
    throw new Error(`API error ${res.status}: ${await res.text()}`)
  }
  return res.json()
}
