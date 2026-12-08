using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Interface;

namespace AetherDuty.Duty;

/// <summary>What a step is called in the route builder, and what a new one starts with.</summary>
/// <param name="Here">A new one belongs to the place you're standing.</param>
public sealed record StepKind(string Name, string Label, FontAwesomeIcon Icon, string Arg, bool Here, string Help)
{
    public static readonly List<StepKind> All =
    [
        new("MoveTo", "Walk here", FontAwesomeIcon.Walking, "", true, "Walks to this place. Fights on the way are finished first."),
        new("Boss", "Boss", FontAwesomeIcon.Skull, "", true, "Walks here, fights until the boss is dead and opens its coffers."),
        new("Interactable", "Use object", FontAwesomeIcon.HandPointer, "", true, "Uses a door, switch, item or person, and says yes if asked."),
        new("TreasureCoffer", "Open coffer", FontAwesomeIcon.BoxOpen, "", true, "Opens the coffer next to this place. Skipped when coffers are off."),
        new("KillInRange", "Kill everything nearby", FontAwesomeIcon.Crosshairs, "15", true, "For enemies that have to die but don't attack by themselves."),
        new("Wait", "Wait", FontAwesomeIcon.Clock, "2000", false, "Waits this long, and until a fight is over."),
        new("WaitFor", "Wait until", FontAwesomeIcon.HourglassHalf, "IsReady", false, "Waits for something to happen."),
        new("StopForCombat", "Stop for fights", FontAwesomeIcon.HandPaper, "False", true, "Turn it off to keep walking while enemies follow, and on again where you want to fight them. A boss turns it on too."),
        new("Rotation", "Attack", FontAwesomeIcon.FistRaised, "OFF", false, "Turns attacking off or on."),
        new("BossMod", "BossMod", FontAwesomeIcon.Robot, "OFF", false, "Turns BossMod's moving and attacking off or on."),
        new("AutoMoveFor", "Run straight ahead", FontAwesomeIcon.LongArrowAltRight, "3000", true, "Walks here, then runs on in the same direction. For places that take you somewhere else."),
        new("Jump", "Jump", FontAwesomeIcon.LevelUpAlt, "200", true, "Walks here, runs on for this long and jumps."),
        new("ForceAttack", "Attack nearest enemy", FontAwesomeIcon.Bolt, "", true, "Targets the nearest enemy and starts the fight."),
        new("SelectYesno", "Answer yes or no", FontAwesomeIcon.QuestionCircle, "Yes", false, "Answers a question the game asks."),
        new("SelectString", "Pick from a menu", FontAwesomeIcon.List, "0", false, "Picks an entry from a menu the game shows."),
        new("ChatCommand", "Chat command", FontAwesomeIcon.Terminal, "", false, "Runs a command that starts with a slash."),
        new("ModifyIndex", "Go to step", FontAwesomeIcon.Undo, "+1", false, "Carries on from another step."),
    ];

    public static StepKind? Of(PathStep s) => All.Find(k => k.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase));

    public static readonly List<(string Arg, string Label)> Waits = [("IsReady", "You can move again"), ("Combat", "A fight starts"), ("OOC", "The fight is over")];

    public static bool IsOff(PathStep s) => s.Arg(0).Equals("false", StringComparison.OrdinalIgnoreCase) || s.Arg(0).Equals("off", StringComparison.OrdinalIgnoreCase);

    /// <summary>One line for the list of steps.</summary>
    public static string Describe(PathStep s, int at)
    {
        string a = s.Arg(0), ms = int.TryParse(a, out var n) ? $"{n / 1000f:0.#} s" : a;
        var text = s.Name.ToLowerInvariant() switch
        {
            _ when PathRules.IsMarker(s) => "Remark",
            "moveto" when IsOff(s) => "Walk here in a straight line",
            "interactable" => a.Contains('(') ? $"Use {a[(a.IndexOf('(') + 1)..].TrimEnd(')')}" : $"Use object {a}",
            "killinrange" => $"Kill everything within {(a.Length > 0 ? a : "15")} yalms",
            "wait" => $"Wait {ms}",
            "waitfor" => "Wait until " + (Waits.Find(w => w.Arg.Equals(a, StringComparison.OrdinalIgnoreCase)).Label is { } l ? char.ToLower(l[0]) + l[1..] : a),
            "stopforcombat" => IsOff(s) ? "Keep walking through fights" : "Stop for fights again",
            "rotation" => IsOff(s) ? "Stop attacking" : "Attack again",
            "bossmod" => IsOff(s) ? "BossMod off" : "BossMod on",
            "automovefor" => $"Run straight ahead for {ms}",
            "selectyesno" => $"Answer {(a.Equals("no", StringComparison.OrdinalIgnoreCase) ? "no" : "yes")}",
            "selectstring" => $"Pick menu entry {(int.TryParse(a, out var e) ? e + 1 : 1)}",
            "chatcommand" => a,
            "modifyindex" => $"Go to step {RouteEditor.Target(s, at) + 1}",
            "conditionaction" => RouteEditor.Target(s, at) is >= 0 and var t ? $"Sometimes go to step {t + 1}" : "Sometimes go to another step",
            _ => Of(s)?.Label ?? s.Name,
        };
        return s.Note.Length > 0 ? $"{text}: {s.Note}" : text;
    }

    /// <summary>When the step is left out, in a few words, or empty.</summary>
    public static string When(PathStep s) => string.Join(", ", new[]
    {
        s.Tags.Contains("Synced") ? "synced" : "", s.Tags.Contains("Unsynced") ? "unsynced" : "", s.Tags.Contains("W2W") ? "wall-to-wall" : "",
        s.Tags.Contains("Treasure") ? "for coffers" : "", s.Conditions.Count > 0 ? "conditions" : "", s.While.Count + s.Until.Count > 0 ? "repeats" : "",
    }.Where(t => t.Length > 0));
}
