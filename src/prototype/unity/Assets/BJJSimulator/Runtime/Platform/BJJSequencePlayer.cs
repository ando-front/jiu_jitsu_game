// PLATFORM — plays a technique sequence (BJJSequences) on the BJJPoseRig.
//
// Each frame it samples BJJSequences.Sample(seq, tMs, clockMs) and hands the
// poses to the rig as an override, so the game-state pose is replaced while a
// technique is shown. The step's explanation (SequenceStep.Caption) is drawn
// at the bottom of the Game view. Driven from BJJ → Technique Sequences, or
// from code via Play / Seek / Stop.

using UnityEngine;

namespace BJJSimulator.Platform
{
    [RequireComponent(typeof(BJJPoseRig))]
    public class BJJSequencePlayer : MonoBehaviour
    {
        public int   SequenceIndex;
        public bool  Playing;
        public bool  Loop = true;
        public float Speed = 1f;
        public float TimeMs;
        public bool  ShowCaption = true;

        // Rest on the last step this long before looping.
        const float EndHoldMs = 1500f;

        BJJPoseRig _rig;
        bool _active;
        int _stepIndex;
        GUIStyle _style;

        public bool Active => _active;
        public int StepIndex => _stepIndex;
        public TechniqueSequence Current =>
            BJJSequences.All[Mathf.Clamp(SequenceIndex, 0, BJJSequences.All.Length - 1)];

        void Awake() { _rig = GetComponent<BJJPoseRig>(); }

        public void Play(int index)
        {
            SequenceIndex = Mathf.Clamp(index, 0, BJJSequences.All.Length - 1);
            TimeMs = 0f;
            Playing = true;
            Apply(true);
        }

        // Start part-way in; snap=false lets the rig's springs ease from the live pose.
        public void PlayFrom(int index, float startMs, bool snap)
        {
            SequenceIndex = Mathf.Clamp(index, 0, BJJSequences.All.Length - 1);
            TimeMs = Mathf.Clamp(startMs, 0f, Current.DurationMs);
            Playing = true;
            ShowCaption = true;
            Apply(snap);
        }

        public bool Finished => TimeMs >= Current.DurationMs;

        public void Seek(float tMs)
        {
            TimeMs = Mathf.Clamp(tMs, 0f, Current.DurationMs);
            Apply(true);
        }

        // Hand the bodies back to the game state.
        public void Stop()
        {
            Playing = false;
            _active = false;
            if (_rig != null) _rig.SetPoseOverride(null);
        }

        void Update()
        {
            if (!_active || !Playing) return;
            TimeMs += Time.deltaTime * 1000f * Speed;
            float end = Current.DurationMs + EndHoldMs;
            bool wrapped = false;
            if (TimeMs > end)
            {
                if (Loop) { TimeMs = 0f; wrapped = true; }
                else { TimeMs = end; Playing = false; }
            }
            Apply(wrapped);
        }

        void Apply(bool snap)
        {
            if (_rig == null) _rig = GetComponent<BJJPoseRig>();
            SequenceSample s = BJJSequences.Sample(Current, TimeMs, Time.time * 1000f);
            _stepIndex = s.StepIndex;
            _active = true;
            _rig.SetPoseOverride(s.Poses, snap);
        }

        void OnGUI()
        {
            BJJGui.Begin();
            if (!_active || !ShowCaption) return;
            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.box)
                {
                    fontSize = 18, wordWrap = true, alignment = TextAnchor.MiddleCenter,
                    padding = new RectOffset(16, 16, 10, 10),
                };
                _style.normal.textColor = Color.white;
            }
            TechniqueSequence seq = Current;
            string text = seq.Label + "  " + (_stepIndex + 1) + " / " + seq.Steps.Length + "\n" + seq.Steps[_stepIndex].Caption;
            float w = Mathf.Min(BJJGui.Width - (BJJVirtualKeys.TouchVisible ? 460f : 40f), 900f);
            float h = _style.CalcHeight(new GUIContent(text), w);
            GUI.Box(new Rect((BJJGui.Width - w) * 0.5f, BJJGui.Height - h - 24f, w, h), text, _style);
        }
    }
}
