// PLATFORM — Pose Lab. A review page for the procedural poses: pick a
// scripted scene, orbit the two rigs, nudge joints, and save a verdict +
// comment + joint offsets per scene. Feedback goes to the hosting page's
// document store when one is available (so it can be read back and folded
// into pose.ts) and always to this browser as a draft.

import * as THREE from "three";
import { OrbitControls } from "three/examples/jsm/controls/OrbitControls.js";
import { buildBlockman, type BlockmanRig } from "../scene/blockman.js";
import { applyPoseOffsets, OFFSET_FIELDS, OFFSET_GROUPS, sanitizeOffsets, type OffsetField } from "./pose_offsets.js";
import { computeLabPoses, LAB_SCENES, sceneById } from "./scenes.js";
import { sampleSequence, sequenceById, sequenceDurationMs, SEQUENCES, stepStartMs } from "../scene/sequences.js";

type Role = "bottom" | "top";
type Verdict = "" | "ok" | "fix";
type Entry = { verdict: Verdict; comment: string; bottom: Record<string, number>; top: Record<string, number>; savedAt: string;
  // Set from outside once this scene's feedback has been folded into pose.ts.
  applied: string };
type Mode = "seq" | "pose";
type LabState = { mode: Mode; seqId: string; sceneId: string; role: Role; entries: Record<string, Entry> };
// Feedback keys: a scene's own id, or `seq_<id>` for a technique sequence.
const seqKey = (id: string): string => `seq_${id}`;
const FEEDBACK_KEYS: ReadonlySet<string> = new Set([...LAB_SCENES.map((s) => s.id), ...SEQUENCES.map((s) => seqKey(s.id))]);

type DocSnap = { id: string; exists: boolean; data(): Record<string, unknown> | undefined; metadata: { fromCache: boolean } };
type Db = {
  doc(path: string): { set(data: Record<string, unknown>): Promise<void> };
  collection(path: string): {
    onSnapshot(next: (s: { docs: DocSnap[]; metadata: { fromCache: boolean } }) => void, error?: (e: unknown) => void): () => void;
  };
};
type ClaudeRuntime = {
  use?(name: string): Promise<unknown>;
  hot?: { snapshot(fn: () => unknown): void; ready?(fn: (d: unknown) => void): void; data?: unknown };
};
const claude = (window as unknown as { claude?: ClaudeRuntime }).claude;

const DRAFT_KEY = "bjj-pose-lab-v1";
const $ = <T extends HTMLElement>(id: string): T => document.getElementById(id) as T;

function emptyEntry(): Entry {
  return { verdict: "", comment: "", bottom: {}, top: {}, savedAt: "", applied: "" };
}

function parseEntry(raw: unknown): Entry {
  const r = (raw ?? {}) as Record<string, unknown>;
  const verdict = r["verdict"] === "ok" || r["verdict"] === "fix" ? r["verdict"] : "";
  return {
    verdict,
    comment: typeof r["comment"] === "string" ? r["comment"].slice(0, 4000) : "",
    bottom: sanitizeOffsets(r["bottom"]),
    top: sanitizeOffsets(r["top"]),
    savedAt: typeof r["savedAt"] === "string" ? r["savedAt"] : "",
    applied: typeof r["applied"] === "string" ? r["applied"].slice(0, 400) : "",
  };
}

function parseState(raw: unknown): LabState {
  const r = (raw ?? {}) as Record<string, unknown>;
  const entries: Record<string, Entry> = {};
  const rawEntries = (r["entries"] ?? {}) as Record<string, unknown>;
  for (const k of FEEDBACK_KEYS) if (rawEntries[k] !== undefined) entries[k] = parseEntry(rawEntries[k]);
  return {
    mode: r["mode"] === "pose" ? "pose" : "seq",
    seqId: sequenceById(typeof r["seqId"] === "string" ? r["seqId"] : "").id,
    sceneId: sceneById(typeof r["sceneId"] === "string" ? r["sceneId"] : "").id,
    role: r["role"] === "top" ? "top" : "bottom",
    entries,
  };
}

function loadDraft(): unknown {
  try { return JSON.parse(localStorage.getItem(DRAFT_KEY) ?? "null"); } catch { return null; }
}

function start(hotData: unknown): void {
  const hot = hotData as Record<string, unknown> | null;
  const state: LabState = parseState(hot && hot["entries"] !== undefined ? hot : loadDraft());
  const dirty = new Set<string>(); // scenes edited here and not yet saved
  claude?.hot?.snapshot(() => state);

  const currentKey = (): string => (state.mode === "seq" ? seqKey(state.seqId) : state.sceneId);
  const labelFor = (key: string): string =>
    key.startsWith("seq_") ? `技の流れ：${sequenceById(key.slice(4)).label}` : sceneById(key).label;
  const entry = (): Entry => (state.entries[currentKey()] ??= emptyEntry());
  const saveDraft = (): void => {
    try { localStorage.setItem(DRAFT_KEY, JSON.stringify(state)); } catch { /* storage unavailable */ }
  };

  // ---- 3D scene -------------------------------------------------------------
  const canvas = $<HTMLCanvasElement>("view");
  const renderer = new THREE.WebGLRenderer({ canvas, antialias: true, preserveDrawingBuffer: true });
  renderer.setPixelRatio(Math.min(window.devicePixelRatio, 2));
  // Shadows are the ground cue: a body part that floats shows a detached
  // shadow, one that rests on the mat meets its own.
  renderer.shadowMap.enabled = true;
  renderer.shadowMap.type = THREE.PCFSoftShadowMap;
  const scene = new THREE.Scene();
  scene.background = new THREE.Color(0x232a30);
  scene.add(new THREE.HemisphereLight(0xcfe0ff, 0x20242a, 1.0));
  const key = new THREE.DirectionalLight(0xffffff, 1.3);
  key.position.set(0.6, 5, 0.9);
  key.castShadow = true;
  key.shadow.mapSize.set(2048, 2048);
  key.shadow.camera.left = -2.2;
  key.shadow.camera.right = 2.2;
  key.shadow.camera.top = 2.2;
  key.shadow.camera.bottom = -2.2;
  key.shadow.camera.near = 1;
  key.shadow.camera.far = 9;
  key.shadow.bias = -0.0015;
  scene.add(key);
  const fill = new THREE.DirectionalLight(0xffe2b8, 0.45);
  fill.position.set(-3, 2, -2);
  scene.add(fill);
  // Dojo floor: a dark surround, an ochre safety border, and a green tatami
  // working area ruled into 1 m panels.
  const floor = new THREE.Mesh(
    new THREE.PlaneGeometry(30, 30),
    new THREE.MeshStandardMaterial({ color: 0x2b2622, roughness: 1 }),
  );
  floor.rotation.x = -Math.PI / 2;
  floor.position.y = -0.004;
  floor.receiveShadow = true;
  scene.add(floor);
  const border = new THREE.Mesh(
    new THREE.PlaneGeometry(10, 10),
    new THREE.MeshStandardMaterial({ color: 0xc9983f, roughness: 0.95 }),
  );
  border.rotation.x = -Math.PI / 2;
  border.position.y = -0.002;
  border.receiveShadow = true;
  scene.add(border);
  const mat = new THREE.Mesh(
    new THREE.PlaneGeometry(8, 8),
    new THREE.MeshStandardMaterial({ color: 0x5f8a66, roughness: 0.95 }),
  );
  mat.rotation.x = -Math.PI / 2;
  mat.receiveShadow = true;
  scene.add(mat);
  const grid = new THREE.GridHelper(8, 8, 0x4c7354, 0x4c7354);
  grid.position.y = 0.002;
  scene.add(grid);

  const camera = new THREE.PerspectiveCamera(50, 1, 0.05, 50);
  const controls = new OrbitControls(camera, canvas);
  controls.enableDamping = true;
  controls.maxPolarAngle = Math.PI / 2 - 0.02;
  controls.minDistance = 0.8;
  controls.maxDistance = 7;
  const CAMS: Record<string, { pos: [number, number, number]; target: [number, number, number] }> = {
    game: { pos: [0.9, 1.5, 2.2], target: [0, 0.4, -0.3] },
    side: { pos: [2.9, 0.8, -0.25], target: [0, 0.4, -0.25] },
    top: { pos: [0.01, 3.6, -0.2], target: [0, 0.2, -0.25] },
    rear: { pos: [-0.8, 1.5, -2.7], target: [0, 0.4, -0.2] },
  };
  const setCam = (name: string): void => {
    const c = CAMS[name] ?? CAMS["game"]!;
    camera.position.set(...c.pos);
    controls.target.set(...c.target);
    controls.update();
    document.querySelectorAll<HTMLButtonElement>("[data-cam]").forEach((b) =>
      b.setAttribute("aria-pressed", String(b.dataset["cam"] === name)));
  };
  controls.addEventListener("start", () =>
    document.querySelectorAll("[data-cam]").forEach((b) => b.setAttribute("aria-pressed", "false")));

  let bottomRig: BlockmanRig;
  let topRig: BlockmanRig;
  const buildRigs = (): void => {
    if (bottomRig) scene.remove(bottomRig.root);
    if (topRig) scene.remove(topRig.root);
    bottomRig = buildBlockman("bottom", true);
    bottomRig.root.rotation.y = Math.PI;
    topRig = buildBlockman("top", false);
    topRig.root.position.set(0, 0, -0.5);
    for (const rig of [bottomRig, topRig]) {
      rig.root.traverse((o) => { if (o instanceof THREE.Mesh) o.castShadow = true; });
    }
    scene.add(bottomRig.root, topRig.root);
  };
  buildRigs();

  const resize = (): void => {
    const w = canvas.clientWidth || 1;
    const h = canvas.clientHeight || 1;
    renderer.setSize(w, h, false);
    camera.aspect = w / h;
    camera.updateProjectionMatrix();
  };
  new ResizeObserver(resize).observe(canvas);

  // Scene clock. Replay starts from the neutral closed guard so the springs
  // show the transition into the scene, not just the held pose.
  let clockMs = 0;
  let sceneStartMs = 0;
  let paused = false;
  let replayUntilMs = -1;
  let lastFrame = performance.now();
  // Technique playback: position in the sequence, speed, and the step shown.
  let seqT = 0;
  let seqSpeed = 1;
  let shownStep = -1;
  const SEQ_REST_MS = 1600; // pause on the last step before looping
  const frame = (now: number): void => {
    const dt = Math.min(100, now - lastFrame);
    lastFrame = now;
    if (!paused) clockMs += dt;
    if (state.mode === "seq") {
      const seq = sequenceById(state.seqId);
      if (!paused) {
        seqT += dt * seqSpeed;
        if (seqT > sequenceDurationMs(seq) + SEQ_REST_MS) seqT = 0;
      }
      const sample = sampleSequence(seq, seqT, clockMs);
      bottomRig.applyPose(sample.poses.bottom, clockMs);
      topRig.applyPose(sample.poses.top, clockMs);
      if (sample.stepIndex !== shownStep) markStep(sample.stepIndex);
      controls.update();
      renderer.render(scene, camera);
      requestAnimationFrame(frame);
      return;
    }
    const inReplayLead = clockMs < replayUntilMs;
    const active = inReplayLead ? LAB_SCENES[0]! : sceneById(state.sceneId);
    const t = active.finish !== undefined ? Math.max(0, clockMs - sceneStartMs) : clockMs;
    const poses = computeLabPoses(active, t);
    const e = entry();
    bottomRig.applyPose(inReplayLead ? poses.bottom : applyPoseOffsets(poses.bottom, e.bottom), clockMs);
    topRig.applyPose(inReplayLead ? poses.top : applyPoseOffsets(poses.top, e.top), clockMs);
    controls.update();
    renderer.render(scene, camera);
    requestAnimationFrame(frame);
  };

  // ---- Panel ---------------------------------------------------------------
  const sceneSel = $<HTMLSelectElement>("scene");
  const groups = new Map<string, HTMLOptGroupElement>();
  for (const s of LAB_SCENES) {
    let g = groups.get(s.group);
    if (!g) {
      g = document.createElement("optgroup");
      g.label = s.group;
      groups.set(s.group, g);
      sceneSel.append(g);
    }
    const o = document.createElement("option");
    o.value = s.id;
    g.append(o);
  }
  // ---- Technique panel ------------------------------------------------------
  const seqSel = $<HTMLSelectElement>("seq");
  for (const kind of ["絞め・関節", "スイープ", "パスガード"] as const) {
    const g = document.createElement("optgroup");
    g.label = kind;
    for (const q of SEQUENCES.filter((x) => x.kind === kind)) {
      const o = document.createElement("option");
      o.value = q.id;
      g.append(o);
    }
    seqSel.append(g);
  }
  const stepsEl = $("steps");
  const markStep = (index: number): void => {
    shownStep = index;
    stepsEl.querySelectorAll("button").forEach((b, i) => {
      if (i === index) b.setAttribute("aria-current", "step");
      else b.removeAttribute("aria-current");
    });
  };
  const buildSteps = (): void => {
    const seq = sequenceById(state.seqId);
    stepsEl.replaceChildren(
      ...seq.steps.map((st, i) => {
        const li = document.createElement("li");
        const b = document.createElement("button");
        b.type = "button";
        const text = document.createElement("span");
        text.textContent = st.caption;
        b.append(text);
        b.addEventListener("click", () => {
          seqT = stepStartMs(seq, i);
          setPaused(true);
          markStep(i);
        });
        li.append(b);
        return li;
      }),
    );
    $("seq-meta").textContent = `${seq.role}の選手の技 ・ ${seq.kind} ・ ${seq.from}から ・ ${seq.steps.length} 段階`;
    shownStep = -1;
  };
  const setPaused = (p: boolean): void => {
    paused = p;
    const stageBtn = $("btn-pause");
    stageBtn.setAttribute("aria-pressed", String(p));
    stageBtn.textContent = p ? "再開" : "一時停止";
    $("seq-play").textContent = p ? "再生" : "一時停止";
  };
  seqSel.addEventListener("change", () => {
    state.seqId = sequenceById(seqSel.value).id;
    seqT = 0;
    setPaused(false);
    saveDraft();
    buildSteps();
    syncPanel();
  });
  $("seq-play").addEventListener("click", () => setPaused(!paused));
  $("seq-restart").addEventListener("click", () => { seqT = 0; setPaused(false); });
  document.querySelectorAll<HTMLButtonElement>("[data-speed]").forEach((b) =>
    b.addEventListener("click", () => {
      seqSpeed = Number(b.dataset["speed"]) || 1;
      document.querySelectorAll<HTMLButtonElement>("[data-speed]").forEach((x) =>
        x.setAttribute("aria-pressed", String(x === b)));
    }));
  document.querySelectorAll<HTMLButtonElement>("[data-mode]").forEach((b) =>
    b.addEventListener("click", () => {
      state.mode = b.dataset["mode"] === "pose" ? "pose" : "seq";
      seqT = 0;
      sceneStartMs = clockMs;
      setPaused(false);
      saveDraft();
      syncPanel();
    }));

  const status = $("status");
  const setStatus = (text: string, kind: "" | "warn" | "good" = ""): void => {
    status.textContent = text;
    status.className = `status ${kind}`;
  };

  const fmt = (f: OffsetField, v: number): string => {
    const sign = v > 0 ? "+" : "";
    if (f.unit === "rad") return `${sign}${Math.round((v * 180) / Math.PI)}°`;
    if (f.unit === "m") return `${sign}${Math.round(v * 100)} cm`;
    return `${sign}${v.toFixed(2)}`;
  };

  const jointsEl = $("joints");
  const sliderRefs = new Map<string, { input: HTMLInputElement; out: HTMLOutputElement; field: OffsetField }>();
  const groupCounts = new Map<string, HTMLElement>();
  for (const g of OFFSET_GROUPS) {
    const d = document.createElement("details");
    const sum = document.createElement("summary");
    const name = document.createElement("span");
    name.textContent = g.label;
    const count = document.createElement("small");
    sum.append(name, count);
    groupCounts.set(g.id, count);
    const box = document.createElement("div");
    box.className = "sliders";
    for (const f of OFFSET_FIELDS.filter((x) => x.group === g.id)) {
      const row = document.createElement("label");
      row.className = "slider";
      const text = document.createElement("span");
      text.textContent = f.label;
      const out = document.createElement("output");
      const input = document.createElement("input");
      input.type = "range";
      input.id = `j-${f.key.replace(".", "-")}`;
      input.min = String(-f.range);
      input.max = String(f.range);
      input.step = f.unit === "m" ? "0.01" : f.unit === "rad" ? String(Math.PI / 180) : "0.05";
      input.addEventListener("input", () => {
        const v = Number(input.value);
        const offsets = entry()[state.role];
        if (Math.abs(v) < 1e-6) delete offsets[f.key];
        else offsets[f.key] = Math.round(v * 1000) / 1000;
        markDirty();
        syncSliders();
      });
      row.append(text, out, input);
      box.append(row);
      sliderRefs.set(f.key, { input, out, field: f });
    }
    d.append(sum, box);
    jointsEl.append(d);
  }

  const syncSliders = (): void => {
    const offsets = entry()[state.role];
    const counts = new Map<string, number>();
    for (const [k, ref] of sliderRefs) {
      const v = offsets[k] ?? 0;
      if (document.activeElement !== ref.input) ref.input.value = String(v);
      ref.out.textContent = fmt(ref.field, v);
      ref.out.classList.toggle("changed", v !== 0);
      if (v !== 0) counts.set(ref.field.group, (counts.get(ref.field.group) ?? 0) + 1);
    }
    for (const [g, el] of groupCounts) {
      const n = counts.get(g) ?? 0;
      el.textContent = n > 0 ? `${n} か所変更` : "";
    }
  };

  const comment = $<HTMLTextAreaElement>("comment");
  const syncPanel = (): void => {
    const s = sceneById(state.sceneId);
    const isSeq = state.mode === "seq";
    document.querySelectorAll<HTMLButtonElement>("[data-mode]").forEach((b) =>
      b.setAttribute("aria-pressed", String(b.dataset["mode"] === state.mode)));
    $("seq-panel").hidden = !isSeq;
    $("pose-panel").hidden = isSeq;
    $("joints-panel").hidden = isSeq;
    $("btn-reset").hidden = isSeq;
    $("btn-replay").hidden = isSeq;
    for (const o of seqSel.options) {
      const q = sequenceById(o.value);
      const v = state.entries[seqKey(q.id)]?.verdict ?? "";
      const mark = v === "ok" ? "○ " : v === "fix" ? "△ " : "　 ";
      o.textContent = mark + q.label + (dirty.has(seqKey(q.id)) ? "（未保存）" : "");
    }
    seqSel.value = state.seqId;
    for (const o of sceneSel.options) {
      const sc = sceneById(o.value);
      const v = state.entries[sc.id]?.verdict ?? "";
      const mark = v === "ok" ? "○ " : v === "fix" ? "△ " : "　 ";
      o.textContent = mark + sc.label + (dirty.has(sc.id) ? "（未保存）" : "");
    }
    sceneSel.value = s.id;
    $("check").textContent = `見るポイント：${s.check}`;
    const done = LAB_SCENES.filter((x) => (state.entries[x.id]?.verdict ?? "") !== "").length;
    $("progress").textContent = `${LAB_SCENES.length} 場面中 ${done} 場面を判定済み`;
    const e = entry();
    const applied = $("applied");
    applied.textContent = e.applied;
    applied.hidden = e.applied === "";
    document.querySelectorAll<HTMLButtonElement>("[data-v]").forEach((b) =>
      b.setAttribute("aria-pressed", String(b.dataset["v"] === e.verdict)));
    if (document.activeElement !== comment) comment.value = e.comment;
    document.querySelectorAll<HTMLButtonElement>("[data-role]").forEach((b) =>
      b.setAttribute("aria-pressed", String(b.dataset["role"] === state.role)));
    syncSliders();
  };

  const markDirty = (): void => {
    dirty.add(currentKey());
    saveDraft();
    setStatus("未保存の変更があります。");
  };

  const selectScene = (id: string): void => {
    state.sceneId = sceneById(id).id;
    sceneStartMs = clockMs;
    saveDraft();
    syncPanel();
  };
  sceneSel.addEventListener("change", () => selectScene(sceneSel.value));
  document.querySelectorAll<HTMLButtonElement>("[data-cam]").forEach((b) =>
    b.addEventListener("click", () => setCam(b.dataset["cam"] ?? "game")));
  document.querySelectorAll<HTMLButtonElement>("[data-role]").forEach((b) =>
    b.addEventListener("click", () => { state.role = b.dataset["role"] === "top" ? "top" : "bottom"; syncPanel(); }));
  document.querySelectorAll<HTMLButtonElement>("[data-v]").forEach((b) =>
    b.addEventListener("click", () => {
      const v = b.dataset["v"] === "ok" ? "ok" : "fix";
      entry().verdict = entry().verdict === v ? "" : v;
      markDirty();
      syncPanel();
    }));
  comment.addEventListener("input", () => { entry().comment = comment.value; markDirty(); });
  $("btn-pause").addEventListener("click", () => setPaused(!paused));
  $("btn-replay").addEventListener("click", () => {
    setPaused(false);
    replayUntilMs = clockMs + 900;
    sceneStartMs = replayUntilMs;
  });
  $("btn-reset").addEventListener("click", () => {
    entry()[state.role] = {};
    markDirty();
    syncPanel();
  });

  // ---- Saving --------------------------------------------------------------
  let db: Db | null = null;
  let dbSettled = false;
  const exportAll = (): string => {
    const out: Record<string, unknown> = {};
    for (const k of FEEDBACK_KEYS) {
      const e = state.entries[k];
      if (!e) continue;
      if (e.verdict === "" && e.comment === "" && Object.keys(e.bottom).length + Object.keys(e.top).length === 0) continue;
      out[k] = { label: labelFor(k), verdict: e.verdict, comment: e.comment, bottom: e.bottom, top: e.top };
    }
    return JSON.stringify({ tool: "bjj-pose-lab", version: 1, scenes: out }, null, 1);
  };

  $("btn-save").addEventListener("click", async () => {
    const id = currentKey();
    const e = entry();
    e.savedAt = new Date().toISOString();
    e.applied = ""; // a new round of feedback supersedes the last applied note
    saveDraft();
    if (!db) {
      setStatus(
        dbSettled
          ? "このブラウザに下書きとして残しました。Claude に渡すには「全場面の結果をコピー」を使ってください。"
          : "保存先に接続中です。数秒おいてもう一度押してください。下書きはこのブラウザに残っています。",
        "warn",
      );
      return;
    }
    setStatus("保存しています…");
    try {
      await db.doc(`feedback/${id}`).set({
        scene: id, label: labelFor(id),
        verdict: e.verdict, comment: e.comment, bottom: { ...e.bottom }, top: { ...e.top }, savedAt: e.savedAt,
      });
      dirty.delete(id);
      setStatus("保存しました。Claude に「ポーズラボを見て」と伝えると反映されます。", "good");
      syncPanel();
    } catch {
      setStatus("保存できませんでした。通信を確認するか、「全場面の結果をコピー」で渡してください。", "warn");
    }
  });

  $("btn-copy").addEventListener("click", async () => {
    try {
      await navigator.clipboard.writeText(exportAll());
      setStatus("コピーしました。Claude とのチャットに貼り付けてください。", "good");
    } catch {
      setStatus("コピーできませんでした。ブラウザの許可を確認してください。", "warn");
    }
  });

  void (async () => {
    try {
      db = ((await claude?.use?.("db")) as Db | null | undefined) ?? null;
    } catch { db = null; }
    dbSettled = true;
    if (!db) return;
    const timer = window.setTimeout(() => setStatus("保存済みのデータをまだ読み込めていません。表示は下書きの内容です。", "warn"), 10000);
    db.collection("feedback").onSnapshot((snap) => {
      if (!snap.metadata.fromCache) window.clearTimeout(timer);
      for (const d of snap.docs) {
        // Local unsaved edits win over what is stored.
        if (!d.exists || dirty.has(d.id) || !FEEDBACK_KEYS.has(d.id)) continue;
        state.entries[d.id] = parseEntry(d.data());
      }
      syncPanel();
    }, () => {
      window.clearTimeout(timer);
      db = null;
      setStatus("保存先に接続できません。「全場面の結果をコピー」で渡してください。", "warn");
    });
  })();

  // Test hook for headless screenshots (tools/lab_shots.mjs).
  (window as unknown as Record<string, unknown>)["__lab"] = {
    scenes: LAB_SCENES.map((s) => s.id),
    sequences: SEQUENCES.map((q) => ({ id: q.id, steps: q.steps.length })),
    // Freeze a sequence at `tMs` (no spring lag) — for motion strips.
    showAt(id: string, tMs: number, cam: string): void {
      state.mode = "seq";
      state.seqId = sequenceById(id).id;
      setCam(cam);
      buildRigs();
      const seq = sequenceById(id);
      seqT = tMs;
      const sample = sampleSequence(seq, tMs, 0);
      for (let k = 0; k < 2; k += 1) {
        bottomRig.applyPose(sample.poses.bottom, 0);
        topRig.applyPose(sample.poses.top, 0);
      }
      clockMs = 0;
      setPaused(true);
      renderer.render(scene, camera);
    },
    durationMs: (id: string): number => sequenceDurationMs(sequenceById(id)),
    showStep(id: string, index: number, cam: string): void {
      state.mode = "seq";
      state.seqId = sequenceById(id).id;
      buildSteps();
      syncPanel();
      setCam(cam);
      buildRigs();
      const seq = sequenceById(id);
      seqT = stepStartMs(seq, index);
      for (let ms = 0; ms <= 1500; ms += 16) {
        const p = sampleSequence(seq, seqT, ms).poses;
        bottomRig.applyPose(p.bottom, ms);
        topRig.applyPose(p.top, ms);
      }
      clockMs = 1500;
      setPaused(true);
      markStep(index);
      renderer.render(scene, camera);
    },
    show(id: string, cam: string, settleMs: number): void {
      state.mode = "pose";
      selectScene(id);
      setCam(cam);
      buildRigs();
      const e = entry();
      for (let ms = 0; ms <= settleMs; ms += 16) {
        const s = sceneById(id);
        const p = computeLabPoses(s, ms);
        bottomRig.applyPose(applyPoseOffsets(p.bottom, e.bottom), ms);
        topRig.applyPose(applyPoseOffsets(p.top, e.top), ms);
      }
      clockMs = settleMs;
      sceneStartMs = 0;
      paused = true;
      renderer.render(scene, camera);
    },
  };

  setCam("game");
  resize();
  buildSteps();
  syncPanel();
  requestAnimationFrame(frame);
}

if (claude?.hot?.ready) claude.hot.ready(start);
else start(claude?.hot?.data ?? null);
