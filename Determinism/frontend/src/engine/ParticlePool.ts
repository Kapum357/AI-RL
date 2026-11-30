import * as THREE from 'three'
import type { PlanStep } from '../types'

const TWO_PI = Math.PI * 2

export class ParticlePool {
  readonly mesh: THREE.InstancedMesh

  private readonly scene: THREE.Scene
  private readonly maxParticles: number
  private readonly geometry: THREE.BoxGeometry
  private readonly material: THREE.MeshBasicMaterial

  // Flat SoA buffers — zero per-frame heap allocations
  private readonly px: Float32Array
  private readonly py: Float32Array
  private readonly pz: Float32Array
  private readonly vx: Float32Array
  private readonly vy: Float32Array
  private readonly vz: Float32Array
  private readonly gravity: Float32Array
  private readonly drag: Float32Array
  private readonly age: Float32Array
  private readonly life: Float32Array
  private readonly baseSize: Float32Array
  private readonly rotY: Float32Array
  private readonly spin: Float32Array
  private readonly cr: Float32Array
  private readonly cg: Float32Array
  private readonly cb: Float32Array

  private activeCount = 0
  private readonly dummy = new THREE.Object3D()
  private readonly scratchColor = new THREE.Color(0xffffff)
  private readonly accentColor = new THREE.Color(0xffffff)

  constructor(scene: THREE.Scene, maxParticles = 256) {
    this.scene = scene
    this.maxParticles = Math.max(1, maxParticles)

    this.px = new Float32Array(this.maxParticles)
    this.py = new Float32Array(this.maxParticles)
    this.pz = new Float32Array(this.maxParticles)
    this.vx = new Float32Array(this.maxParticles)
    this.vy = new Float32Array(this.maxParticles)
    this.vz = new Float32Array(this.maxParticles)
    this.gravity = new Float32Array(this.maxParticles)
    this.drag = new Float32Array(this.maxParticles)
    this.age = new Float32Array(this.maxParticles)
    this.life = new Float32Array(this.maxParticles)
    this.baseSize = new Float32Array(this.maxParticles)
    this.rotY = new Float32Array(this.maxParticles)
    this.spin = new Float32Array(this.maxParticles)
    this.cr = new Float32Array(this.maxParticles)
    this.cg = new Float32Array(this.maxParticles)
    this.cb = new Float32Array(this.maxParticles)

    this.geometry = new THREE.BoxGeometry(1, 1, 1)
    this.material = new THREE.MeshBasicMaterial({
      color: 0xffffff,
      transparent: true,
      opacity: 0.92,
      toneMapped: false,
    })

    this.mesh = new THREE.InstancedMesh(this.geometry, this.material, this.maxParticles)
    this.mesh.instanceMatrix.setUsage(THREE.DynamicDrawUsage)
    this.mesh.frustumCulled = false
    this.mesh.castShadow = false
    this.mesh.receiveShadow = false
    this.mesh.count = 0
    this.mesh.visible = false

    // Pre-allocate instanceColor once so per-frame updates never allocate
    this.scratchColor.setHex(0xffffff)
    for (let i = 0; i < this.maxParticles; i++) {
      this.mesh.setColorAt(i, this.scratchColor)
    }
    if (this.mesh.instanceColor) {
      this.mesh.instanceColor.setUsage(THREE.DynamicDrawUsage)
    }

    this.scene.add(this.mesh)
  }

  emitActionVfx(
    step: PlanStep,
    worldPos: [number, number, number],
    colorHex: string,
  ): void {
    const cx = worldPos[0]
    const cy = worldPos[1]
    const cz = worldPos[2]
    this.scratchColor.set(colorHex)

    if (step.op === 'PICKUP') {
      const count = 22
      for (let i = 0; i < count; i++) {
        const angle = (i / count) * TWO_PI + (Math.random() - 0.5) * 0.3
        const radius = 0.25 + Math.random() * 0.22
        const cos = Math.cos(angle)
        const sin = Math.sin(angle)
        this.spawnParticle(
          cx + cos * radius,
          cy + 0.05 + Math.random() * 0.15,
          cz + sin * radius,
          -cos * 0.85,
          1.4 + Math.random() * 1.1,
          -sin * 0.85,
          0.8,
          2.2,
          0.42 + Math.random() * 0.18,
          0.07 + Math.random() * 0.04,
          (Math.random() - 0.5) * 6,
          this.scratchColor.r,
          this.scratchColor.g,
          this.scratchColor.b,
        )
      }
      return
    }

    if (step.op === 'DROP') {
      const count = 18
      for (let i = 0; i < count; i++) {
        const angle = (i / count) * TWO_PI + Math.random() * 0.25
        const speed = 1.0 + Math.random() * 1.4
        this.spawnParticle(
          cx,
          cy + 0.35,
          cz,
          Math.cos(angle) * speed,
          0.4 + Math.random() * 0.9,
          Math.sin(angle) * speed,
          -6.5,
          2.5,
          0.45 + Math.random() * 0.2,
          0.075 + Math.random() * 0.04,
          (Math.random() - 0.5) * 5,
          this.scratchColor.r,
          this.scratchColor.g,
          this.scratchColor.b,
        )
      }
      return
    }

    if (step.op === 'INTERACT') {
      if (step.action === 'OPEN_DOOR') {
        const count = 32
        this.accentColor.set('#ffffff')
        for (let i = 0; i < count; i++) {
          const angle = Math.random() * TWO_PI
          const spread = 0.15 + Math.random() * 0.35
          const bright = i % 4 === 0
          const col = bright ? this.accentColor : this.scratchColor
          this.spawnParticle(
            cx + (Math.random() - 0.5) * 0.65,
            Math.max(0.15, cy + (Math.random() - 0.5) * 0.7),
            cz + (Math.random() - 0.5) * 0.65,
            Math.cos(angle) * spread * 2.2,
            1.2 + Math.random() * 2.2,
            Math.sin(angle) * spread * 2.2,
            -2.4,
            1.8,
            0.55 + Math.random() * 0.25,
            0.08 + Math.random() * 0.05,
            (Math.random() - 0.5) * 8,
            col.r,
            col.g,
            col.b,
          )
        }
        return
      }

      if (step.action === 'REPAIR') {
        const count = 30
        this.accentColor.set('#fef08a')
        for (let i = 0; i < count; i++) {
          const angle = Math.random() * TWO_PI
          const speed = 1.4 + Math.random() * 2.8
          const isHotSpark = i % 2 === 0
          const col = isHotSpark ? this.accentColor : this.scratchColor
          this.spawnParticle(
            cx + (Math.random() - 0.5) * 0.25,
            cy + 0.1 + Math.random() * 0.2,
            cz + (Math.random() - 0.5) * 0.25,
            Math.cos(angle) * speed,
            1.6 + Math.random() * 2.4,
            Math.sin(angle) * speed,
            -9.2,
            1.1,
            0.4 + Math.random() * 0.3,
            0.055 + Math.random() * 0.04,
            (Math.random() - 0.5) * 10,
            col.r,
            col.g,
            col.b,
          )
        }
        return
      }

      if (step.action === 'ACTIVATE') {
        const count = 38
        this.accentColor.set('#67e8f9')
        for (let i = 0; i < count; i++) {
          const angle = (i / count) * TWO_PI + (Math.random() - 0.5) * 0.2
          const radial = 1.2 + Math.random() * 2.2
          const col = i % 3 === 0 ? this.accentColor : this.scratchColor
          this.spawnParticle(
            cx,
            cy + 0.3,
            cz,
            Math.cos(angle) * radial,
            2.2 + Math.random() * 2.6,
            Math.sin(angle) * radial,
            -4.2,
            1.4,
            0.65 + Math.random() * 0.3,
            0.09 + Math.random() * 0.05,
            (Math.random() - 0.5) * 7,
            col.r,
            col.g,
            col.b,
          )
        }
        return
      }

      if (step.action === 'RECHARGE') {
        const count = 30
        this.accentColor.set('#fef08a')
        for (let i = 0; i < count; i++) {
          const angle = (i / count) * TWO_PI * 2
          const radius = 0.32 + Math.random() * 0.16
          const col = i % 3 === 0 ? this.accentColor : this.scratchColor
          this.spawnParticle(
            cx + Math.cos(angle) * radius,
            0.12 + Math.random() * 0.25,
            cz + Math.sin(angle) * radius,
            -Math.sin(angle) * 0.75,
            1.8 + Math.random() * 1.9,
            Math.cos(angle) * 0.75,
            0.6,
            1.5,
            0.6 + Math.random() * 0.25,
            0.075 + Math.random() * 0.04,
            6.5,
            col.r,
            col.g,
            col.b,
          )
        }
        return
      }
    }

    // Generic fallback burst
    const count = 12
    for (let i = 0; i < count; i++) {
      const angle = (i / count) * TWO_PI
      this.spawnParticle(
        cx,
        cy + 0.25,
        cz,
        Math.cos(angle) * 1.4,
        1.4 + Math.random(),
        Math.sin(angle) * 1.4,
        -5.0,
        1.8,
        0.45,
        0.07,
        4,
        this.scratchColor.r,
        this.scratchColor.g,
        this.scratchColor.b,
      )
    }
  }

  private spawnParticle(
    x: number,
    y: number,
    z: number,
    vx: number,
    vy: number,
    vz: number,
    gravity: number,
    drag: number,
    life: number,
    size: number,
    spin: number,
    r: number,
    g: number,
    b: number,
  ): void {
    let idx: number
    if (this.activeCount < this.maxParticles) {
      idx = this.activeCount++
    } else {
      // Recycle slot with lowest remaining lifetime
      idx = 0
      let minRem = this.life[0] - this.age[0]
      for (let i = 1; i < this.maxParticles; i++) {
        const rem = this.life[i] - this.age[i]
        if (rem < minRem) {
          minRem = rem
          idx = i
        }
      }
    }

    this.px[idx] = x
    this.py[idx] = y
    this.pz[idx] = z
    this.vx[idx] = vx
    this.vy[idx] = vy
    this.vz[idx] = vz
    this.gravity[idx] = gravity
    this.drag[idx] = drag
    this.age[idx] = 0
    this.life[idx] = life
    this.baseSize[idx] = size
    this.rotY[idx] = Math.random() * TWO_PI
    this.spin[idx] = spin
    this.cr[idx] = r
    this.cg[idx] = g
    this.cb[idx] = b
  }

  update(dt: number): void {
    if (this.activeCount === 0) {
      if (this.mesh.visible) {
        this.mesh.count = 0
        this.mesh.visible = false
      }
      return
    }

    const safeDt = Math.min(Math.max(dt, 0), 0.1)
    let i = 0
    while (i < this.activeCount) {
      const nextAge = this.age[i] + safeDt
      if (nextAge >= this.life[i]) {
        const last = this.activeCount - 1
        if (i !== last) {
          this.px[i] = this.px[last]
          this.py[i] = this.py[last]
          this.pz[i] = this.pz[last]
          this.vx[i] = this.vx[last]
          this.vy[i] = this.vy[last]
          this.vz[i] = this.vz[last]
          this.gravity[i] = this.gravity[last]
          this.drag[i] = this.drag[last]
          this.age[i] = this.age[last]
          this.life[i] = this.life[last]
          this.baseSize[i] = this.baseSize[last]
          this.rotY[i] = this.rotY[last]
          this.spin[i] = this.spin[last]
          this.cr[i] = this.cr[last]
          this.cg[i] = this.cg[last]
          this.cb[i] = this.cb[last]
        }
        this.activeCount--
        continue
      }

      this.age[i] = nextAge
      const damp = Math.exp(-this.drag[i] * safeDt)
      this.vx[i] *= damp
      this.vy[i] = this.vy[i] * damp + this.gravity[i] * safeDt
      this.vz[i] *= damp

      this.px[i] += this.vx[i] * safeDt
      this.py[i] += this.vy[i] * safeDt
      this.pz[i] += this.vz[i] * safeDt
      this.rotY[i] += this.spin[i] * safeDt

      if (this.py[i] < 0.04 && this.vy[i] < 0) {
        this.py[i] = 0.04
        this.vy[i] = -this.vy[i] * 0.35
      }

      const t = nextAge / this.life[i]
      const scale = Math.max(0.001, this.baseSize[i] * (1 - t * t))

      this.dummy.position.set(this.px[i], this.py[i], this.pz[i])
      this.dummy.rotation.set(this.rotY[i] * 0.5, this.rotY[i], 0)
      this.dummy.scale.setScalar(scale)
      this.dummy.updateMatrix()
      this.mesh.setMatrixAt(i, this.dummy.matrix)

      const fade = 1 - t * 0.45
      this.scratchColor.setRGB(this.cr[i] * fade, this.cg[i] * fade, this.cb[i] * fade)
      this.mesh.setColorAt(i, this.scratchColor)

      i++
    }

    this.mesh.count = this.activeCount
    this.mesh.visible = this.activeCount > 0
    this.mesh.instanceMatrix.needsUpdate = true
    if (this.mesh.instanceColor) {
      this.mesh.instanceColor.needsUpdate = true
    }
  }

  clear(): void {
    this.activeCount = 0
    this.mesh.count = 0
    this.mesh.visible = false
  }

  dispose(): void {
    this.clear()
    this.scene.remove(this.mesh)
    this.geometry.dispose()
    this.material.dispose()
    this.mesh.dispose()
  }
}
