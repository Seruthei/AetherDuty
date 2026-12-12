using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using AetherDuty.Game;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;

namespace AetherDuty.Duty;

/// <summary>Which steps and conditions are understood, and whether a condition holds right now.</summary>
internal static class PathRules
{
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        "MoveTo", "Wait", "WaitFor", "StopForCombat", "Boss", "TreasureCoffer", "Interactable", "Rotation", "BossMod", "ModifyIndex",
        "KillInRange", "ConditionAction", "ChatCommand", "SelectString", "SelectYesno", "ForceAttack", "Target", "AutoMoveFor", "Jump",
        "SelectJournalResult", "Action", "BLULoad", "VariantVote", "DisableBMModule",
        "PausePandora",                                                   // does nothing in AutoDuty either
    };

    private static readonly HashSet<string> KnownWaits = new(StringComparer.OrdinalIgnoreCase)
        { "Combat", "OOC", "IsReady", "Ready", "IsOccupied", "IsOcupied", "ConditionFlag", "Addon" };

    public const uint Sastasha = 1036, Xelphatol = 1113, Castrum = 1043, Praetorium = 1044, MerchantsTale = 1315;

    /// <summary>Castrum Meridianum and The Praetorium: the only dungeons whose cutscenes the game won't let you skip.</summary>
    public static bool LongCutscenes(uint territory) => territory is Castrum or Praetorium;

    /// <summary>The ways through The Merchant's Tale that can be chosen, with the boss each ends at.</summary>
    public static readonly (int Path, string Boss)[] VariantPaths =
        [(1, "Pari of Plenty"), (2, "Pari of Plenty"), (3, "Pari of Plenty"), (4, "Pari of Plenty"),
         (5, "Darya the Sea-maid"), (6, "Darya the Sea-maid"), (7, "Darya the Sea-maid"), (8, "Darya the Sea-maid"),
         (9, "Lone Swordmaster"), (10, "Lone Swordmaster"), (11, "Lone Swordmaster"), (12, "Lone Swordmaster"), (13, "Deadly Dandan")];

    /// <summary>The way being taken, set when a route starts.</summary>
    public static int VariantPath { get; set; } = 1;

    /// <summary>The step belongs to a way you didn't choose.</summary>
    public static bool OnOtherPath(PathStep s) => s.Conditions.Exists(c => Kind(c) == "VariantPath" && !Holds(c));

    /// <summary>A time, a known event, or "point;distance" for getting close to a place.</summary>
    private static bool KnownWait(string[] a) =>
        KnownWaits.Contains(a[0]) || int.TryParse(a[0], out _) ||
        (a.Length == 2 && PathFile.ParsePoint(a[0]) != null && float.TryParse(a[1], NumberStyles.Float, CultureInfo.InvariantCulture, out _));

    public static bool IsMarker(PathStep s) => s.Name.StartsWith("<--") || s.Name is "Revival" || s.Tags.Contains("Comment") || s.Tags.Contains("Revival");

    /// <summary>What's missing to run this step, or null when it's fully supported.</summary>
    public static string? Unsupported(PathStep s, uint territory)
    {
        bool coral = s.Name == "DutySpecificCode" && territory == Sastasha && s.Arg(0) is "1" or "2" or "3";
        bool wind = s.Name == "DutySpecificCode" && territory == Xelphatol && s.Arg(0) is "1" or "2";
        bool armor = s.Name == "DutySpecificCode" && territory == Praetorium && s.Arg(0) is "1" or "2";
        bool special = s.Name == "DutySpecificCode" && territory == MerchantsTale && s.Arg(0) is "1" or "2" && uint.TryParse(s.Arg(1), out _);
        if (!Known.Contains(s.Name) && !coral && !wind && !armor && !special) return s.Name;
        if (s.Name == "Action" && ParseAction(s) == null) return "Action " + s.Arg(0);
        if (s.Name.Equals("WaitFor", StringComparison.OrdinalIgnoreCase) && !KnownWait(s.Arg(0).Split(';'))) return $"WaitFor {s.Arg(0).Split(';')[0]}";
        if (s.Name == "Interactable" && LeadingId(s.Arg(0)) == 0) return "Interactable by name";
        if (s.Name == "ModifyIndex" && !int.TryParse(s.Arg(0), out _)) return "ModifyIndex";
        if (s.Name == "ConditionAction" && ParseConditionAction(s) == null) return "ConditionAction";
        foreach (var c in s.Conditions.Concat(s.While).Concat(s.Until)) if (UnsupportedCondition(c) is { } w) return w;
        return null;
    }

    internal static string Kind(JsonElement c)
    {
        var t = c.GetProperty("$type").GetString() ?? "";
        t = t.Split(',')[0];
        return t[(t.LastIndexOf('.') + 1)..].Replace("PathActionCondition", "");
    }

    private static string? UnsupportedCondition(JsonElement c)
    {
        var k = Kind(c);
        switch (k)
        {
            case "Or" or "And": return c.GetProperty("conditions").EnumerateArray().Select(UnsupportedCondition).FirstOrDefault(x => x != null);
            case "Not": return UnsupportedCondition(c.GetProperty("condition"));
            case "ConditionFlag": return Enum.TryParse<ConditionFlag>(c.GetProperty("flag").ToString(), out _) ? null : "condition flag " + c.GetProperty("flag");
            case "ObjectData": return c.GetProperty("property").ToString() is "IsTargetable" or "NamePlateIconId" or "EventState" ? null : "object " + c.GetProperty("property");
            case "Job": return c.GetProperty("job").ToString().Split(',', StringSplitOptions.TrimEntries).All(j => Roles.Contains(j)) ? null : "job conditions";
            case "Collision": return Enum.TryParse<InstanceType>(c.GetProperty("type").ToString(), out _) ? null : "collision " + c.GetProperty("type");
            case "ActionStatus": return Enum.TryParse<ActionType>(c.GetProperty("type").ToString(), out _) ? null : "action status " + c.GetProperty("type");
            case "Distance" or "ItemCount" or "ToDo" or "VariantPath": return null;
            default: return k + " condition";
        }
    }

    private static readonly HashSet<string> Roles = ["Tanks", "Healers", "DPS", "Melee", "Aiming", "Casters", "Maiming", "Scouting", "Samurai", "Monk", "Blue_Mage"];

    public static bool InRole(string role)
    {
        uint job = Services.PlayerState.ClassJob.RowId;
        bool tank = job is 1 or 3 or 19 or 21 or 32 or 37, healer = job is 6 or 24 or 28 or 33 or 40;
        bool ranged = job is 5 or 23 or 31 or 38, caster = job is 7 or 25 or 26 or 27 or 35 or 36 or 42;
        return role switch
        {
            "Tanks" => tank, "Healers" => healer, "Aiming" => ranged, "Casters" => caster,
            "DPS" => !tank && !healer, "Melee" => !tank && !healer && !ranged && !caster,
            "Maiming" => job is 4 or 22 or 39, "Scouting" => job is 29 or 30 or 41, "Samurai" => job == 34,
            "Monk" => job is 2 or 20, "Blue_Mage" => job == 36, _ => false,
        };
    }

    public static bool Holds(PathStep s) => s.Conditions.All(Holds);

    /// <summary>Whether a step that was just done has to be done again.</summary>
    public static bool Again(PathStep s) =>
        s.While.Count + s.Until.Count > 0 && s.While.All(Holds) && (s.Until.Count == 0 || !s.Until.All(Holds));

    public static (ActionType Type, uint Id)? ParseAction(PathStep s) =>
        Enum.TryParse<ActionType>(s.Arg(0), true, out var t) && uint.TryParse(s.Arg(1), out var id) ? (t, id) : null;

    /// <summary>How far along one of the duty's objectives is.</summary>
    private static unsafe int Objective(int index)
    {
        var d = FFXIVClientStructs.FFXIV.Client.Game.Event.EventFramework.Instance()->GetInstanceContentDirector();
        if (d == null || index < 0 || index >= d->DirectorTodos.Count) return 0;
        var t = d->DirectorTodos[index];
        return t.Complete ? Math.Max(1, Math.Max(t.NeededCount, t.CurrentCount)) : t.CurrentCount;
    }

    private static unsafe bool Holds(JsonElement c)
    {
        switch (Kind(c))
        {
            case "Or": return c.GetProperty("conditions").EnumerateArray().Any(Holds);
            case "And": return c.GetProperty("conditions").GetArrayLength() > 0 && c.GetProperty("conditions").EnumerateArray().All(Holds);
            case "Not": return !Holds(c.GetProperty("condition"));
            case "Collision": return Enum.TryParse<InstanceType>(c.GetProperty("type").ToString(), out var kind) && Blocks(kind, c.GetProperty("id").GetUInt64());
            case "ConditionFlag": return Enum.TryParse<ConditionFlag>(c.GetProperty("flag").ToString(), out var f) && Services.Condition[f];
            case "VariantPath": return c.GetProperty("pathIndices").EnumerateArray().Any(i => i.GetInt32() == VariantPath);
            case "ActionStatus":
                return Enum.TryParse<ActionType>(c.GetProperty("type").ToString(), out var at) &&
                    ActionManager.Instance()->GetActionStatus(at, c.GetProperty("id").GetUInt32()) == c.GetProperty("statusCode").GetUInt32();
            case "Job": return c.GetProperty("job").ToString().Split(',', StringSplitOptions.TrimEntries).Any(InRole);
            case "ToDo": return Compare(Objective(c.GetProperty("index").GetInt32()), c.GetProperty("operatorValue").ToString(), c.GetProperty("count").GetInt32());
            case "ItemCount":
                return Compare(InventoryManager.Instance()->GetInventoryItemCount(c.GetProperty("itemId").GetUInt32()),
                    c.GetProperty("operatorValue").ToString(), c.GetProperty("quantity").GetInt32());
            case "ObjectData":
                return ObjectIs(c.GetProperty("baseId").GetUInt32(), c.GetProperty("property").ToString(), c.GetProperty("value").GetInt32());
            case "Distance":
                var a = Place(c, "origin"); var b = Place(c, "target");
                return a is { } x && b is { } y && Compare(Vector3.Distance(x, y), c.GetProperty("operatorValue").ToString(), c.GetProperty("distance").GetSingle());
            default: return false;
        }
    }

    /// <summary>Whether an invisible wall of the map is up. One that isn't there doesn't block anything.</summary>
    private static unsafe bool Blocks(InstanceType type, ulong id)
    {
        var world = LayoutWorld.Instance();
        if (world == null) return false;
        var wall = In(world->ActiveLayout);
        if (wall == null) wall = In(world->GlobalLayout);
        return wall != null && wall->IsColliderActive();

        ILayoutInstance* In(LayoutManager* m) =>
            m != null && m->InstancesByType.TryGetValue(type, out var all, false) && all.Value != null && all.Value->TryGetValue(id, out var one, false) ? one.Value : null;
    }

    private static Vector3? Place(JsonElement c, string which)
    {
        switch (c.GetProperty(which).ToString())
        {
            case "Player": return GameUi.Position;
            case "Object": return GameUi.Find(c.GetProperty(which + "Id").GetUInt32())?.Position;
            default:
                var l = c.GetProperty(which + "Loc");
                return new Vector3(l.GetProperty("X").GetSingle(), l.GetProperty("Y").GetSingle(), l.GetProperty("Z").GetSingle());
        }
    }

    private static bool ObjectIs(uint id, string property, int value)
    {
        var o = GameUi.Find(id);
        if (property == "IsTargetable") return (o?.IsTargetable ?? false) == (value != 0);
        return o != null && (property == "EventState" ? GameUi.EventState(o) : GameUi.NamePlateIcon(o)) == value;
    }

    private static bool Compare(float a, string op, float b) => op switch
    {
        "<" => a < b, "<=" => a <= b, ">" => a > b, ">=" => a >= b, "!=" => Math.Abs(a - b) > 0.001f, _ => Math.Abs(a - b) <= 0.001f,
    };

    // ---------------- ConditionAction: "condition;args" then "ModifyIndex;±n" (two arguments, or one joined by &) ----------------

    public static (Func<bool> When, string Jump)? ParseConditionAction(PathStep s)
    {
        var parts = s.Args.Count >= 2 && s.Arg(1).Length > 0 ? [s.Arg(0), s.Arg(1)] : s.Arg(0).Split('&');
        if (parts.Length != 2) return null;
        var then = parts[1].Split(';');
        if (then.Length != 2 || then[0] != "ModifyIndex" || !int.TryParse(then[1], out _)) return null;
        var c = parts[0].Split(';');
        Func<bool>? when = null;
        switch (c[0])
        {
            case "ObjectData" when c.Length == 4 && uint.TryParse(c[1], out var id):
                int want = c[3].ToLowerInvariant() switch { "true" => 1, "false" => 0, var n => int.TryParse(n, out var v) ? v : -1 };
                if (want >= 0 && c[2] is "IsTargetable" or "NamePlateIconId") when = () => ObjectIs(id, c[2], want);
                break;
            case "ObjectSpawned" when c.Length >= 2 && uint.TryParse(c[1], out var id):
                bool spawned = c.Length < 3 || c[2].Equals("true", StringComparison.OrdinalIgnoreCase);
                when = () => GameUi.Find(id) != null == spawned;
                break;
            case "ObjectDistanceToPoint" when c.Length == 5 && uint.TryParse(c[1], out var id) && PathFile.ParsePoint(c[2]) is { } to && Num(c[4], out var d):
                when = () => GameUi.Find(id) is { } o && Compare(Vector3.Distance(o.Position, to), c[3], d);
                break;
            case "GetDistanceToPlayer" when c.Length == 4 && PathFile.ParsePoint(c[1]) is { } to && Num(c[3], out var d):
                when = () => Compare(Vector3.Distance(GameUi.Position, to), c[2], d);
                break;
        }
        return when == null ? null : (when, then[1]);
        static bool Num(string t, out float f) => float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out f);
    }

    /// <summary>"+3" and "-2" count from the current step; a plain number is an absolute step.</summary>
    public static int Jump(int index, string by) => by[0] is '+' or '-' ? index + int.Parse(by) : int.Parse(by);

    /// <summary>The object ID an argument starts with ("2000216 (Switch)"), or 0.</summary>
    public static uint LeadingId(string s) => uint.TryParse(new string(s.TakeWhile(char.IsDigit).ToArray()), out var id) ? id : 0;
}
