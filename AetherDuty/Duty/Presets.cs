using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using AetherDuty.Game;

namespace AetherDuty.Duty;

/// <summary>
/// AetherDuty's own BossMod presets. A preset only says which BossMod features to switch on; BossMod does the rest.
/// The choices match what AutoDuty switches on, so fights should go the same way.
/// </summary>
internal static class Presets
{
    /// <summary>Attacks, picks targets, moves and dodges.</summary>
    public const string Full = "AetherDuty";
    /// <summary>Moves and dodges while Wrath Combo attacks.</summary>
    public const string Movement = "AetherDuty Movement";
    /// <summary>Attacks without steering, for while the route is doing the walking.</summary>
    public const string Attack = "AetherDuty Attack";

    public static bool IsOurs(string? name) => name is Full or Movement or Attack;

    private const string Root = "BossMod.Autorotation.";

    private static readonly string[] Jobs =
        ["BLM", "PCT", "RDM", "SMN", "AST", "SCH", "SGE", "WHM", "DRG", "MNK", "NIN", "RPR", "SAM", "VPR", "BRD", "DNC", "MCH", "DRK", "GNB", "PLD"];

    private static Dictionary<string, (string, string)[]> Attacking()
    {
        var m = new Dictionary<string, (string, string)[]>();
        foreach (var j in Jobs) m["xan." + j] = [("Targeting", "Auto"), ("AOE", "AOE")];
        m["xan.VPR"] = [("Targeting", "Auto"), ("AOE", "AOE"), ("WrithingSnap", "Ranged")];
        m["xan.BLU"] = [("Targeting", "Auto")];
        m["xan.BST"] = [("Targeting", "Auto")];
        m["VeynWAR"] = [("AOE", "AutoFinishCombo"), ("Burst", "Spend"), ("Potion", "Manual"), ("Infuriate", "ForceIfNoNC"), ("IR", "Automatic"),
                        ("Upheaval", "Automatic"), ("PR", "Automatic"), ("Onslaught", "Force"), ("Tomahawk", "Opener"), ("Wrath", "Automatic")];
        m["xan.HealerAI"] = On("Heal", "Esuna2").Append(("Raise", "Slowcast")).ToArray();
        m["xan.MeleeAI"] = On("Second Wind", "Bloodbath", "Stun");
        m["xan.RangedAI"] = On("Head Graze", "Second Wind");
        m["xan.TankAI"] = On("Stance", "Ranged GCD", "Low Blow", "Arms' Length", "Personal mits", "Invuln", "Protect party members", "Interject2");
        m["xan.Caster"] = [("Raise", "Swiftcast")];
        m["xan.VariantAI"] = [];
        m["xan.CrucibleAI"] = [];
        return m;
    }

    private static Dictionary<string, (string, string)[]> Moving(float range) => new()
    {
        ["MiscAI.StayCloseToTarget"] = [("range", range.ToString("0.#", CultureInfo.InvariantCulture))],
        ["MiscAI.StayWithinLeylines"] = [("Use Retrace", "Yes"), ("Use Between The Lines", "Yes")],
        ["MiscAI.StayCloseToPartyRole"] = [("range", "20")],
        ["MiscAI.NormalMovement"] = [("Destination", "Pathfind")],
    };

    private static (string, string)[] On(params string[] tracks) => tracks.Select(t => (t, "Enabled")).ToArray();

    private static string Json(string name, params Dictionary<string, (string Track, string Option)[]>[] parts) => JsonSerializer.Serialize(new
    {
        Name = name,
        Modules = parts.SelectMany(p => p).ToDictionary(m => Root + m.Key, m => m.Value.Select(o => new { o.Track, o.Option }).ToArray()),
    });

    /// <summary>Tanks and melee stand close, everyone else further back.</summary>
    private static float Range(Configuration cfg) =>
        PathRules.InRole("Tanks") || PathRules.InRole("Melee") ? cfg.MeleeRange : cfg.RangedRange;

    /// <summary>Gives BossMod the presets, replacing older copies. False if it wouldn't take them.</summary>
    public static bool Install(Configuration cfg)
    {
        var moving = Moving(Range(cfg));
        var targeting = new Dictionary<string, (string, string)[]> { ["MiscAI.AutoTarget"] = [("Retarget", "Always"), ("Everything", "Enabled")] };
        // BossMod's own rotations ask for the side they need; the other plugins only attack.
        if (cfg.OthersAttack && cfg.MeleeSide != MeleeSide.Anywhere && PathRules.InRole("Melee")) moving["MiscAI.GoToPositional"] = [("Positional", cfg.MeleeSide.ToString())];
        bool ok = true;
        foreach (var (name, json) in new[]
                 {
                     (Full, Json(Full, targeting, Attacking(), moving)),
                     (Movement, Json(Movement, moving)),
                     (Attack, Json(Attack, Attacking())),
                 })
        {
            bool made = Ipc.CreatePreset(json);
            int kept = Ipc.PresetModules(name), sent = JsonDocument.Parse(json).RootElement.GetProperty("Modules").EnumerateObject().Count();
            Services.Log.Information($"BossMod preset '{name}': accepted={made}, {kept} of {sent} features");
            ok &= made && kept > 0;
        }
        return ok;
    }
}
