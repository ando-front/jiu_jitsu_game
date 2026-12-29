// PURE — opponent AI intent generator per docs/design/opponent_ai_v1.md.
// No DOM / no rAF; same GameState + same role always produces the same Intent.
//
// Stage 1 scope: rule-based priority table. The AI observes GameState
// directly and returns one of Intent (if playing as Bottom) or
// DefenseIntent (if playing as Top). No Layer A input emulation.

import { ButtonBit } from "../input/types.js";
import type { GripZone, Intent } from "../input/intent.js";
import type { DefenseIntent } from "../input/intent_defense.js";
import {
  ZERO_DEFENSE_INTENT,
} from "../input/intent_defense.js";
import type { GameState } from "../state/game_state.js";
import type { Technique } from "../state/judgment_window.js";
import type { CounterTechnique } from "../state/counter_window.js";

// Empty attacker intent placeholder.
const NEUTRAL_INTENT: Intent = Object.freeze({
  hip: { hip_angle_target: 0, hip_push: 0, hip_lateral: 0 },
  grip: { l_hand_target: null, l_grip_strength: 0, r_hand_target: null, r_grip_strength: 0 },
  discrete: [],
});

export type AIOutput =
  | {
      role: "Bottom";
      intent: Intent;
      // Populated when the attacker judgment window is OPEN — the AI's
      // commit decision that stepSimulation consumes directly, bypassing
      // Layer D (which reads raw InputFrame and therefore can't see
      // intent-level AI decisions).
      confirmedTechnique: Technique | null;
    }
  | {
      role: "Top";
      defense: DefenseIntent;
      // Symmetric to confirmedTechnique — the AI's counter commit that
      // stepSimulation consumes directly, bypassing Layer D_defense.
      confirmedCounter: CounterTechnique | null;
    };

// -- Reaction delay (opponent_ai_v1 §4b) --------------------------------------
// The AI stays a pure function of GameState: the pause before an action is
// derived from the time the relevant state was entered, so it varies from
// exchange to exchange but replays identically.
export function thinkDelay(seedMs: number, salt: number, minMs: number, maxMs: number): number {
  const s = ((Math.abs(Math.trunc(seedMs)) % 100000) * 7919 + salt * 104729) % (maxMs - minMs);
  return minMs + s;
}

// §4.12: how good this AI is (0 = white belt … 1 = black belt; 0.5 = the tuned
// default). Set at the top of opponentIntent for the call in progress.
let SKILL = 0.5;
function delayFactor(): number {
  return SKILL <= 0.5 ? 1.6 - 1.2 * SKILL : 1.0 - 0.6 * (SKILL - 0.5);
}
function scaled(ms: number): number {
  return Math.trunc(ms * delayFactor());
}
// Noticing a cut scales by a quarter of that: at the full factor a white belt
// would lose every grip (the cut resolves at 1500 ms) and never attack at all.
function scaledMild(ms: number): number {
  return Math.trunc(ms * (1 + (delayFactor() - 1) * 0.25));
}
const readChance = () => 2 + Math.floor(6 * SKILL + 0.5);      // counter reads, out of 10
const misreadChance = () => 5 - Math.floor(4 * SKILL + 0.5);   // push misreads, out of 10
const squareChance = () => 3 + Math.floor(6 * SKILL + 0.5);    // hip turns answered, out of 10

function waited(g: GameState, seedMs: number, salt: number, minMs: number, maxMs: number): boolean {
  if (!Number.isFinite(seedMs)) return true; // entry time unknown (sentinel) → no pause
  return g.nowMs - seedMs >= scaled(thinkDelay(seedMs, salt, minMs, maxMs));
}

const RECOVERY_CYCLE_MS = 3000;
const RECOVERY_ON_MS = 1800;

// §4.3: the defender goes for each grip once, a moment after it lands. A cut
// that fails is not repeated on the same grip (no cut spam).
function cutChance(g: GameState, enteredMs: number): boolean {
  if (!Number.isFinite(enteredMs)) return true; // entry time unknown (sentinel)
  const since = g.nowMs - enteredMs;
  const d = scaled(thinkDelay(enteredMs, 9, 400, 1100));
  // A second go once the first cut has run its 1.5 s.
  return (since >= d && since < d + 250) || (since >= d + 1700 && since < d + 1950);
}

// How hard the AI attacker squeezes: strong when fresh, weaker as stamina
// drains, so a tired grip (< 0.5) can be cut (state_machines §4.2).
export function aiGripStrength(stamina: number): number {
  return 0.35 + 0.5 * Math.max(0, Math.min(1, stamina));
}
function aiGrip(g: GameState): number {
  return aiGripStrength(g.bottom.stamina);
}

// §4.11d: a hand the defender is cutting stays loose until the AI notices and
// re-squeezes. Noticing later than the cut's 1500 ms resolve loses the grip.
const CUT_LOOSE_GRIP = 0.45;
function aiGripHand(g: GameState, side: "L" | "R"): number {
  const base = aiGrip(g);
  for (const slot of [g.cutAttempts.left, g.cutAttempts.right]) {
    if (slot.kind === "IN_PROGRESS" && slot.targetAttackerSide === side &&
        g.nowMs - slot.startedMs < scaledMild(thinkDelay(slot.startedMs, 8, 900, 1750))) {
      return Math.min(base, CUT_LOOSE_GRIP);
    }
  }
  return base;
}

// §4.11c: what the bottom AI is building towards, read off its grips.
function bottomPlan(g: GameState): Technique {
  const l = g.bottom.leftHand.target;
  if (l === "BELT") return "HIP_BUMP";
  if (l === "COLLAR_L" || l === "COLLAR_R") return "CROSS_COLLAR";
  // §4.11c v1.3: off the sleeve there are three attacks; the pick holds as long as the grip does.
  const since = g.bottom.leftHand.stateEnteredMs;
  if ((l === "SLEEVE_L" || l === "SLEEVE_R") && g.bottom.leftHand.state === "GRIPPED" && Number.isFinite(since)) {
    // (÷ 7: the grip time trails the reach time that picked the zone, so the raw digits repeat.)
    const pick = thinkDelay(Math.trunc(since / 7), 17, 0, 10);
    return pick < 5 ? "SCISSOR_SWEEP" : pick < 8 ? "TRIANGLE" : "OMOPLATA";
  }
  return "SCISSOR_SWEEP";
}
function firstGripZone(g: GameState): GripZone {
  const pick = thinkDelay(g.nowMs, 7, 0, 10);
  return pick < 4 ? "SLEEVE_R" : pick < 7 ? "COLLAR_L" : "BELT";
}
function pickTechnique(g: GameState): Technique {
  const plan = bottomPlan(g);
  return g.judgmentWindow.candidates.includes(plan) ? plan : g.judgmentWindow.candidates[0]!;
}

function techniqueCommitReady(g: GameState): boolean {
  if (g.judgmentWindow.state !== "OPEN" || g.judgmentWindow.candidates.length === 0) return false;
  // The triangle is opened by the attacker's own move (the foot), so it is ready for it.
  if (bottomPlan(g) === "TRIANGLE" && g.judgmentWindow.candidates.includes("TRIANGLE")) {
    return waited(g, g.judgmentWindow.stateEnteredMs, 4, 150, 450);
  }
  // The scissor sweep is the plan it set up for: it goes a little sooner.
  if (bottomPlan(g) === "SCISSOR_SWEEP" && g.judgmentWindow.candidates.includes("SCISSOR_SWEEP")) {
    return waited(g, g.judgmentWindow.stateEnteredMs, 4, 250, 700);
  }
  return waited(g, g.judgmentWindow.stateEnteredMs, 4, 350, 900);
}

function counterCommitReady(g: GameState): boolean {
  return g.counterWindow.state === "OPEN" && g.counterWindow.candidates.length > 0 &&
    (readTheAttack(g)
      ? waited(g, g.counterWindow.stateEnteredMs, 5, 80, 350)
      : waited(g, g.counterWindow.stateEnteredMs, 5, 150, 700));
}

// opponent_ai §4.1b: a grip that sat there for 0.8 s before the window opened
// told the top what was coming — it is ready, and counters sooner.
function readTheAttack(g: GameState): boolean {
  const seen = (h: GameState["bottom"]["leftHand"]) =>
    h.state === "GRIPPED" && g.counterWindow.stateEnteredMs - h.stateEnteredMs >= 800;
  // Even a telegraphed attack is read only half the time.
  if (thinkDelay(g.counterWindow.stateEnteredMs, 14, 0, 10) >= readChance()) return false;
  return seen(g.bottom.leftHand) || seen(g.bottom.rightHand);
}

// Main entry.
export function opponentIntent(game: GameState, role: "Bottom" | "Top", skill = 0.5): AIOutput {
  SKILL = Math.max(0, Math.min(1, skill));
  if (role === "Top") {
    const counterCommit = counterCommitReady(game) ? game.counterWindow.candidates[0]! : null;
    return { role: "Top", defense: guarded(game, topDecide(game)), confirmedCounter: counterCommit };
  }
  const techniqueCommit = techniqueCommitReady(game) ? pickTechnique(game) : null;
  return { role: "Bottom", intent: bottomDecide(game), confirmedTechnique: techniqueCommit };
}

// protocol_layer_v1 §3: with a grip on it, the top bases out (weight forward,
// no posturing up) under whatever else it is doing, so a break has to be worked
// for and each step leaves time for an answer.
export const GUARDED_BASE_WEIGHT = 0.5;
function guarded(g: GameState, d0: DefenseIntent): DefenseIntent {
  const d = squaredUp(g, d0);
  const gripped = g.bottom.leftHand.state === "GRIPPED" || g.bottom.rightHand.state === "GRIPPED";
  if (gripped && g.guard === "CLOSED" && d.hip.weight_forward === 0 && g.top.stamina >= 0.2) {
    return Object.freeze({ ...d, hip: { weight_forward: GUARDED_BASE_WEIGHT, weight_lateral: d.hip.weight_lateral } });
  }
  return d;
}

// §4.11c v1.3: with a foot off and a sleeve held, the top squares up against the
// hip turn (the omoplata needs the lateral break on the sleeve side) — but misses
// it in 4 of every 10 three-second slots.
function squaredUp(g: GameState, d: DefenseIntent): DefenseIntent {
  const footOff = g.bottom.leftFoot.state === "UNLOCKED" || g.bottom.rightFoot.state === "UNLOCKED";
  const isSleeve = (h: GameState["bottom"]["leftHand"]) =>
    h.state === "GRIPPED" && (h.target === "SLEEVE_L" || h.target === "SLEEVE_R");
  const side = isSleeve(g.bottom.leftHand) ? -1 : isSleeve(g.bottom.rightHand) ? 1 : 0;
  if (!footOff || side === 0 || g.guard !== "CLOSED" || d.hip.weight_lateral !== 0) return d;
  if (g.top.postureBreak.x * side < -0.1) return d;                 // already on the far side
  if (thinkDelay(Math.trunc(Math.trunc(g.nowMs) / RECOVERY_CYCLE_MS), 18, 0, 10) >= squareChance()) return d;
  return Object.freeze({ ...d, hip: { weight_forward: d.hip.weight_forward, weight_lateral: side } });
}

// -- TOP side (defender) -----------------------------------------------------

function topDecide(g: GameState): DefenseIntent {
  // Priority 1: counter window is OPEN → commit the first candidate.
  if (counterCommitReady(g)) {
    return counterCommitIntent(g.counterWindow.candidates[0]!, g.attackerSweepLateralSign);
  }
  // Priority 2: attacker TRIANGLE is lit in judgment window → feed stack now
  // so the pattern accumulates before commit window.
  if (
    g.judgmentWindow.state === "OPEN" &&
    g.judgmentWindow.candidates.includes("TRIANGLE") &&
    waited(g, g.judgmentWindow.stateEnteredMs, 5, 150, 700)
  ) {
    return counterCommitIntent("TRIANGLE_EARLY_STACK", 0);
  }
  // Priority 3: recover from sagittal break.
  // The top cannot fight for posture without a break: it works in bursts
  // (1.8 s on, 1.2 s off), which is when a deeper break can be built.
  if (g.top.postureBreak.y >= 0.5 && Math.trunc(g.nowMs) % RECOVERY_CYCLE_MS < RECOVERY_ON_MS) {
    // protocol_layer_v1 §3: posturing up into a push hands over the hip bump.
    // Read the push and base out instead — but misread it 3 bursts in 10.
    const burst = Math.trunc(Math.trunc(g.nowMs) / RECOVERY_CYCLE_MS);
    const misread = thinkDelay(burst, 13, 0, 10) < misreadChance();
    if (g.sustained.hipPushMs >= 200 && !misread) {
      return Object.freeze({
        hip: { weight_forward: 0.6, weight_lateral: 0 },
        base: ZERO_DEFENSE_INTENT.base,
        discrete: [],
      });
    }
    return Object.freeze({
      hip: { weight_forward: 1, weight_lateral: 0 },
      base: ZERO_DEFENSE_INTENT.base,
      discrete: [{ kind: "RECOVERY_HOLD" }],
    });
  }
  // Priority 3b (§4.5b): a foot has come unhooked → pin a bicep and a knee and
  // commit to the pass. The base is held for the whole 5 s window.
  const footUnlocked =
    g.bottom.leftFoot.state === "UNLOCKED" || g.bottom.rightFoot.state === "UNLOCKED";
  // It takes a moment to see the foot come off (§4.11c v1.3).
  const offFootMs = g.bottom.leftFoot.state === "UNLOCKED"
    ? g.bottom.leftFoot.stateEnteredMs : g.bottom.rightFoot.stateEnteredMs;
  if (g.guard === "CLOSED" && g.top.stamina >= 0.2 &&
      (g.passAttempt.kind === "IN_PROGRESS" || (footUnlocked && waited(g, offFootMs, 16, 400, 1000)))) {
    return Object.freeze({
      hip: { weight_forward: 0, weight_lateral: 0 },
      base: {
        l_hand_target: "BICEP_L",
        l_base_pressure: 0.7,
        r_hand_target: "KNEE_R",
        r_base_pressure: 0.7,
      } as DefenseIntent["base"],
      discrete: g.passAttempt.kind === "IDLE"
        ? [{ kind: "PASS_COMMIT", rs: { x: 0, y: -1 } }]
        : [],
    });
  }
  // Priority 4: attacker has a GRIPPED hand and defender cut slot is free.
  const cutIdleLeft = g.cutAttempts.left.kind === "IDLE";
  const cutIdleRight = g.cutAttempts.right.kind === "IDLE";
  const targetHand = pickAttackerGripped(g);
  if (targetHand !== null && cutIdleLeft && cutIdleRight) {
    const defenderSide = cutIdleLeft ? "L" : "R";
    return Object.freeze({
      hip: { weight_forward: 0, weight_lateral: 0 },
      base: ZERO_DEFENSE_INTENT.base,
      discrete: [{ kind: "CUT_ATTEMPT", side: defenderSide, rs: targetHand.rs }],
    });
  }
  // Priority 5: arm_extracted → apply bicep base on that side.
  if ((g.top.armExtractedLeft || g.top.armExtractedRight) &&
      waited(g, g.top.armExtractedLeft ? g.topArmExtracted.leftSetAtMs : g.topArmExtracted.rightSetAtMs, 15, 600, 1400)) {
    const side = g.top.armExtractedLeft ? "BICEP_L" : "BICEP_R";
    return Object.freeze({
      hip: { weight_forward: 0, weight_lateral: 0 },
      base: {
        l_hand_target: side,
        l_base_pressure: 0.8,
        r_hand_target: null,
        r_grip_strength: 0, // ignored by type; TopBaseIntent uses r_base_pressure
        r_base_pressure: 0,
      } as DefenseIntent["base"],
      discrete: [],
    });
  }
  // Priority 6: pass-preparation base setup.
  const bottomGripsCount =
    (g.bottom.leftHand.state === "GRIPPED" ? 1 : 0) +
    (g.bottom.rightHand.state === "GRIPPED" ? 1 : 0);
  const bothFeetLocked =
    g.bottom.leftFoot.state === "LOCKED" && g.bottom.rightFoot.state === "LOCKED";
  if (bothFeetLocked && bottomGripsCount < 2 && g.top.stamina >= 0.5) {
    return Object.freeze({
      hip: { weight_forward: 0, weight_lateral: 0 },
      base: {
        l_hand_target: "BICEP_L",
        l_base_pressure: 0.7,
        r_hand_target: "KNEE_R",
        r_base_pressure: 0.7,
      },
      discrete: [],
    });
  }
  // Priority 7: breathe below threshold.
  if (g.top.stamina < 0.3) {
    return Object.freeze({
      hip: { weight_forward: 0, weight_lateral: 0 },
      base: ZERO_DEFENSE_INTENT.base,
      discrete: [{ kind: "BREATH_START" }],
    });
  }
  // Priority 8: idle.
  return ZERO_DEFENSE_INTENT;
}

function counterCommitIntent(
  counter: CounterTechnique,
  attackerSweepSign: number,
): DefenseIntent {
  if (counter === "SCISSOR_COUNTER") {
    // LS opposite to sweep direction at full magnitude.
    const sign = attackerSweepSign >= 0 ? -1 : 1;
    // Represent as a hip intent on the defender side: LS.x lives in the
    // InputFrame, not the intent. Stage 1 workaround: we also emit the
    // hip weight_lateral as the AI's direct proxy so that downstream
    // consumers that read RS get the sign right. The actual Layer D
    // resolution runs off the raw InputFrame; since the AI bypasses the
    // input layer, we cannot (easily) fire SCISSOR_COUNTER via Layer D
    // from pure DefenseIntent. Tests therefore exercise the AI's
    // *decision* but commit-resolution testing stays the responsibility
    // of Layer D_defense's unit tests.
    return Object.freeze({
      hip: { weight_forward: 0, weight_lateral: sign },
      base: ZERO_DEFENSE_INTENT.base,
      discrete: [],
    });
  }
  // TRIANGLE_EARLY_STACK: LS up + BTN_BASE hold. Same workaround applies.
  return Object.freeze({
    hip: { weight_forward: 1, weight_lateral: 0 },
    base: ZERO_DEFENSE_INTENT.base,
    discrete: [{ kind: "RECOVERY_HOLD" }],
  });
}

function pickAttackerGripped(g: GameState): { rs: { x: number; y: number } } | null {
  const l = g.bottom.leftHand;
  if (l.state === "GRIPPED" && l.target !== null && cutChance(g, l.stateEnteredMs)) {
    return { rs: zoneDirection(l.target) };
  }
  const r = g.bottom.rightHand;
  if (r.state === "GRIPPED" && r.target !== null && cutChance(g, r.stateEnteredMs)) {
    return { rs: zoneDirection(r.target) };
  }
  return null;
}

// Mirror of GRIP_ZONE_DIRECTIONS for the defender's RS aim. The defender
// sees the attacker's zones from the opposite perspective; for Stage 1
// we approximate by reusing the same vectors — the cut-attempt target
// picker only cares about the attacker-hand side anyway.
function zoneDirection(zone: string): { x: number; y: number } {
  switch (zone) {
    case "SLEEVE_L": return { x: -0.7, y: -0.7 };
    case "SLEEVE_R": return { x:  0.7, y: -0.7 };
    case "COLLAR_L": return { x: -0.7, y:  0.7 };
    case "COLLAR_R": return { x:  0.7, y:  0.7 };
    case "WRIST_L":  return { x: -1,   y:  0 };
    case "WRIST_R":  return { x:  1,   y:  0 };
    case "BELT":     return { x:  0,   y: -1 };
    case "POSTURE_BREAK": return { x: 0, y: 1 };
    default: return { x: 0, y: 0 };
  }
}

// -- BOTTOM side (attacker) --------------------------------------------------

function bottomDecide(g: GameState): Intent {
  // Priority 1: judgment window OPEN → commit first candidate.
  if (techniqueCommitReady(g)) {
    return techniqueCommitIntent(pickTechnique(g));
  }
  const lState = g.bottom.leftHand.state;
  const rState = g.bottom.rightHand.state;
  const bottomGripsCount =
    (lState === "GRIPPED" ? 1 : 0) + (rState === "GRIPPED" ? 1 : 0);

  // Priority 2: no grips yet and stamina OK → reach for SLEEVE_R with L.
  if (bottomGripsCount === 0 && g.bottom.stamina >= 0.5 && lState === "IDLE" &&
      waited(g, g.bottom.leftHand.stateEnteredMs, 1, 700, 1300)) {
    return Object.freeze({
      hip: { hip_angle_target: 0, hip_push: 0, hip_lateral: 0 },
      grip: {
        l_hand_target: firstGripZone(g),
        l_grip_strength: aiGripHand(g, "L"),
        r_hand_target: null,
        r_grip_strength: 0,
      },
      discrete: [],
    });
  }

  // Priority 3: one hand GRIPPED on a non-COLLAR → reach COLLAR with other.
  // Pick the mirrored collar side: attacker's L gripping SLEEVE_R → free
  // right hand reaches COLLAR_L (cross-face). Mirror for R.
  // Counted from whichever is later: the first grip landing, or the free hand
  // coming back (after a cut / counter stripped it) — no instant re-grip.
  const firstGripMs = Math.max(g.bottom.leftHand.stateEnteredMs, g.bottom.rightHand.stateEnteredMs);
  if (bottomGripsCount === 1 && waited(g, firstGripMs, 2, 600, 1200)) {
    const useLeft = lState !== "GRIPPED";
    const collarZone = useLeft ? "COLLAR_L" : "COLLAR_R" as const;
    return Object.freeze({
      hip: { hip_angle_target: 0, hip_push: 0, hip_lateral: 0 },
      grip: useLeft
        ? {
            l_hand_target: collarZone,
            l_grip_strength: aiGripHand(g, "L"),
            r_hand_target: g.bottom.rightHand.target,
            r_grip_strength: g.bottom.rightHand.state === "GRIPPED" ? aiGripHand(g, "R") : 0,
          }
        : {
            l_hand_target: g.bottom.leftHand.target,
            l_grip_strength: g.bottom.leftHand.state === "GRIPPED" ? aiGripHand(g, "L") : 0,
            r_hand_target: collarZone,
            r_grip_strength: aiGripHand(g, "R"),
          },
      discrete: [],
    });
  }

  // Priority 4: both GRIPPED and break < 0.4 → push hip forward to build break.
  const breakMag = Math.hypot(g.top.postureBreak.x, g.top.postureBreak.y);
  const lastGripMs = Math.max(g.bottom.leftHand.stateEnteredMs, g.bottom.rightHand.stateEnteredMs);
  const plan = bottomPlan(g);
  const needsBreak =
    plan === "HIP_BUMP" ? true                       // keeps pushing: the bump needs a sustained push
    // Past the technique's own threshold, or the window flickers shut on the
    // edge before the commit lands.
    : plan === "CROSS_COLLAR" ? breakMag < 0.65
    : breakMag < 0.5;
  // §4.11c v1.3: the two open-guard attacks off the sleeve.
  const feetLocked = g.bottom.leftFoot.state === "LOCKED" && g.bottom.rightFoot.state === "LOCKED";
  const armOut = g.top.armExtractedLeft || g.top.armExtractedRight;
  if (bottomGripsCount === 2 && waited(g, lastGripMs, 3, 500, 1000) &&
      ((plan === "TRIANGLE" && (feetLocked || armOut)) || plan === "OMOPLATA")) {
    const openGuard = feetLocked && (plan === "OMOPLATA" || armOut);
    return Object.freeze({
      hip: plan === "TRIANGLE"
        ? { hip_angle_target: 0, hip_push: -0.6, hip_lateral: 0 }      // pull the sleeve
        : { hip_angle_target: -1.2, hip_push: 1, hip_lateral: -1 },    // turn the hips, drive forward
      grip: {
        l_hand_target: g.bottom.leftHand.target,
        l_grip_strength: aiGripHand(g, "L"),
        r_hand_target: g.bottom.rightHand.target,
        r_grip_strength: aiGripHand(g, "R"),
      },
      discrete: openGuard ? [{ kind: "FOOT_HOOK_TOGGLE", side: "L" }] : [],
    });
  }
  if (bottomGripsCount === 2 && needsBreak && plan !== "TRIANGLE" && waited(g, lastGripMs, 3, 500, 1000)) {
    return Object.freeze({
      hip: { hip_angle_target: 0, hip_push: plan === "HIP_BUMP" ? 1 : 0.6, hip_lateral: 0 },
      grip: {
        l_hand_target: g.bottom.leftHand.target,
        l_grip_strength: aiGripHand(g, "L"),
        r_hand_target: g.bottom.rightHand.target,
        r_grip_strength: aiGripHand(g, "R"),
      },
      discrete: [],
    });
  }

  // Priority 4b: a foot is off (the guard was opened for an attack that got
  // countered) → hook it back on after a moment, keeping the grips.
  const lf = g.bottom.leftFoot, rf = g.bottom.rightFoot;
  const offFoot = lf.state === "UNLOCKED" ? lf : rf.state === "UNLOCKED" ? rf : null;
  if (offFoot !== null && g.guard === "CLOSED" && waited(g, offFoot.stateEnteredMs, 6, 800, 1600)) {
    return Object.freeze({
      hip: { hip_angle_target: 0, hip_push: 0, hip_lateral: 0 },
      grip: {
        l_hand_target: g.bottom.leftHand.target,
        l_grip_strength: g.bottom.leftHand.target !== null ? aiGripHand(g, "L") : 0,
        r_hand_target: g.bottom.rightHand.target,
        r_grip_strength: g.bottom.rightHand.target !== null ? aiGripHand(g, "R") : 0,
      },
      discrete: [{ kind: "FOOT_HOOK_TOGGLE", side: offFoot.side }],
    });
  }

  // Priority 5: low stamina → breathe.
  if (g.bottom.stamina < 0.3) {
    return Object.freeze({
      hip: { hip_angle_target: 0, hip_push: 0, hip_lateral: 0 },
      grip: {
        l_hand_target: null, l_grip_strength: 0,
        r_hand_target: null, r_grip_strength: 0,
      },
      discrete: [{ kind: "BREATH_START" }],
    });
  }

  // Priority 6: idle — hold current grips. A hand that is still on its way
  // (REACHING / CONTACT) keeps squeezing too; dropping to 0 mid-reach cancels
  // the reach and the hand never arrives.
  return Object.freeze({
    hip: { hip_angle_target: 0, hip_push: 0, hip_lateral: 0 },
    grip: {
      l_hand_target: g.bottom.leftHand.target,
      l_grip_strength: g.bottom.leftHand.target !== null ? aiGripHand(g, "L") : 0,
      r_hand_target: g.bottom.rightHand.target,
      r_grip_strength: g.bottom.rightHand.target !== null ? aiGripHand(g, "R") : 0,
    },
    discrete: [],
  });
}

function techniqueCommitIntent(technique: Technique): Intent {
  // Match the patterns Layer D will resolve. Emitted as both hip and
  // grip fields + a button hint; Layer D ultimately reads the raw
  // InputFrame, so the AI's best-effort is to leave an Intent that
  // downstream layers interpret reasonably.
  switch (technique) {
    case "SCISSOR_SWEEP":
      return Object.freeze({
        hip: { hip_angle_target: 0, hip_push: 0, hip_lateral: 1 },
        grip: NEUTRAL_INTENT.grip,
        discrete: [{ kind: "FOOT_HOOK_TOGGLE", side: "L" }],
      });
    case "FLOWER_SWEEP":
      return Object.freeze({
        hip: { hip_angle_target: 0, hip_push: 1, hip_lateral: 0 },
        grip: NEUTRAL_INTENT.grip,
        discrete: [{ kind: "FOOT_HOOK_TOGGLE", side: "R" }],
      });
    case "TRIANGLE":
      return Object.freeze({
        hip: { hip_angle_target: 0, hip_push: 0, hip_lateral: 0 },
        grip: NEUTRAL_INTENT.grip,
        discrete: [{ kind: "BASE_HOLD" }],
      });
    case "OMOPLATA":
      return Object.freeze({
        hip: { hip_angle_target: 0, hip_push: 0, hip_lateral: 0 },
        grip: NEUTRAL_INTENT.grip,
        discrete: [{ kind: "FOOT_HOOK_TOGGLE", side: "L" }],
      });
    default:
      return NEUTRAL_INTENT;
  }
}

// A reference to ButtonBit keeps the import live for future uses.
void ButtonBit;
