import { describe, expect, it } from "vitest";
import { computeBodyFrames, BOTTOM_PLACEMENT, TOP_PLACEMENT } from "../../src/scene/pose.js";
import { sampleSequence, sequenceDurationMs, SEQUENCES, stepStartMs } from "../../src/scene/sequences.js";

function flat(v: unknown, out: number[] = []): number[] {
  if (typeof v === "number") out.push(v);
  else if (v !== null && typeof v === "object") for (const x of Object.values(v)) flat(x, out);
  return out;
}

describe("technique sequences", () => {
  it("have unique ids, at least four steps and a caption on every step", () => {
    expect(new Set(SEQUENCES.map((s) => s.id)).size).toBe(SEQUENCES.length);
    for (const seq of SEQUENCES) {
      expect(seq.steps.length).toBeGreaterThanOrEqual(4);
      for (const st of seq.steps) expect(st.caption.length).toBeGreaterThan(5);
    }
  });

  it("stay finite and above the mat from the first frame to the last", () => {
    for (const seq of SEQUENCES) {
      const total = sequenceDurationMs(seq);
      for (let t = 0; t <= total + 500; t += 120) {
        const { poses } = sampleSequence(seq, t, t);
        for (const n of [...flat(poses.bottom), ...flat(poses.top)]) expect(Number.isFinite(n)).toBe(true);
        for (const fr of [computeBodyFrames(poses.bottom, BOTTOM_PLACEMENT), computeBodyFrames(poses.top, TOP_PLACEMENT)]) {
          for (const p of [fr.pelvisPos, fr.headPos, fr.shoulderL, fr.shoulderR, fr.kneeL, fr.kneeR]) {
            expect(p[1], `${seq.id} @${t}ms`).toBeGreaterThan(-0.03);
          }
        }
      }
    }
  });

  it("walk the steps in order and end on the last one", () => {
    for (const seq of SEQUENCES) {
      let last = 0;
      const total = sequenceDurationMs(seq);
      for (let t = 0; t <= total + 1000; t += 50) {
        const i = sampleSequence(seq, t, t).stepIndex;
        expect(i).toBeGreaterThanOrEqual(last);
        last = i;
      }
      expect(last).toBe(seq.steps.length - 1);
    }
  });

  it("seeking to a step lands on that step, settled", () => {
    for (const seq of SEQUENCES) {
      seq.steps.forEach((_, i) => {
        const s = sampleSequence(seq, stepStartMs(seq, i), 0);
        expect(s.stepIndex).toBe(i);
        expect(s.moving).toBe(false);
      });
    }
  });
});
