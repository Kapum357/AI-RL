import type { EngineEvents } from './types'

type Listener<T> = (payload: T) => void

/**
 * Lightweight typed publish-subscribe bus for engine events.
 */
export class EventBus<TEvents extends object = EngineEvents> {
  private listeners = new Map<keyof TEvents, Set<Listener<unknown>>>()

  /**
   * Register a listener for an event channel. Returns an unsubscribe callback.
   */
  on<K extends keyof TEvents>(event: K, listener: Listener<TEvents[K]>): () => void {
    let bucket = this.listeners.get(event)
    if (!bucket) {
      bucket = new Set()
      this.listeners.set(event, bucket)
    }
    bucket.add(listener as Listener<unknown>)
    return () => {
      this.off(event, listener)
    }
  }

  /**
   * Unregister a previously attached listener.
   */
  off<K extends keyof TEvents>(event: K, listener: Listener<TEvents[K]>): void {
    const bucket = this.listeners.get(event)
    if (!bucket) return
    bucket.delete(listener as Listener<unknown>)
    if (bucket.size === 0) {
      this.listeners.delete(event)
    }
  }

  /**
   * Emit a payload to all listeners subscribed to the given event channel.
   */
  emit<K extends keyof TEvents>(event: K, payload: TEvents[K]): void {
    const bucket = this.listeners.get(event)
    if (!bucket || bucket.size === 0) return
    for (const listener of [...bucket]) {
      ;(listener as Listener<TEvents[K]>)(payload)
    }
  }

  /**
   * Remove listeners for a specific event channel, or all channels if omitted.
   */
  clear(event?: keyof TEvents): void {
    if (event !== undefined) {
      this.listeners.delete(event)
      return
    }
    this.listeners.clear()
  }
}
