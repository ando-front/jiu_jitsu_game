// PURE — the fight over a submission that has been locked in (match_rules_v1 §8).
//
// A confirmed choke / joint lock is not an instant win: it starts at a partial
// tightness, the attacker works to finish and the defender works to get out.
// Tightness 1 → tap. Tightness 0, or the hold lasting too long → escaped.

namespace BJJSimulator
{
    public enum SubmissionResult { None, Tap, Escaped }

    public struct SubmissionState
    {
        public bool             Live;
        public Technique        Tech;
        public MatchSide        Attacker;
        public float            Tightness;   // 0..1
        public float            ElapsedMs;
        public float            AiAttack;    // effort an AI attacker / defender puts in
        public float            AiDefend;
        public SubmissionResult Result;
    }

    public static class SubmissionOps
    {
        public const float StartTightness = 0.4f;
        public const float BaseRate   = 0.10f;   // per second, with nobody working
        public const float AttackRate = 0.30f;   // per second at full attacker effort
        public const float DefendRate = 0.45f;   // per second at full defender effort
        public const float MaxMs      = 6000f;   // the hold cannot be kept longer

        // The AI's effort is fixed for the whole fight: partly how fresh it is,
        // partly how well it happens to catch / defend this one (nowMs-seeded).
        public static SubmissionState Start(Technique tech, MatchSide attacker,
            float attackerStamina, float defenderStamina, long nowMs)
        {
            float h1 = OpponentAI.ThinkDelay(nowMs, 11, 0, 100) / 100f;
            // A different time scale, or the two would move in step with each other.
            float h2 = OpponentAI.ThinkDelay(nowMs / 37, 12, 0, 100) / 100f;
            return new SubmissionState
            {
                Live      = true,
                Tech      = tech,
                Attacker  = attacker,
                Tightness = StartTightness,
                AiAttack  = (0.5f + 0.5f * h1) * (0.6f + 0.4f * Clamp01(attackerStamina)),
                AiDefend  = (0.5f + 0.5f * h2) * (0.6f + 0.4f * Clamp01(defenderStamina)),
            };
        }

        public static SubmissionState Step(SubmissionState s, float attackEffort, float defendEffort, float dtMs)
        {
            if (!s.Live) return s;
            float dt = dtMs / 1000f;
            s.ElapsedMs += dtMs;
            s.Tightness += (BaseRate + AttackRate * Clamp01(attackEffort) - DefendRate * Clamp01(defendEffort)) * dt;
            if (s.Tightness >= 1f)      { s.Tightness = 1f; s.Live = false; s.Result = SubmissionResult.Tap; }
            else if (s.Tightness <= 0f || s.ElapsedMs >= MaxMs)
            {
                s.Tightness = System.Math.Max(0f, s.Tightness); s.Live = false; s.Result = SubmissionResult.Escaped;
            }
            return s;
        }

        // A human's effort: a meter that each button press tops up and that
        // drains by itself, so it has to be mashed.
        public static float Mash(float meter, bool pressed, float dtMs)
            => Clamp01(meter - 1.2f * dtMs / 1000f + (pressed ? 0.28f : 0f));

        static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
    }
}
