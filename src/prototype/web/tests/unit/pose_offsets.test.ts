import { describe, expect, it } from "vitest";
import { applyPoseOffsets, OFFSET_FIELDS, sanitizeOffsets } from "../../src/lab/pose_offsets.js";
import { computeLabPoses, LAB_SCENES } from "../../src/lab/scenes.js";

function flat(v: unknown, out: number[] = []): number[] {
  if (typeof v === "number") out.push(v);
  else if (v !== null && typeof v === "object") for (const x of Object.values(v)) flat(x, out);
  return out;
}

describe("pose offsets", () => {
  it("leaves the pose untouched with no offsets", () => {
    const pose = computeLabPoses(LAB_SCENES[0]!, 500).bottom;
    expect(applyPoseOffsets(pose, {})).toEqual(pose);
  });

  it("adds each offset to its own joint only", () => {
    const pose = computeLabPoses(LAB_SCENES[0]!, 500).top;
    const out = applyPoseOffsets(pose, { pelvisY: 0.1, "armL.elbowBend": 0.3, "legR.ankle": -0.2 });
    expect(out.pelvisY).toBeCloseTo(pose.pelvisY + 0.1);
    expect(out.armL.elbowBend).toBeCloseTo(pose.armL.elbowBend + 0.3);
    expect(out.legR.ankle).toBeCloseTo((pose.legR.ankle ?? 0) - 0.2);
    expect(out.armR).toEqual(pose.armR);
    expect(out.legL).toEqual(pose.legL);
  });

  it("never folds a joint backwards", () => {
    const pose = computeLabPoses(LAB_SCENES[0]!, 0).top;
    const out = applyPoseOffsets(pose, { "armL.elbowBend": -4, "legL.kneeBend": -4 });
    expect(out.armL.elbowBend).toBe(0);
    expect(out.legL.kneeBend).toBe(0);
  });

  it("sanitises stored offsets", () => {
    expect(sanitizeOffsets({ pelvisY: 0.2, bogus: 1, torsoYaw: "x", headYaw: Infinity, pelvisX: 0 }))
      .toEqual({ pelvisY: 0.2 });
    expect(sanitizeOffsets(null)).toEqual({});
  });

  it("has unique field keys", () => {
    expect(new Set(OFFSET_FIELDS.map((f) => f.key)).size).toBe(OFFSET_FIELDS.length);
  });
});

describe("lab scenes", () => {
  it("have unique ids and finite poses", () => {
    expect(new Set(LAB_SCENES.map((s) => s.id)).size).toBe(LAB_SCENES.length);
    for (const scene of LAB_SCENES) {
      for (const t of [0, 400, 1500]) {
        const p = computeLabPoses(scene, t);
        for (const n of [...flat(p.bottom), ...flat(p.top)]) expect(Number.isFinite(n)).toBe(true);
      }
    }
  });
});
