// PURE — athlete attributes (belt, weight class, age division) and what they
// do to strength, speed, stamina and so on. See docs/design/athlete_attributes_v1.md.
//
// The baseline athlete is an adult, middleweight purple belt: every trait is 1.0
// and every matchup modifier is neutral, so the existing constants keep their
// meaning ("baseline against baseline"). Nothing here is wired into the other
// layers yet; §7 of the design doc lists which constant takes which factor.

using System;

namespace BJJSimulator
{
    // IBJJF gi weight classes. The traits only look at how many classes away
    // from Middle the athlete is.
    public enum WeightClass
    {
        Rooster, LightFeather, Feather, Light, Middle, MediumHeavy, Heavy, SuperHeavy, UltraHeavy,
    }

    public enum AgeDivision
    {
        Juvenile, Adult, Master1, Master2, Master3, Master4, Master5, Master6, Master7,
    }

    // Only used for the weight limit shown to the player; traits ignore it.
    public enum AthleteSex { Male, Female }

    public struct AthleteProfile
    {
        public Belt        Belt;
        public WeightClass Weight;
        public AgeDivision Age;
        public AthleteSex  Sex;

        public static readonly AthleteProfile Baseline = new AthleteProfile
        {
            Belt = Belt.Purple, Weight = WeightClass.Middle, Age = AgeDivision.Adult, Sex = AthleteSex.Male,
        };

        public static AthleteProfile Of(Belt belt, WeightClass weight, AgeDivision age) => new AthleteProfile
        {
            Belt = belt, Weight = weight, Age = age, Sex = AthleteSex.Male,
        };
    }

    // Multipliers, 1.0 = the baseline athlete. Clamped to TraitMin..TraitMax.
    public struct AthleteTraits
    {
        public float Strength;     // pushing, pulling, pressure
        public float Speed;        // first step, walking speed
        public float Endurance;    // stamina "size": drains are divided by this
        public float Recovery;     // stamina recovery
        public float Grip;         // grip strength, how hard the grip is to break
        public float Flexibility;  // guard recovery, give in the joints
        public float Technique;    // belt: speed of the steps, reads, fewer mistakes
        public float Toughness;    // holding out in chokes and joint locks

        public static readonly AthleteTraits Baseline = new AthleteTraits
        {
            Strength = 1f, Speed = 1f, Endurance = 1f, Recovery = 1f,
            Grip = 1f, Flexibility = 1f, Technique = 1f, Toughness = 1f,
        };
    }

    // What `self` gets against `opp` when self is the one acting. The opponent's
    // side comes from swapping the arguments. Two baseline athletes: ratios 1,
    // ms 0, TetherYield 0.5.
    public struct AthleteMatchup
    {
        public long  ShotWindowDeltaMs;  // self shoots: added to the defender's stuff window (negative = harder to stuff)
        public float TetherYield;        // 0..1: self's share of being dragged while tied up (the two sum to 1)
        public float GripBreak;          // stripping the opponent's grips
        public float PostureBreak;       // from the bottom: breaking the opponent's posture
        public float Pressure;           // from the top: weight on the opponent (swapped = exact reciprocal)
        public float Sweep;              // sweeping the opponent
        public float Pass;               // passing the opponent's guard
        public float GuardRecovery;      // rebuilding a guard the opponent took apart
        public float SubmissionFinish;   // attacker: how fast the submission tightens
        public float SubmissionEscape;   // defender: how fast it loosens

        public static readonly AthleteMatchup Neutral = new AthleteMatchup
        {
            ShotWindowDeltaMs = 0, TetherYield = 0.5f,
            GripBreak = 1f, PostureBreak = 1f, Pressure = 1f, Sweep = 1f, Pass = 1f,
            GuardRecovery = 1f, SubmissionFinish = 1f, SubmissionEscape = 1f,
        };
    }

    // How an AI with this body and belt likes to fight. 0.5 = the baseline.
    public struct AthleteStyle
    {
        // Opening plan on the feet, out of 10 (match_rules_v1 §7.4). Always sums to 10.
        public int PlanTieUp, PlanShoot, PlanPull, PlanWait;
        public float TopPreference;     // 0..1: takedown rather than guard pull once gripped
        public float Aggression;        // 0..1: how soon it commits
        public float PressurePassBias;  // 0..1: pressure passing rather than speed passing
        public float SubmissionBias;    // 0..1: from the bottom, submissions rather than sweeps
    }

    public static class AthleteOps
    {
        public const float TraitMin = 0.70f, TraitMax = 1.30f;
        public const float MatchupMax = 1.35f;            // ratios stay within 1/MatchupMax .. MatchupMax
        public const float ShotWindowMsPerLog = 600f;     // ms per unit of ln(shot / sprawl)
        public const long  ShotWindowDeltaMaxMs = 200;

        const int MiddleIndex = (int)WeightClass.Middle;

        // ── per weight class away from Middle (design doc §3.1) ───────────────
        const float StrengthPerClass    =  0.045f;
        const float SpeedPerClass       = -0.035f;
        const float EndurancePerClass   = -0.03f;
        const float RecoveryPerClass    = -0.02f;
        const float GripPerClass        =  0.03f;
        const float FlexibilityPerClass = -0.03f;
        const float ToughnessPerClass   =  0.02f;

        // ── by age division: Juvenile, Adult, Master 1..7 (§3.2) ──────────────
        static readonly float[] AgeStrength    = { 0.93f, 1f, 1.00f, 0.98f, 0.96f, 0.93f, 0.90f, 0.87f, 0.84f };
        static readonly float[] AgeSpeed       = { 1.02f, 1f, 0.98f, 0.95f, 0.92f, 0.89f, 0.86f, 0.83f, 0.80f };
        static readonly float[] AgeEndurance   = { 1.03f, 1f, 0.98f, 0.95f, 0.92f, 0.89f, 0.86f, 0.83f, 0.80f };
        static readonly float[] AgeRecovery    = { 1.05f, 1f, 0.96f, 0.92f, 0.88f, 0.84f, 0.80f, 0.77f, 0.74f };
        static readonly float[] AgeGrip        = { 0.95f, 1f, 1.00f, 0.99f, 0.97f, 0.95f, 0.93f, 0.90f, 0.87f };
        static readonly float[] AgeFlexibility = { 1.06f, 1f, 0.97f, 0.94f, 0.91f, 0.88f, 0.85f, 0.82f, 0.80f };
        static readonly float[] AgeToughness   = { 0.97f, 1f, 1.00f, 0.99f, 0.98f, 0.96f, 0.94f, 0.92f, 0.90f };

        // ── by belt: White, Blue, Purple, Brown, Black (§3.3) ─────────────────
        static readonly float[] BeltTechnique = { 0.80f, 0.90f, 1f, 1.08f, 1.15f };
        static readonly float[] BeltEndurance = { 0.92f, 0.96f, 1f, 1.03f, 1.05f };
        static readonly float[] BeltGrip      = { 0.94f, 0.97f, 1f, 1.02f, 1.04f };
        static readonly float[] BeltToughness = { 0.94f, 0.97f, 1f, 1.03f, 1.05f };

        // ── weight limits, kg, gi, adult (§2). 0 = no upper limit ─────────────
        static readonly float[] MaleLimitKg   = { 57.5f, 64.0f, 70.0f, 76.0f, 82.3f, 88.3f, 94.3f, 100.5f, 0f };
        static readonly float[] FemaleLimitKg = { 48.5f, 53.5f, 58.5f, 64.0f, 69.0f, 74.0f, 79.3f, 0f, 0f };

        // ── match length, minutes (§5) ────────────────────────────────────────
        static readonly int[] AdultMinutes   = { 5, 6, 7, 8, 10 };
        static readonly int[] Master1Minutes = { 5, 5, 6, 6, 6 };
        const int ShortMatchMinutes = 5;   // juvenile, master 2 and above

        static int Index(int value, int count) => value < 0 ? 0 : value >= count ? count - 1 : value;
        static int BeltIndex(Belt b)          => Index((int)b, 5);
        static int AgeIndex(AgeDivision a)    => Index((int)a, 9);
        static int WeightIndex(WeightClass w) => Index((int)w, 9);

        static float Clamp(float v, float lo, float hi) => v < lo ? lo : v > hi ? hi : v;
        static float Clamp01(float v) => Clamp(v, 0f, 1f);
        static float ClampTrait(float v) => Clamp(v, TraitMin, TraitMax);
        static float Pow(float b, float e) => (float)Math.Pow(b, e);

        // Classes away from Middle: Rooster −4 .. Ultra Heavy +4.
        public static int WeightStep(WeightClass w) => WeightIndex(w) - MiddleIndex;

        // 0 for juvenile and adult, 1..7 for the master divisions.
        public static int MasterStep(AgeDivision a)
        {
            int i = AgeIndex(a) - (int)AgeDivision.Adult;
            return i < 0 ? 0 : i;
        }

        // Upper limit of the class in kg (gi included). 0 = open-ended class.
        public static float WeightLimitKg(WeightClass w, AthleteSex sex = AthleteSex.Male)
            => (sex == AthleteSex.Female ? FemaleLimitKg : MaleLimitKg)[WeightIndex(w)];

        // ── traits ────────────────────────────────────────────────────────────

        public static AthleteTraits TraitsFor(AthleteProfile p)
        {
            int w = WeightStep(p.Weight);
            int a = AgeIndex(p.Age);
            int b = BeltIndex(p.Belt);
            return new AthleteTraits
            {
                Strength    = ClampTrait((1f + StrengthPerClass    * w) * AgeStrength[a]),
                Speed       = ClampTrait((1f + SpeedPerClass       * w) * AgeSpeed[a]),
                Endurance   = ClampTrait((1f + EndurancePerClass   * w) * AgeEndurance[a] * BeltEndurance[b]),
                Recovery    = ClampTrait((1f + RecoveryPerClass    * w) * AgeRecovery[a]),
                Grip        = ClampTrait((1f + GripPerClass        * w) * AgeGrip[a] * BeltGrip[b]),
                Flexibility = ClampTrait((1f + FlexibilityPerClass * w) * AgeFlexibility[a]),
                Technique   = ClampTrait(BeltTechnique[b]),
                Toughness   = ClampTrait((1f + ToughnessPerClass   * w) * AgeToughness[a] * BeltToughness[b]),
            };
        }

        // ── one athlete ───────────────────────────────────────────────────────

        // Multiplier for the time the athlete's own actions take (reach, grip,
        // set a guard, run a technique). Below 1 = faster.
        public static float ActionTimeMul(AthleteTraits t)
            => 1f / (Pow(t.Technique, 0.6f) * Pow(t.Speed, 0.4f));

        // Multiplier for AI think / reaction delays, on top of the belt's skill factor.
        public static float ReactionTimeMul(AthleteTraits t) => 1f / Pow(t.Speed, 0.5f);

        // A millisecond constant scaled by a multiplier; never below 1 ms.
        public static long ScaleMs(long ms, float mul)
        {
            long v = (long)Math.Round(ms * (double)mul);
            return v < 1 ? 1 : v;
        }

        // The most grip strength (0..1) the athlete can produce.
        public static float GripCeiling(AthleteTraits t) => t.Grip < 1f ? t.Grip : 1f;

        // The athlete's stamina rates: drains ÷ Endurance, recovery × Recovery,
        // and the tired-grip cap × Grip.
        public static StaminaConfig StaminaFor(AthleteTraits t)
        {
            StaminaConfig c = StaminaConfig.Default;
            c.HandActiveDrainPerSec      /= t.Endurance;
            c.PostureMaintainDrainPerSec /= t.Endurance;
            c.ConfirmDrainFlat           /= t.Endurance;
            c.BreathRecoverPerSec        *= t.Recovery;
            c.IdleRecoverPerSec          *= t.Recovery;
            c.LowGripCap                  = Clamp01(c.LowGripCap * t.Grip);
            return c;
        }

        // ── two athletes ──────────────────────────────────────────────────────

        // §7.5b: the closed-guard sim's settings for this pair.
        public static SimTuning SimTuningFor(AthleteProfile bottom, AthleteProfile top)
        {
            AthleteTraits tb = TraitsFor(bottom), tt = TraitsFor(top);
            AthleteMatchup mb = Matchup(tb, tt), mt = Matchup(tt, tb);
            PostureBreakConfig pc = PostureBreakConfig.Default;
            pc.KHipImpact *= mb.PostureBreak; pc.KGripImpact *= mb.PostureBreak; pc.KRecovery *= mt.Pressure;
            CutTiming ct = CutTiming.Default;
            ct.AttemptMs = (int)ScaleMs(ct.AttemptMs, ActionTimeMul(tt));
            ct.SuccessStrengthThreshold *= mt.GripBreak;
            return new SimTuning
            {
                Set = true,
                BottomStamina = StaminaFor(tb), TopStamina = StaminaFor(tt),
                BottomGripCeiling = GripCeiling(tb),
                Posture = pc, Cut = ct,
            };
        }

        // §7.5b: time multipliers for the open-guard exchange.
        public static OpenGuardMods OpenGuardModsFor(AthleteProfile bottom, AthleteProfile top)
        {
            AthleteTraits tb = TraitsFor(bottom), tt = TraitsFor(top);
            AthleteMatchup mb = Matchup(tb, tt), mt = Matchup(tt, tb);
            float ab = ActionTimeMul(tb), at = ActionTimeMul(tt);
            return new OpenGuardMods
            {
                Bottom = ab, Sweep = ab / mb.Sweep, Recover = ab / mb.GuardRecovery,
                Top = at, Strip = at / mt.GripBreak, Clear = at / mt.Pressure, Pass = at / mt.Pass,
            };
        }

        // §7.5b: time multipliers for the pin exchange.
        public static PinMods PinModsFor(AthleteProfile bottom, AthleteProfile top)
        {
            AthleteTraits tb = TraitsFor(bottom), tt = TraitsFor(top);
            AthleteMatchup mb = Matchup(tb, tt), mt = Matchup(tt, tb);
            return new PinMods
            {
                Escape = ActionTimeMul(tb) / mb.GuardRecovery,
                Advance = ActionTimeMul(tt) / mt.Pressure,
                Submit = ActionTimeMul(tt),
            };
        }

        static float Ratio(float mine, float theirs)
            => Clamp(mine / theirs, 1f / MatchupMax, MatchupMax);

        public static AthleteMatchup Matchup(AthleteTraits self, AthleteTraits opp)
        {
            // Shot: speed first, then drive. Sprawl: heavy hips and a quick reaction.
            float shot   = Pow(self.Speed, 0.5f) * Pow(self.Strength, 0.3f) * Pow(self.Technique, 0.2f);
            float sprawl = Pow(opp.Strength, 0.4f) * Pow(opp.Speed, 0.3f) * Pow(opp.Technique, 0.3f);
            long shotDelta = -(long)Math.Round(ShotWindowMsPerLog * Math.Log(shot / sprawl));
            if (shotDelta >  ShotWindowDeltaMaxMs) shotDelta =  ShotWindowDeltaMaxMs;
            if (shotDelta < -ShotWindowDeltaMaxMs) shotDelta = -ShotWindowDeltaMaxMs;

            return new AthleteMatchup
            {
                ShotWindowDeltaMs = shotDelta,
                TetherYield       = opp.Strength / (self.Strength + opp.Strength),
                GripBreak = Ratio(
                    Pow(self.Strength, 0.5f) * Pow(self.Technique, 0.5f),
                    opp.Grip),
                PostureBreak = Ratio(
                    Pow(self.Strength, 0.4f) * Pow(self.Technique, 0.4f) * Pow(self.Grip, 0.2f),
                    Pow(opp.Strength, 0.6f) * Pow(opp.Technique, 0.4f)),
                Pressure = Clamp(Pow(self.Strength / opp.Strength, 0.7f), 1f / MatchupMax, MatchupMax),
                Sweep = Ratio(
                    Pow(self.Technique, 0.5f) * Pow(self.Strength, 0.3f) * Pow(self.Speed, 0.2f),
                    Pow(opp.Strength, 0.6f) * Pow(opp.Technique, 0.4f)),
                Pass = Ratio(
                    Pow(self.Technique, 0.4f) * Pow(self.Strength, 0.35f) * Pow(self.Speed, 0.25f),
                    Pow(opp.Technique, 0.4f) * Pow(opp.Flexibility, 0.35f) * Pow(opp.Speed, 0.25f)),
                GuardRecovery = Ratio(
                    Pow(self.Flexibility, 0.5f) * Pow(self.Speed, 0.3f) * Pow(self.Technique, 0.2f),
                    Pow(opp.Strength, 0.5f) * Pow(opp.Speed, 0.3f) * Pow(opp.Technique, 0.2f)),
                SubmissionFinish = Ratio(
                    Pow(self.Technique, 0.5f) * Pow(self.Strength, 0.3f) * Pow(self.Grip, 0.2f),
                    Pow(opp.Toughness, 0.5f) * Pow(opp.Technique, 0.3f) * Pow(opp.Flexibility, 0.2f)),
                SubmissionEscape = Ratio(
                    Pow(self.Toughness, 0.4f) * Pow(self.Technique, 0.3f) * Pow(self.Strength, 0.2f) * Pow(self.Flexibility, 0.1f),
                    Pow(opp.Technique, 0.5f) * Pow(opp.Strength, 0.3f) * Pow(opp.Grip, 0.2f)),
            };
        }

        public static AthleteMatchup Matchup(AthleteProfile self, AthleteProfile opp)
            => Matchup(TraitsFor(self), TraitsFor(opp));

        // ── match length ──────────────────────────────────────────────────────

        // IBJJF match length in minutes for a belt and age division.
        public static int MatchMinutes(Belt belt, AgeDivision age)
        {
            int b = BeltIndex(belt);
            if (age == AgeDivision.Adult)   return AdultMinutes[b];
            if (age == AgeDivision.Master1) return Master1Minutes[b];
            return ShortMatchMinutes;
        }

        // Two athletes from different divisions: the shorter of the two.
        public static int MatchMinutes(AthleteProfile a, AthleteProfile b)
            => Math.Min(MatchMinutes(a.Belt, a.Age), MatchMinutes(b.Belt, b.Age));

        public static float MatchLengthMs(AthleteProfile a, AthleteProfile b)
            => MatchMinutes(a, b) * 60f * 1000f;

        // ── AI ────────────────────────────────────────────────────────────────

        // The existing AI skill (opponent_ai_v1 §4.12): white 0 .. black 1.
        public static float AiSkill(AthleteProfile p) => BeltIndex(p.Belt) / 4f;

        public static AthleteStyle StyleFor(AthleteProfile p)
        {
            int w = WeightStep(p.Weight);
            int m = MasterStep(p.Age);
            int b = BeltIndex(p.Belt);

            // Light athletes pull guard more, heavy ones tie up and stay on top.
            int tieUp = 5, shoot = 2, pull = 2, wait = 1;
            if (w <= -2)     { tieUp = 4; pull = 3; }
            else if (w >= 2) { tieUp = 6; pull = 1; }
            // Older athletes shoot from range less and wait more.
            if (m >= 3) { shoot -= 1; wait += 1; }

            return new AthleteStyle
            {
                PlanTieUp = tieUp, PlanShoot = shoot, PlanPull = pull, PlanWait = wait,
                TopPreference    = Clamp01(0.5f + 0.07f * w - 0.02f * m),
                Aggression       = Clamp01(0.5f - 0.03f * w - 0.03f * m + (p.Age == AgeDivision.Juvenile ? 0.05f : 0f)),
                PressurePassBias = Clamp01(0.5f + 0.08f * w),
                SubmissionBias   = Clamp01(0.5f + 0.05f * (b - 2) - 0.03f * w),
            };
        }
    }
}
