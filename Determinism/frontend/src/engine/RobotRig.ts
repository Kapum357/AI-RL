import * as THREE from 'three'
import { COLOR_MAP, type PayloadItem } from '../types'

const MATERIAL_COLORS: Record<string, string> = {
  FUSE: '#fbbf24',
  CHIP: '#34d399',
  CABLE: '#a78bfa',
}

type BatteryTier = 'nominal' | 'low' | 'critical'

export class RobotRig {
  readonly group = new THREE.Group()

  private readonly bodyGroup = new THREE.Group()
  private readonly cargoSlotsGroup = new THREE.Group()
  private readonly wheels: THREE.Group[] = []
  private readonly visorMaterial: THREE.MeshStandardMaterial

  private readonly ownedGeometries: THREE.BufferGeometry[] = []
  private readonly ownedMaterials: THREE.Material[] = []

  // Shared miniature cargo geometries & cached materials
  private readonly keyGeo: THREE.OctahedronGeometry
  private readonly toolHeadGeo: THREE.BoxGeometry
  private readonly toolHandleGeo: THREE.BoxGeometry
  private readonly matCubeGeo: THREE.BoxGeometry
  private readonly toolHeadMat: THREE.MeshStandardMaterial
  private readonly toolHandleMat: THREE.MeshStandardMaterial
  private readonly cargoColorMaterials = new Map<string, THREE.MeshStandardMaterial>()

  private wheelSpin = 0
  private lastBatteryTier: BatteryTier = 'nominal'
  private lastCargoSig = ''

  constructor(scene?: THREE.Scene) {
    this.group.name = 'RobotRig'
    this.group.add(this.bodyGroup)

    // Chassis
    const chassisGeo = new THREE.BoxGeometry(0.55, 0.4, 0.55)
    const chassisMat = new THREE.MeshStandardMaterial({
      color: '#f1f5f9',
      roughness: 0.35,
      metalness: 0.2,
    })
    const chassisMesh = new THREE.Mesh(chassisGeo, chassisMat)
    chassisMesh.position.set(0, 0.15, 0)
    this.bodyGroup.add(chassisMesh)
    this.ownedGeometries.push(chassisGeo)
    this.ownedMaterials.push(chassisMat)

    // Head
    const headGeo = new THREE.BoxGeometry(0.45, 0.12, 0.45)
    const headMat = new THREE.MeshStandardMaterial({ color: '#e2e8f0' })
    const headMesh = new THREE.Mesh(headGeo, headMat)
    headMesh.position.set(0, 0.4, 0)
    this.bodyGroup.add(headMesh)
    this.ownedGeometries.push(headGeo)
    this.ownedMaterials.push(headMat)

    // Visor faces local +Z — yaw aligns +Z with movement direction
    const visorGeo = new THREE.BoxGeometry(0.38, 0.1, 0.06)
    this.visorMaterial = new THREE.MeshStandardMaterial({
      color: '#22d3ee',
      emissive: '#0891b2',
      emissiveIntensity: 1.2,
    })
    const visorMesh = new THREE.Mesh(visorGeo, this.visorMaterial)
    visorMesh.position.set(0, 0.22, 0.28)
    this.bodyGroup.add(visorMesh)
    this.ownedGeometries.push(visorGeo)
    this.ownedMaterials.push(this.visorMaterial)

    // Rear/top cargo rack frame
    const rackBaseGeo = new THREE.BoxGeometry(0.46, 0.025, 0.24)
    const rackRailGeo = new THREE.BoxGeometry(0.025, 0.055, 0.24)
    const rackBackGeo = new THREE.BoxGeometry(0.46, 0.055, 0.025)
    const rackMat = new THREE.MeshStandardMaterial({
      color: '#334155',
      roughness: 0.45,
      metalness: 0.5,
    })
    const rackBase = new THREE.Mesh(rackBaseGeo, rackMat)
    rackBase.position.set(0, 0.475, -0.09)
    const leftRail = new THREE.Mesh(rackRailGeo, rackMat)
    leftRail.position.set(-0.218, 0.505, -0.09)
    const rightRail = new THREE.Mesh(rackRailGeo, rackMat)
    rightRail.position.set(0.218, 0.505, -0.09)
    const backRail = new THREE.Mesh(rackBackGeo, rackMat)
    backRail.position.set(0, 0.505, -0.2)

    this.bodyGroup.add(rackBase, leftRail, rightRail, backRail)
    this.bodyGroup.add(this.cargoSlotsGroup)
    this.ownedGeometries.push(rackBaseGeo, rackRailGeo, rackBackGeo)
    this.ownedMaterials.push(rackMat)

    // 4 spinning wheels with tread accents so rotation is visible
    const wheelCoreGeo = new THREE.BoxGeometry(0.12, 0.11, 0.11)
    const wheelTreadGeo = new THREE.BoxGeometry(0.13, 0.032, 0.126)
    const wheelCoreMat = new THREE.MeshStandardMaterial({ color: '#0f172a' })
    const wheelTreadMat = new THREE.MeshStandardMaterial({ color: '#475569' })
    this.ownedGeometries.push(wheelCoreGeo, wheelTreadGeo)
    this.ownedMaterials.push(wheelCoreMat, wheelTreadMat)

    const wheelPositions: [number, number, number][] = [
      [-0.22, -0.02, -0.22],
      [0.22, -0.02, -0.22],
      [-0.22, -0.02, 0.22],
      [0.22, -0.02, 0.22],
    ]
    for (const [wx, wy, wz] of wheelPositions) {
      const wheelPivot = new THREE.Group()
      wheelPivot.position.set(wx, wy, wz)
      const tire = new THREE.Mesh(wheelCoreGeo, wheelCoreMat)
      const tread = new THREE.Mesh(wheelTreadGeo, wheelTreadMat)
      wheelPivot.add(tire, tread)
      this.group.add(wheelPivot)
      this.wheels.push(wheelPivot)
    }

    // Shared geometries/materials for miniature cargo meshes
    this.keyGeo = new THREE.OctahedronGeometry(0.062, 0)
    this.toolHeadGeo = new THREE.BoxGeometry(0.095, 0.055, 0.045)
    this.toolHandleGeo = new THREE.BoxGeometry(0.035, 0.07, 0.03)
    this.matCubeGeo = new THREE.BoxGeometry(0.095, 0.075, 0.095)
    this.toolHeadMat = new THREE.MeshStandardMaterial({
      color: '#94a3b8',
      metalness: 0.6,
      roughness: 0.3,
    })
    this.toolHandleMat = new THREE.MeshStandardMaterial({
      color: '#f97316',
      emissive: '#ea580c',
      emissiveIntensity: 0.25,
    })
    this.ownedGeometries.push(
      this.keyGeo,
      this.toolHeadGeo,
      this.toolHandleGeo,
      this.matCubeGeo,
    )
    this.ownedMaterials.push(this.toolHeadMat, this.toolHandleMat)

    if (scene) {
      scene.add(this.group)
    }
  }

  private getCargoColorMaterial(hex: string, emissiveIntensity = 0.55): THREE.MeshStandardMaterial {
    const key = `${hex}_${emissiveIntensity}`
    let mat = this.cargoColorMaterials.get(key)
    if (!mat) {
      mat = new THREE.MeshStandardMaterial({
        color: hex,
        emissive: hex,
        emissiveIntensity,
        roughness: 0.3,
      })
      this.cargoColorMaterials.set(key, mat)
      this.ownedMaterials.push(mat)
    }
    return mat
  }

  setPose(
    position: [number, number, number],
    yaw: number,
    isMoving: boolean,
    dt: number,
  ): void {
    this.group.position.set(position[0], position[1], position[2])
    this.group.rotation.y = yaw

    const safeDt = Math.min(Math.max(dt, 0), 0.1)
    if (isMoving && safeDt > 0) {
      this.wheelSpin += safeDt * 12
      for (const wheel of this.wheels) {
        wheel.rotation.x = this.wheelSpin
      }
      this.bodyGroup.position.y = Math.abs(Math.sin(this.wheelSpin * 0.5)) * 0.015
    } else if (this.bodyGroup.position.y > 0.0005) {
      this.bodyGroup.position.y *= Math.max(0, 1 - safeDt * 12)
      if (this.bodyGroup.position.y < 0.0005) this.bodyGroup.position.y = 0
    }
  }

  setBatteryRatio(ratio: number): void {
    const clamped = Math.min(1, Math.max(0, ratio))
    const tier: BatteryTier =
      clamped < 0.15 ? 'critical' : clamped < 0.3 ? 'low' : 'nominal'
    if (tier === this.lastBatteryTier) return
    this.lastBatteryTier = tier

    if (tier === 'critical') {
      this.visorMaterial.color.set('#f87171')
      this.visorMaterial.emissive.set('#dc2626')
      this.visorMaterial.emissiveIntensity = 1.5
    } else if (tier === 'low') {
      this.visorMaterial.color.set('#fbbf24')
      this.visorMaterial.emissive.set('#d97706')
      this.visorMaterial.emissiveIntensity = 1.35
    } else {
      this.visorMaterial.color.set('#22d3ee')
      this.visorMaterial.emissive.set('#0891b2')
      this.visorMaterial.emissiveIntensity = 1.2
    }
  }

  syncCargo(payload: PayloadItem[]): void {
    let sig = ''
    for (let i = 0; i < payload.length; i++) {
      const item = payload[i]
      if (item.kind === 'key') sig += `k:${item.id}|`
      else if (item.kind === 'tool') sig += `t:${item.id}|`
      else sig += `m:${item.type}|`
    }
    if (sig === this.lastCargoSig) return
    this.lastCargoSig = sig

    this.cargoSlotsGroup.clear()

    for (let i = 0; i < payload.length; i++) {
      const item = payload[i]
      const col = i % 3
      const row = Math.floor(i / 3)
      const sx = (col - 1) * 0.135
      const sy = 0.545 + row * 0.125
      const sz = -0.09

      if (item.kind === 'key') {
        const hex = COLOR_MAP[item.color] ?? item.color
        const mesh = new THREE.Mesh(this.keyGeo, this.getCargoColorMaterial(hex, 0.65))
        mesh.position.set(sx, sy, sz)
        this.cargoSlotsGroup.add(mesh)
      } else if (item.kind === 'tool') {
        const toolGroup = new THREE.Group()
        toolGroup.position.set(sx, sy, sz)
        const head = new THREE.Mesh(this.toolHeadGeo, this.toolHeadMat)
        const handle = new THREE.Mesh(this.toolHandleGeo, this.toolHandleMat)
        handle.position.set(0.04, 0.03, 0)
        toolGroup.add(head, handle)
        this.cargoSlotsGroup.add(toolGroup)
      } else {
        const hex = MATERIAL_COLORS[item.type] ?? '#e2e8f0'
        const mesh = new THREE.Mesh(
          this.matCubeGeo,
          this.getCargoColorMaterial(hex, 0.35),
        )
        mesh.position.set(sx, sy - 0.005, sz)
        this.cargoSlotsGroup.add(mesh)
      }
    }
  }

  dispose(): void {
    this.cargoSlotsGroup.clear()
    this.group.removeFromParent()
    for (const geo of this.ownedGeometries) geo.dispose()
    for (const mat of this.ownedMaterials) mat.dispose()
    this.ownedGeometries.length = 0
    this.ownedMaterials.length = 0
    this.cargoColorMaterials.clear()
  }
}
