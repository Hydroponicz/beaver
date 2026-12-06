using Beaver.Debugging;

namespace Beaver.Sim.Trees;

/// <summary>Tunable chopping rules (live-editable from the console; host-authoritative in co-op).</summary>
public static class ChopRules
{
    public static readonly CVar<float> Bite =
        new CVar<float>("chop.bite", 0.03f, "How deep one axe hit cuts (m)", CVarFlags.Cheat).WithRange(0.005f, 2f);
    public static readonly CVar<float> NotchHalfHeight =
        new CVar<float>("chop.notch_height", 0.07f, "Half-height of a fresh notch (m)").WithRange(0.01f, 1f);
    public static readonly CVar<float> NotchWiden =
        new CVar<float>("chop.notch_widen", 0.7f, "How much taller a notch gets as it deepens").WithRange(0f, 3f);
    public static readonly CVar<float> CleanBonus =
        new CVar<float>("chop.clean_bonus", 1.25f, "Bite multiplier for hitting your existing notch (accuracy reward)").WithRange(1f, 5f);
    public static readonly CVar<float> CleanAngleTolerance =
        new CVar<float>("chop.clean_angle", 30f, "Max angle off the notch that still counts as clean (degrees)").WithRange(1f, 90f);
    public static readonly CVar<float> BackCutBonus =
        new CVar<float>("chop.backcut_bonus", 1.6f, "Bite multiplier for a back cut (hitting opposite an existing notch)").WithRange(1f, 5f);
    /// <summary>Hits at least this far around the trunk from the notch count as the back cut (bonus + directed fell). Generous on purpose: third-person aim is rarely exactly opposite.</summary>
    public static readonly CVar<float> BackCutAngle =
        new CVar<float>("chop.backcut_angle", 100f, "Degrees from the notch that count as a back cut").WithRange(60f, 180f);
    public static readonly CVar<float> BackCutFellDepth =
        new CVar<float>("chop.backcut_fell_depth", 0.4f, "With a face notch in place, a back cut this deep (fraction of radius) drops the tree").WithRange(0.05f, 1f);
    public static readonly CVar<float> FellThreshold =
        new CVar<float>("chop.fell_threshold", 0.58f, "Tree falls when the weakest cross-section drops below this fraction (one side alone can reach ~0.53)").WithRange(0.01f, 0.95f);
    public static readonly CVar<float> BuckThreshold =
        new CVar<float>("chop.buck_threshold", 0.58f, "A lying log splits when a cross-section drops below this fraction").WithRange(0.01f, 0.95f);
    public static readonly CVar<float> FaceNotchDepth =
        new CVar<float>("chop.face_depth", 0.2f, "Notch depth (fraction of radius) that locks the fall direction").WithRange(0.01f, 1f);
    public static readonly CVar<float> SawKerf =
        new CVar<float>("chop.saw_kerf", 0.035f, "Half-height of a chainsaw cut (m): much thinner than an axe notch").WithRange(0.005f, 0.5f);
    public static readonly CVar<float> SawWiden =
        new CVar<float>("chop.saw_widen", 0.1f, "How much a chainsaw cut widens as it deepens").WithRange(0f, 3f);
    public static readonly CVar<int> MinLogBands =
        new CVar<int>("chop.min_log_bands", 6, "Shortest log piece allowed when bucking (bands of 5 cm)").WithRange(2, 100);
}
