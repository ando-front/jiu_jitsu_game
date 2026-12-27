// PLATFORM — Three.js scene for Stage 1. Renders two articulated blockmen +
// ground, an overlay vignette for judgment windows, and transient event
// pulses (flash / shake / tint) triggered by SimEvents.
//
// Stage 1 stays deliberately low-fi in *materials* (flat capsules, no
// textures), but the rigs are fully articulated: every joint is driven by
// pose targets from [pose.ts] through damped springs, so FSM snaps read as
// fast-but-continuous human motion — reaches lunge, grips pull, posture
// breaks crumple, locked guards squeeze, and both bodies breathe.

import * as THREE from "three";
import { RIG_DIMS, TOP_PLACEMENT } from "./pose.js";
import type { ArmPose, BodyPose, LegPose } from "./pose.js";

export interface Scene3D {
  renderer: THREE.WebGLRenderer;
  scene: THREE.Scene;
  camera: THREE.PerspectiveCamera;
  bottom: BlockmanRig;
  top: BlockmanRig;
  setWindowTint(strength: number): void;
  setInitiative(tint: InitiativeTint): void;
  // §5.4 — warm-colour shift proportional to "how spent" the player's
  // stamina is. Takes a normalised 0–1 fatigue value where 1 = fully
  // spent. Scene handles the actual vignette colour interpolation so
  // main.ts only needs to publish the scalar.
  setStaminaFatigue(fatigue: number): void;
  // Drives both rigs toward the given pose targets. `nowMs` is the sim's
  // game clock; spring smoothing uses its deltas, so judgment-window
  // slow-mo automatically slows the bodies.
  updateMotion(bottomPose: BodyPose, topPose: BodyPose, nowMs: number): void;
  // Transient pulses triggered by sim events. The caller fires-and-forgets
  // these; the scene owns the decay animation.
  pulseFlash(color: THREE.ColorRepresentation, durationMs?: number): void;
  pulseShake(rig: "bottom" | "top", amplitude?: number, durationMs?: number): void;
  updatePulses(realDtMs: number): void;
  resize(w: number, h: number): void;
  render(): void;
}

export type InitiativeTint = "Bottom" | "Top" | "Neutral";

// Named impact reactions. Each kicks velocity into specific joint springs,
// so the rig visibly flinches and then settles — far more physical than a
// positional shake. Fire-and-forget from SimEvents.
export type ImpulseKind =
  | "ARM_L_FLUNG"   // parried: arm knocked outward
  | "ARM_R_FLUNG"
  | "ARM_L_RECOIL"  // grip broken / cut: arm snaps back in
  | "ARM_R_RECOIL"
  | "TORSO_JERK"    // yanked toward the opponent (grip established)
  | "TORSO_JOLT";   // hit/staggered (pass pressure, impacts)

export interface BlockmanRig {
  root: THREE.Group;
  body: THREE.Mesh;
  impulse(kind: ImpulseKind): void;
  setBreakBucket(bucket: number): void;
  // §D3 — colour limbs by FSM state so input → state changes are visible
  // on top of the joint animation. State enum strings come from
  // [hand_fsm.ts] / [foot_fsm.ts]; "IDLE" reverts to base body colour.
  setLimbState(limb: "armL" | "armR" | "legL" | "legR", state: string): void;
  applyPose(pose: BodyPose, nowMs: number): void;
  // Shake offsets live on a dedicated group between root and body so the
  // pose application never fights the pulse animation.
  shakeGroup: THREE.Group;
}

// -----------------------------------------------------------------------------
// Damped-spring joint smoothing. Semi-implicit Euler, sub-stepped so the
// stiffest joints stay stable across rAF hitches. Slight underdamping on the
// arms gives reaches a snappy overshoot.

type Spring = { x: number; v: number };

const SPRING_SUBSTEP_S = 0.008;

function stepSpring(s: Spring, target: number, dtS: number, freqHz: number, zeta: number): number {
  const w = 2 * Math.PI * freqHz;
  let remaining = Math.min(dtS, 0.1);
  while (remaining > 0) {
    const h = Math.min(SPRING_SUBSTEP_S, remaining);
    const a = -w * w * (s.x - target) - 2 * zeta * w * s.v;
    s.v += a * h;
    s.x += s.v * h;
    remaining -= h;
  }
  return s.x;
}

// Per-group spring tuning: arms snap (visible overshoot), torso settles.
const TUNE = {
  arm: { freq: 5.5, zeta: 0.65 },
  leg: { freq: 4.0, zeta: 0.80 },
  torso: { freq: 3.0, zeta: 0.90 },
  pelvis: { freq: 4.0, zeta: 1.0 },
} as const;

// -----------------------------------------------------------------------------

export function createScene(canvas: HTMLCanvasElement): Scene3D {
  const renderer = new THREE.WebGLRenderer({ canvas, antialias: true });
  renderer.setPixelRatio(Math.min(window.devicePixelRatio, 2));

  const scene = new THREE.Scene();
  scene.background = new THREE.Color(0x15161a);

  // Low ground-level framing: supine guard player in the foreground,
  // kneeling opponent behind — approximates the over-the-shoulder pillar.
  const camera = new THREE.PerspectiveCamera(55, 1, 0.1, 100);
  camera.position.set(0, 1.25, 1.9);
  camera.lookAt(0, 0.55, -0.7);

  scene.add(new THREE.HemisphereLight(0xbcd4ff, 0x1a1a20, 0.8));
  const key = new THREE.DirectionalLight(0xffffff, 1.1);
  key.position.set(2, 4, 3);
  scene.add(key);

  const ground = new THREE.Mesh(
    new THREE.PlaneGeometry(20, 20),
    new THREE.MeshStandardMaterial({ color: 0x232328, roughness: 0.9 }),
  );
  ground.rotation.x = -Math.PI / 2;
  scene.add(ground);

  // Bottom rig is yaw-flipped π so that, with the pelvis pitched −π/2 into
  // the supine pose, the head lands toward the camera and the chest faces
  // up; mirrorXZ compensates its world-axis pelvis offsets for the flip.
  const bottom = buildBlockman("bottom", true);
  bottom.root.position.set(0, 0, 0);
  bottom.root.rotation.y = Math.PI;
  scene.add(bottom.root);

  // Top rig keeps yaw 0 — its local +z (chest front) faces the supine
  // player — and kneels close enough that the locked guard legs wrap its
  // waist with the ankles crossing behind its back.
  const top = buildBlockman("top", false);
  top.root.position.set(...TOP_PLACEMENT.origin);
  scene.add(top.root);

  // --- Vignette overlay ---
  const overlayScene = new THREE.Scene();
  const overlayCam = new THREE.OrthographicCamera(-1, 1, 1, -1, 0, 1);
  const overlayMaterial = new THREE.ShaderMaterial({
    transparent: true,
    depthTest: false,
    depthWrite: false,
    uniforms: {
      uWindowStrength: { value: 0 },
      uFlashStrength: { value: 0 },
      uFlashColor: { value: new THREE.Color(0xffffff) },
      uVignetteColor: { value: new THREE.Color(0xfff2d0) },
      // §5.4 — 0 = no fatigue (neutral), 1 = fully spent (warm shift).
      uStaminaFatigue: { value: 0 },
      uStaminaColor: { value: new THREE.Color(0xd06030) },
    },
    vertexShader: /* glsl */ `
      varying vec2 vUv;
      void main() {
        vUv = uv;
        gl_Position = vec4(position.xy, 0.0, 1.0);
      }
    `,
    fragmentShader: /* glsl */ `
      varying vec2 vUv;
      uniform float uWindowStrength;
      uniform float uFlashStrength;
      uniform vec3  uFlashColor;
      uniform vec3  uVignetteColor;
      uniform float uStaminaFatigue;
      uniform vec3  uStaminaColor;
      void main() {
        vec2 c = vUv - 0.5;
        float r = length(c);
        float vignette = smoothstep(0.35, 0.8, r) * uWindowStrength;
        // §5.4 stamina grading — edges darken & shift warm as fatigue rises.
        float staminaVignette = smoothstep(0.28, 0.72, r) * uStaminaFatigue;
        vec3 rgb = mix(vec3(0.0), uVignetteColor, uWindowStrength * 0.25);
        rgb = mix(rgb, uStaminaColor, staminaVignette * 0.75);
        rgb = mix(rgb, uFlashColor, uFlashStrength);
        float alpha = max(max(vignette, staminaVignette * 0.65), uFlashStrength);
        gl_FragColor = vec4(rgb, alpha);
      }
    `,
  });
  const overlayQuad = new THREE.Mesh(
    new THREE.PlaneGeometry(2, 2),
    overlayMaterial,
  );
  overlayScene.add(overlayQuad);

  const initiativeLight = new THREE.HemisphereLight(0xffffff, 0x0, 0.2);
  scene.add(initiativeLight);

  // --- Transient pulses ---
  // Flash: uniform on the overlay. Decays linearly over `durationMs`.
  type Flash = { remainingMs: number; totalMs: number; color: THREE.Color };
  let activeFlash: Flash | null = null;

  // Shake: randomised per-frame offset on a rig's shake group, decays
  // linearly. The group is zeroed every updatePulses so shakes never drift.
  type Shake = { remainingMs: number; totalMs: number; amplitude: number; rig: "bottom" | "top" };
  const shakes: Shake[] = [];

  // Initiative camera dolly target — smoothed in updateMotion so the cut
  // between initiative states reads as a slow push, not a teleport.
  let cameraDollyTarget = 1.9;
  // Handheld camera: a fixed mount plus low-frequency operator drift +
  // breathing bob, layered every frame so the shot never sits dead still.
  const camBaseX = camera.position.x;
  const camBaseY = camera.position.y;
  const camLookAt = new THREE.Vector3(0, 0.55, -0.7);

  return {
    renderer,
    scene,
    camera,
    bottom,
    top,
    setWindowTint(strength: number) {
      overlayMaterial.uniforms.uWindowStrength!.value = Math.max(0, Math.min(1, strength));
    },
    setStaminaFatigue(fatigue: number) {
      overlayMaterial.uniforms.uStaminaFatigue!.value = Math.max(0, Math.min(1, fatigue));
    },
    setInitiative(tint: InitiativeTint) {
      cameraDollyTarget = 1.9 + (tint === "Bottom" ? -0.2 : tint === "Top" ? 0.2 : 0);
      const warm = 0xffe8c4;
      const cool = 0xbfd4ff;
      const neutral = 0xffffff;
      const hex = tint === "Bottom" ? warm : tint === "Top" ? cool : neutral;
      initiativeLight.color.setHex(hex);
    },
    updateMotion(bottomPose, topPose, nowMs) {
      bottom.applyPose(bottomPose, nowMs);
      top.applyPose(topPose, nowMs);
      camera.position.z += (cameraDollyTarget - camera.position.z) * 0.05;
      // Handheld drift: three incommensurate sines per axis → organic,
      // non-repeating operator sway, plus a slow vertical breathing bob.
      const t = nowMs / 1000;
      camera.position.x = camBaseX +
        Math.sin(t * 0.37) * 0.020 + Math.sin(t * 0.91 + 1.7) * 0.008;
      camera.position.y = camBaseY +
        Math.sin(t * 0.53 + 0.6) * 0.014 + Math.sin(t * 1.20) * 0.006;
      // Keep the framing centred on the action while it sways.
      camera.lookAt(
        camLookAt.x + Math.sin(t * 0.29) * 0.03,
        camLookAt.y + Math.sin(t * 0.43 + 2.1) * 0.02,
        camLookAt.z,
      );
    },
    pulseFlash(color, durationMs = 180) {
      activeFlash = {
        remainingMs: durationMs,
        totalMs: durationMs,
        color: new THREE.Color(color),
      };
    },
    pulseShake(rig, amplitude = 0.08, durationMs = 200) {
      shakes.push({ remainingMs: durationMs, totalMs: durationMs, amplitude, rig });
    },
    updatePulses(realDtMs: number) {
      // Flash decay.
      if (activeFlash !== null) {
        activeFlash.remainingMs -= realDtMs;
        if (activeFlash.remainingMs <= 0) {
          overlayMaterial.uniforms.uFlashStrength!.value = 0;
          activeFlash = null;
        } else {
          const t = activeFlash.remainingMs / activeFlash.totalMs;
          overlayMaterial.uniforms.uFlashStrength!.value = t;
          overlayMaterial.uniforms.uFlashColor!.value.copy(activeFlash.color);
        }
      }

      // Shake — rebuild each rig's shake offset from scratch every frame so
      // expiring shakes decay to exactly zero.
      bottom.shakeGroup.position.set(0, 0, 0);
      top.shakeGroup.position.set(0, 0, 0);
      for (let i = shakes.length - 1; i >= 0; i -= 1) {
        const s = shakes[i]!;
        s.remainingMs -= realDtMs;
        if (s.remainingMs <= 0) {
          shakes.splice(i, 1);
          continue;
        }
        const t = s.remainingMs / s.totalMs;
        const rig = s.rig === "bottom" ? bottom : top;
        rig.shakeGroup.position.x += (Math.random() - 0.5) * s.amplitude * t;
        rig.shakeGroup.position.y += (Math.random() - 0.5) * s.amplitude * t * 0.3;
      }
    },
    resize(w, h) {
      renderer.setSize(w, h, false);
      camera.aspect = w / h;
      camera.updateProjectionMatrix();
    },
    render() {
      renderer.autoClear = true;
      renderer.render(scene, camera);
      renderer.autoClear = false;
      renderer.render(overlayScene, overlayCam);
    },
  };
}

// -----------------------------------------------------------------------------
// Articulated rig. Hierarchy (pivots at joints):
//
//   root → shakeGroup → pelvis
//     pelvis: torsoGroup (torso mesh, headGroup, shoulderL/R → elbowL/R)
//             hipL/R → kneeL/R
//
// Limb meshes hang along local −y from their joint group, so joint group
// rotations articulate them like bones.

// A limb segment capsule, centred on the bone it represents. `length` is the
// capsule's cylinder span (axis-aligned, excluding the hemispherical caps);
// `boneLength` is the joint→joint distance used to centre the mesh at the
// bone midpoint, so the rounded caps overlap each joint naturally.
function limbCapsule(
  radius: number,
  length: number,
  boneLength: number,
  material: THREE.Material,
): THREE.Mesh {
  const mesh = new THREE.Mesh(new THREE.CapsuleGeometry(radius, length, 6, 12), material);
  mesh.position.y = -boneLength / 2;
  return mesh;
}

// Gi colour palette (shared with Stage 2 BJJPoseRig.GiMaterial). A judogi is
// a single colour, but to read the two athletes apart at blockman fidelity we
// split top-half / bottom-half: one player wears blue over white, the other
// white over blue. The belt is brown-belt gold; the head is bare skin.
// One gi colour per player (jacket and trousers match, as a real gi does);
// the two players are told apart by gi, belt, skin and hair.
const GI_BLUE = 0x2446b8;
const GI_WHITE = 0xecebe4;
const LOOK = Object.freeze({
  bottom: { gi: GI_WHITE, belt: 0x6a3d9a, skin: 0xe2b08c, hair: 0x3a2618 },
  top: { gi: GI_BLUE, belt: 0x5a3a1e, skin: 0xc48a62, hair: 0x14110f },
});

// Exported for headless pose previews (tools/pose_preview.ts) — the rig and
// its spring smoothing run fine without a WebGL context. `mirrorXZ` negates
// the world-axis pelvis offsets for rigs whose root is yaw-flipped π.
// `role` picks the gi split: "top" = blue jacket / white pants, "bottom" =
// white jacket / blue pants.
export function buildBlockman(role: "top" | "bottom", mirrorXZ: boolean): BlockmanRig {
  // Jacket (torso + arms) vs pants (hips + legs) colours per role.
  const look = LOOK[role];
  const torsoColor = new THREE.Color(look.gi);
  const legColor = new THREE.Color(look.gi);
  // setBreakBucket retints the torso material, so break tinting reads on the
  // jacket; the leg/belt/head materials are left to their gi colours.
  const baseColor = torsoColor;

  const root = new THREE.Group();
  const shakeGroup = new THREE.Group();
  root.add(shakeGroup);
  const pelvis = new THREE.Group();
  shakeGroup.add(pelvis);

  // Torso/jacket material (retinted by setBreakBucket).
  const material = new THREE.MeshStandardMaterial({
    color: torsoColor.clone(),
    roughness: 0.6,
  });

  // Hips: trousers, on their own material so the break-tint never touches
  // them. The belt is a separate band at the waist with a knot in front, and
  // the jacket's skirt hangs over the hips below it.
  const hipsMat = new THREE.MeshStandardMaterial({ color: legColor.clone(), roughness: 0.7 });
  const pelvisMesh = new THREE.Mesh(new THREE.CapsuleGeometry(0.115, 0.12, 6, 12), hipsMat);
  pelvisMesh.rotation.z = Math.PI / 2;
  pelvisMesh.scale.set(1, 1, 0.9);
  pelvis.add(pelvisMesh);
  const beltMat = new THREE.MeshStandardMaterial({ color: new THREE.Color(look.belt), roughness: 0.6 });
  const belt = new THREE.Mesh(new THREE.CylinderGeometry(0.152, 0.158, 0.05, 20), beltMat);
  belt.position.y = 0.085;
  belt.scale.set(1.08, 1, 0.84);
  pelvis.add(belt);
  const knot = new THREE.Mesh(new THREE.BoxGeometry(0.07, 0.045, 0.04), beltMat);
  knot.position.set(0, 0.085, 0.135);
  pelvis.add(knot);
  for (const sx of [-1, 1]) {
    const tail = new THREE.Mesh(new THREE.BoxGeometry(0.03, 0.12, 0.015), beltMat);
    tail.position.set(sx * 0.03, 0.02, 0.145);
    tail.rotation.z = sx * 0.3;
    pelvis.add(tail);
  }

  const torsoGroup = new THREE.Group();
  torsoGroup.position.set(0, RIG_DIMS.pelvisToTorso, 0);
  pelvis.add(torsoGroup);

  // Skin material (head + neck — bare flesh above the gi collar).
  const headMat = new THREE.MeshStandardMaterial({
    color: new THREE.Color(look.skin),
    roughness: 0.6,
  });
  const hairMat = new THREE.MeshStandardMaterial({ color: new THREE.Color(look.hair), roughness: 0.9 });
  // Jacket trim (lapels, collar): a shade off the gi so the wrap reads.
  const trimMat = new THREE.MeshStandardMaterial({
    color: torsoColor.clone().multiplyScalar(role === "top" ? 0.72 : 0.84),
    roughness: 0.7,
  });
  // Jacket skirt: open cone flaring over the hips, below the belt.
  const skirt = new THREE.Mesh(
    new THREE.CylinderGeometry(0.155, 0.185, 0.15, 20, 1, true),
    new THREE.MeshStandardMaterial({ color: torsoColor.clone(), roughness: 0.7, side: THREE.DoubleSide }),
  );
  skirt.position.y = -0.005;
  skirt.scale.set(1.08, 1, 0.86);
  pelvis.add(skirt);

  // Two-segment torso: a narrower abdomen (lower) tapering up into a broad
  // chest (upper) for shoulder breadth. Both wear the jacket material so the
  // break-tint reads across the whole torso. The chest is the `body` ref and
  // the breathing-scale target.
  const lowerTorsoMesh = new THREE.Mesh(new THREE.CapsuleGeometry(0.12, 0.16, 6, 12), material);
  lowerTorsoMesh.position.y = 0.06;
  lowerTorsoMesh.scale.set(1.08, 1, 0.84);
  torsoGroup.add(lowerTorsoMesh);
  // Lapels: two bands crossing from the shoulders down to the belt, left
  // over right, with a wedge of skin at the neck.
  for (const sx of [-1, 1]) {
    const lapel = new THREE.Mesh(new THREE.BoxGeometry(0.045, 0.44, 0.02), trimMat);
    lapel.position.set(sx * 0.055, 0.25, 0.118 + (sx > 0 ? 0.006 : 0));
    lapel.rotation.z = sx * 0.30;
    lapel.rotation.x = -0.05;
    torsoGroup.add(lapel);
  }
  const chestSkin = new THREE.Mesh(new THREE.BoxGeometry(0.07, 0.10, 0.02), headMat);
  chestSkin.position.set(0, 0.43, 0.112);
  torsoGroup.add(chestSkin);

  const torsoMesh = new THREE.Mesh(new THREE.CapsuleGeometry(0.14, 0.28, 6, 14), material);
  torsoMesh.position.y = 0.30;
  torsoGroup.add(torsoMesh);

  // Neck: a short cylinder bridging chest top and head (skin).
  const neckMesh = new THREE.Mesh(new THREE.CylinderGeometry(0.055, 0.055, 0.10, 12), headMat);
  neckMesh.position.y = 0.50;
  torsoGroup.add(neckMesh);

  const headGroup = new THREE.Group();
  headGroup.position.set(0, RIG_DIMS.headY, 0);
  torsoGroup.add(headGroup);
  const headMesh = new THREE.Mesh(new THREE.SphereGeometry(0.11, 20, 16), headMat);
  headMesh.position.y = RIG_DIMS.headCenterY;
  headMesh.scale.set(0.9, 1.08, 0.98);
  headGroup.add(headMesh);
  // Hair: a cap over the crown and the back of the head.
  const hair = new THREE.Mesh(new THREE.SphereGeometry(0.116, 20, 14, 0, Math.PI * 2, 0, Math.PI * 0.52), hairMat);
  hair.position.set(0, RIG_DIMS.headCenterY + 0.006, -0.008);
  hair.rotation.x = -0.42;
  hair.scale.set(0.92, 1.08, 1.0);
  headGroup.add(hair);
  // Face: brow line, eyes and nose are enough to read which way the head
  // is turned — the thing that matters in a grappling pose.
  for (const sx of [-1, 1]) {
    const eye = new THREE.Mesh(new THREE.SphereGeometry(0.012, 8, 6), hairMat);
    eye.position.set(sx * 0.038, RIG_DIMS.headCenterY + 0.012, 0.1);
    headGroup.add(eye);
    const ear = new THREE.Mesh(new THREE.SphereGeometry(0.022, 8, 6), headMat);
    ear.position.set(sx * 0.098, RIG_DIMS.headCenterY, 0.0);
    ear.scale.set(0.5, 1, 0.8);
    headGroup.add(ear);
  }
  const nose = new THREE.Mesh(new THREE.SphereGeometry(0.016, 8, 6), headMat);
  nose.position.set(0, RIG_DIMS.headCenterY - 0.012, 0.108);
  headGroup.add(nose);

  // Limbs need their own materials so we can tint them per FSM state
  // without affecting the torso/head. Upper + lower segments share one
  // material per limb. Arms wear the jacket colour, legs the pants colour.
  const armLMat = new THREE.MeshStandardMaterial({ color: torsoColor.clone(), roughness: 0.6 });
  const armRMat = new THREE.MeshStandardMaterial({ color: torsoColor.clone(), roughness: 0.6 });
  const legLMat = new THREE.MeshStandardMaterial({ color: legColor.clone(), roughness: 0.6 });
  const legRMat = new THREE.MeshStandardMaterial({ color: legColor.clone(), roughness: 0.6 });

  type ArmJoints = { shoulder: THREE.Group; elbow: THREE.Group; hand: THREE.Mesh };
  function buildArm(sideX: number, mat: THREE.Material): ArmJoints {
    const shoulder = new THREE.Group();
    shoulder.position.set(sideX, RIG_DIMS.shoulderY, 0);
    // YXZ to match pose.ts's arm IK decomposition (yaw aims the bend
    // plane, pitch raises the arm within it).
    shoulder.rotation.order = "YXZ";
    torsoGroup.add(shoulder);
    shoulder.add(limbCapsule(0.05, 0.25, RIG_DIMS.upperArm, mat));
    // Shoulder cap rounds the jacket out to the arm.
    shoulder.add(new THREE.Mesh(new THREE.SphereGeometry(0.068, 12, 10), mat));
    const elbow = new THREE.Group();
    elbow.position.set(0, -RIG_DIMS.upperArm, 0);
    shoulder.add(elbow);
    // Sleeve stops short of the wrist; a bare forearm end shows below it.
    elbow.add(limbCapsule(0.042, 0.15, RIG_DIMS.foreArm - 0.06, mat));
    const wrist = new THREE.Mesh(new THREE.CapsuleGeometry(0.03, 0.07, 4, 8), headMat);
    wrist.position.y = -RIG_DIMS.foreArm + 0.045;
    elbow.add(wrist);
    // The hand is squashed/splayed by grip in applyArm.
    const hand = new THREE.Mesh(new THREE.SphereGeometry(0.045, 12, 10), headMat);
    hand.position.y = -RIG_DIMS.foreArm;
    elbow.add(hand);
    return { shoulder, elbow, hand };
  }

  type LegJoints = { hip: THREE.Group; knee: THREE.Group; ankle: THREE.Group };
  function buildLeg(sideX: number, mat: THREE.Material): LegJoints {
    const hip = new THREE.Group();
    hip.position.set(sideX, RIG_DIMS.hipY, 0);
    // YXZ: yaw turns the knee's fold plane first, then pitch lifts the
    // thigh within it — matches pose.ts's solveLeg decomposition.
    hip.rotation.order = "YXZ";
    pelvis.add(hip);
    hip.add(limbCapsule(0.072, 0.37, RIG_DIMS.thigh, mat));
    const knee = new THREE.Group();
    knee.position.set(0, -RIG_DIMS.thigh, 0);
    hip.add(knee);
    // Trouser leg ends above the ankle.
    knee.add(limbCapsule(0.054, 0.22, RIG_DIMS.shin - 0.05, mat));
    const shinSkin = new THREE.Mesh(new THREE.CapsuleGeometry(0.034, 0.06, 4, 8), headMat);
    shinSkin.position.y = -RIG_DIMS.shin + 0.035;
    knee.add(shinSkin);
    // Foot hangs off an ankle pivot so it can plantar/dorsiflex.
    const ankle = new THREE.Group();
    ankle.position.set(0, -RIG_DIMS.shin, 0);
    knee.add(ankle);
    // Bare foot: heel ball plus a flattened forefoot.
    const heel = new THREE.Mesh(new THREE.SphereGeometry(0.04, 10, 8), headMat);
    heel.position.set(0, -0.005, -0.005);
    ankle.add(heel);
    const foot = new THREE.Mesh(new THREE.BoxGeometry(0.085, 0.045, 0.19), headMat);
    foot.position.set(0, -0.012, 0.075);
    ankle.add(foot);
    return { hip, knee, ankle };
  }

  const armL = buildArm(-RIG_DIMS.shoulderX, armLMat);
  const armR = buildArm(RIG_DIMS.shoulderX, armRMat);
  const legL = buildLeg(-RIG_DIMS.hipX, legLMat);
  const legR = buildLeg(RIG_DIMS.hipX, legRMat);

  const breakTints: readonly THREE.Color[] = [
    baseColor.clone(),
    baseColor.clone().lerp(new THREE.Color(0xe9c878), 0.2),
    baseColor.clone().lerp(new THREE.Color(0xe9a85a), 0.4),
    baseColor.clone().lerp(new THREE.Color(0xc87a3a), 0.6),
    baseColor.clone().lerp(new THREE.Color(0x8a3a1a), 0.8),
  ];

  // Per-state colours. Picked so the player can recognise transitions at
  // a glance: REACH=cyan (moving), GRIP=yellow (engaged), PARRY=red,
  // RETRACT=dim, LOCKED=green (foot hook holding). IDLE / UNLOCKED / RETRACT
  // resolve to each limb's own gi colour (arms = jacket, legs = pants), so a
  // settled limb shows its gi rather than a single shared base.
  const stateColors: Readonly<Record<string, THREE.Color>> = Object.freeze({
    REACHING:  new THREE.Color(0x6fd0ff),
    CONTACT:   new THREE.Color(0xffffff),
    GRIPPED:   new THREE.Color(0xf2cf5c),
    PARRIED:   new THREE.Color(0xff6a4a),
    LOCKED:    new THREE.Color(0x7be0a0),
    LOCKING:   new THREE.Color(0xc8e078),
  });
  const limbMats: Readonly<Record<string, THREE.MeshStandardMaterial>> = Object.freeze({
    armL: armLMat, armR: armRMat, legL: legLMat, legR: legRMat,
  });
  // Each limb's resting gi colour, for IDLE / UNLOCKED (and dimmed RETRACT).
  const limbBase: Readonly<Record<string, THREE.Color>> = Object.freeze({
    armL: torsoColor.clone(), armR: torsoColor.clone(),
    legL: legColor.clone(), legR: legColor.clone(),
  });

  // --- Pose smoothing state ---
  const springs = new Map<string, Spring>();
  let lastPoseMs: number | null = null;

  function drive(
    key: string,
    target: number,
    dtS: number,
    tune: { freq: number; zeta: number },
  ): number {
    let s = springs.get(key);
    if (s === undefined) {
      s = { x: target, v: 0 };
      springs.set(key, s);
    }
    if (dtS <= 0) return s.x;
    return stepSpring(s, target, dtS, tune.freq, tune.zeta);
  }

  // Limb joint angles: the target may arrive as any equivalent angle (IK
  // solves return atan2 values, which flip between ±π for near-identical
  // limbs). Chase the equivalent nearest to where the spring already is, so
  // a flip in the numbers never becomes a full swing of the limb.
  function driveAngle(
    key: string,
    target: number,
    dtS: number,
    tune: { freq: number; zeta: number },
  ): number {
    const cur = springs.get(key);
    if (cur === undefined) return drive(key, target, dtS, tune);
    const turns = Math.round((cur.x - target) / (2 * Math.PI));
    return drive(key, target + turns * 2 * Math.PI, dtS, tune);
  }

  // High-frequency strain jitter, added after smoothing (a 5 Hz spring
  // would swallow a 13 Hz tremor). `phase` decorrelates limbs.
  function jitter(nowMs: number, amp: number, phase: number): number {
    if (amp <= 0) return 0;
    return Math.sin((nowMs / 1000) * 2 * Math.PI * 13 + phase) * amp * 0.06;
  }

  function applyArm(
    prefix: string,
    joints: ArmJoints,
    pose: ArmPose,
    sideSign: number,
    dtS: number,
    nowMs: number,
    phase: number,
  ): void {
    const tre = jitter(nowMs, pose.tremor, phase);
    joints.shoulder.rotation.x = driveAngle(`${prefix}.sp`, pose.shoulderPitch, dtS, TUNE.arm) + tre;
    joints.shoulder.rotation.z = driveAngle(`${prefix}.sr`, pose.shoulderRoll, dtS, TUNE.arm) * sideSign;
    joints.shoulder.rotation.y = driveAngle(`${prefix}.sy`, pose.shoulderYaw, dtS, TUNE.arm) * sideSign;
    joints.elbow.rotation.x = -(drive(`${prefix}.eb`, pose.elbowBend, dtS, TUNE.arm) + tre * 1.5);
    // Hand open/close: grip 0 splays the hand flat & wide, grip 1 clenches
    // it into a compact fist. Smoothed so the squeeze reads continuously.
    const g = drive(`${prefix}.gr`, pose.grip ?? 0.25, dtS, TUNE.arm);
    joints.hand.scale.set(1.55 - g * 0.75, 0.62 + g * 0.33, 1.42 - g * 0.62);
  }

  function applyLeg(
    prefix: string,
    joints: LegJoints,
    pose: LegPose,
    sideSign: number,
    dtS: number,
  ): void {
    joints.hip.rotation.x = driveAngle(`${prefix}.hp`, pose.hipPitch, dtS, TUNE.leg);
    joints.hip.rotation.y = driveAngle(`${prefix}.hy`, pose.hipYaw, dtS, TUNE.leg) * sideSign;
    joints.hip.rotation.z = driveAngle(`${prefix}.hr`, pose.hipRoll, dtS, TUNE.leg) * sideSign;
    joints.knee.rotation.x = drive(`${prefix}.kb`, pose.kneeBend, dtS, TUNE.leg);
    // Ankle: + plantarflexes (toes/foot swing back, hooking), − dorsiflexes.
    joints.ankle.rotation.x = drive(`${prefix}.ak`, pose.ankle ?? 0, dtS, TUNE.leg);
  }

  // Kick velocity into a spring channel (no-op until the channel exists,
  // i.e. before the first applyPose).
  function kick(key: string, dv: number): void {
    const sp = springs.get(key);
    if (sp !== undefined) sp.v += dv;
  }

  return {
    root,
    body: torsoMesh,
    shakeGroup,
    impulse(kind: ImpulseKind) {
      switch (kind) {
        case "ARM_L_FLUNG":
          kick("aL.sr", 9);
          kick("aL.sp", 3);
          kick("aL.eb", -5);
          break;
        case "ARM_R_FLUNG":
          kick("aR.sr", 9);
          kick("aR.sp", 3);
          kick("aR.eb", -5);
          break;
        case "ARM_L_RECOIL":
          kick("aL.sp", -4);
          kick("aL.eb", 6);
          break;
        case "ARM_R_RECOIL":
          kick("aR.sp", -4);
          kick("aR.eb", 6);
          break;
        case "TORSO_JERK":
          kick("to.p", 2.4);
          kick("hd.p", -1.5);
          break;
        case "TORSO_JOLT":
          kick("to.p", -1.6);
          kick("to.r", 2.0);
          break;
      }
    },
    setBreakBucket(bucket: number) {
      const idx = Math.max(0, Math.min(4, Math.floor(bucket)));
      material.color.copy(breakTints[idx]!);
    },
    setLimbState(limb, state) {
      const mat = limbMats[limb];
      if (mat === undefined) return;
      const base = limbBase[limb]!;
      if (state === "IDLE" || state === "UNLOCKED") {
        mat.color.copy(base);
        return;
      }
      if (state === "RETRACT") {
        mat.color.copy(base).multiplyScalar(0.55);
        return;
      }
      const color = stateColors[state];
      if (color !== undefined) mat.color.copy(color);
    },
    applyPose(pose: BodyPose, nowMs: number) {
      const dtS =
        lastPoseMs === null ? 0 : Math.max(0, Math.min(0.1, (nowMs - lastPoseMs) / 1000));
      lastPoseMs = nowMs;

      const flip = mirrorXZ ? -1 : 1;
      pelvis.position.x = flip * drive("pv.x", pose.pelvisX, dtS, TUNE.pelvis);
      pelvis.position.y = drive("pv.y", pose.pelvisY, dtS, TUNE.pelvis);
      pelvis.position.z = flip * drive("pv.z", pose.pelvisZ, dtS, TUNE.pelvis);
      pelvis.rotation.x = drive("pv.p", pose.pelvisPitch, dtS, TUNE.pelvis);
      pelvis.rotation.y = drive("pv.yw", pose.pelvisYaw, dtS, TUNE.pelvis);
      pelvis.rotation.z = drive("pv.r", pose.pelvisRoll, dtS, TUNE.pelvis);

      const strain = jitter(nowMs, pose.torsoTremor, 1.7);
      torsoGroup.rotation.x = drive("to.p", pose.torsoPitch, dtS, TUNE.torso) + strain;
      torsoGroup.rotation.y = drive("to.y", pose.torsoYaw, dtS, TUNE.torso);
      torsoGroup.rotation.z = drive("to.r", pose.torsoRoll, dtS, TUNE.torso) + strain * 0.7;
      headGroup.rotation.x = drive("hd.p", pose.headPitch, dtS, TUNE.torso);
      headGroup.rotation.y = drive("hd.y", pose.headYaw, dtS, TUNE.torso);

      // Breathing: chest expands and the shoulders rise with it; raw
      // oscillator, already smooth.
      const b = pose.breath * 0.5 + 0.5;
      // Chest is broad and shallow (1.2 × 0.86) — breathing swells it.
      torsoMesh.scale.set(1.2 * (1 + b * 0.04), 1, 0.86 * (1 + b * 0.06));
      armL.shoulder.position.y = RIG_DIMS.shoulderY + b * 0.012;
      armR.shoulder.position.y = RIG_DIMS.shoulderY + b * 0.012;

      applyArm("aL", armL, pose.armL, -1, dtS, nowMs, 0.0);
      applyArm("aR", armR, pose.armR, 1, dtS, nowMs, 2.4);
      applyLeg("lL", legL, pose.legL, -1, dtS);
      applyLeg("lR", legR, pose.legR, 1, dtS);
    },
  };
}
