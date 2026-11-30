import * as THREE from 'three'
import { OrbitControls } from 'three/examples/jsm/controls/OrbitControls.js'

const DEFAULT_ROBOT_TARGET: readonly [number, number, number] = [3.5, 0.35, 3.5]
const DEFAULT_FOLLOW_OFFSET: readonly [number, number, number] = [9.5, 14, 9]

export class CameraController {
  readonly camera: THREE.PerspectiveCamera
  readonly controls: OrbitControls

  private following = true
  private resetting = false

  private readonly followOffset = new THREE.Vector3(...DEFAULT_FOLLOW_OFFSET)
  private readonly scratchTarget = new THREE.Vector3()
  private readonly scratchPrevTarget = new THREE.Vector3()
  private readonly scratchGoalPos = new THREE.Vector3()
  private readonly scratchPreUpdateTarget = new THREE.Vector3()
  private readonly onControlsStart: () => void

  constructor(domElement: HTMLElement, width: number, height: number) {
    const aspect = Math.max(1, width) / Math.max(1, height)
    this.camera = new THREE.PerspectiveCamera(42, aspect, 0.1, 200)

    this.controls = new OrbitControls(this.camera, domElement)
    this.controls.enableDamping = true
    this.controls.dampingFactor = 0.08
    this.controls.minPolarAngle = 0
    this.controls.maxPolarAngle = Math.PI / 2.15
    this.controls.minDistance = 5
    this.controls.maxDistance = 45

    this.snapToFollow(DEFAULT_ROBOT_TARGET)

    // Cancel any active reset glide if the user grabs the camera manually
    this.onControlsStart = () => {
      this.resetting = false
    }
    this.controls.addEventListener('start', this.onControlsStart)
  }

  snapToFollow(robotPosition: readonly [number, number, number]): void {
    this.following = true
    this.resetting = false
    this.controls.target.set(robotPosition[0], 0.35, robotPosition[2])
    this.camera.position.copy(this.controls.target).add(this.followOffset)
    const prevDamping = this.controls.enableDamping
    this.controls.enableDamping = false
    this.controls.update()
    this.controls.enableDamping = prevDamping
  }

  resetToFollow(): void {
    this.following = true
    this.resetting = true
    // Flush residual pan/orbit inertia before gliding back to the default Follow framing
    const prevDamping = this.controls.enableDamping
    this.controls.enableDamping = false
    this.controls.update()
    this.controls.enableDamping = prevDamping
  }

  update(dt: number, robotPosition: [number, number, number]): void {
    const safeDt = Math.min(Math.max(dt, 0), 0.1)
    const alpha = 1 - Math.exp(-8 * safeDt)

    if (this.resetting) {
      this.scratchTarget.set(robotPosition[0], 0.35, robotPosition[2])
      this.scratchGoalPos.copy(this.scratchTarget).add(this.followOffset)

      this.controls.target.lerp(this.scratchTarget, alpha)
      this.camera.position.lerp(this.scratchGoalPos, alpha)

      if (
        this.controls.target.distanceToSquared(this.scratchTarget) < 0.001 &&
        this.camera.position.distanceToSquared(this.scratchGoalPos) < 0.002
      ) {
        this.controls.target.copy(this.scratchTarget)
        this.camera.position.copy(this.scratchGoalPos)
        this.resetting = false
      }
      this.controls.update()
      return
    }

    if (this.following) {
      this.scratchTarget.set(robotPosition[0], 0.35, robotPosition[2])
      this.scratchPrevTarget.copy(this.controls.target)
      this.controls.target.lerp(this.scratchTarget, alpha)

      const dx = this.controls.target.x - this.scratchPrevTarget.x
      const dy = this.controls.target.y - this.scratchPrevTarget.y
      const dz = this.controls.target.z - this.scratchPrevTarget.z
      this.camera.position.x += dx
      this.camera.position.y += dy
      this.camera.position.z += dz
    }

    this.scratchPreUpdateTarget.copy(this.controls.target)
    this.controls.update()

    // Left-drag orbit and wheel zoom keep target fixed; panning shifts target, releasing Follow
    if (
      this.following &&
      this.controls.target.distanceToSquared(this.scratchPreUpdateTarget) > 1e-6
    ) {
      this.following = false
    }
  }

  resize(width: number, height: number): void {
    if (width <= 0 || height <= 0) return
    this.camera.aspect = width / height
    this.camera.updateProjectionMatrix()
  }

  dispose(): void {
    this.controls.removeEventListener('start', this.onControlsStart)
    this.controls.dispose()
  }
}
