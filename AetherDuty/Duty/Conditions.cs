using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Lumina.Excel.Sheets;

namespace AetherDuty.Duty;

/// <summary>Conditions in the route builder: making them, in the route files' own format, and saying what they mean.</summary>
internal static class Conditions
{
    public static readonly (string Role, string Label)[] Roles =
        [("Tanks", "You're a tank"), ("Healers", "You're a healer"), ("DPS", "You're a damage dealer"), ("Melee", "You're a melee damage dealer"), ("Aiming", "You're physical ranged"), ("Casters", "You're a caster")];

    private static JsonElement Make(string kind, params (string Key, object Value)[] values)
    {
        var d = new Dictionary<string, object> { ["$type"] = $"AutoDuty.Data.PathActionCondition{kind}, AutoDuty" };
        foreach (var (k, v) in values) d[k] = v;
        return JsonSerializer.SerializeToElement(d);
    }

    public static JsonElement Role(string role) => Make("Job", ("job", role));

    public static JsonElement Usable(uint id, bool usable) => Make("ObjectData", ("baseId", id), ("property", "IsTargetable"), ("value", usable ? 1 : 0));

    public static JsonElement Near(Vector3 place, float yalms, bool near) => Make("Distance",
        ("origin", "Location"), ("originId", 0), ("originLoc", Point(place)), ("target", "Player"), ("targetId", 0), ("targetLoc", Point(default)),
        ("operatorValue", near ? "<" : ">"), ("distance", yalms));

    private static Dictionary<string, float> Point(Vector3 p) => new() { ["X"] = p.X, ["Y"] = p.Y, ["Z"] = p.Z };

    /// <summary>For "you're near a place" conditions: where, how far, and which way round. Null for any other.</summary>
    public static (Vector3 Place, float Yalms, bool Near)? Distance(JsonElement c)
    {
        if (PathRules.Kind(c) != "Distance" || c.GetProperty("origin").ToString() != "Location" || c.GetProperty("target").ToString() != "Player") return null;
        var op = c.GetProperty("operatorValue").ToString();
        if (op is not ("<" or ">")) return null;
        var l = c.GetProperty("originLoc");
        return (new(l.GetProperty("X").GetSingle(), l.GetProperty("Y").GetSingle(), l.GetProperty("Z").GetSingle()), c.GetProperty("distance").GetSingle(), op == "<");
    }

    public static string Describe(JsonElement c)
    {
        var kind = PathRules.Kind(c);
        switch (kind)
        {
            case "Or" or "And": return string.Join(kind == "Or" ? ", or " : ", and ", c.GetProperty("conditions").EnumerateArray().Select(Describe));
            case "Not": return "Not: " + Describe(c.GetProperty("condition"));
            case "Job":
                var job = c.GetProperty("job").ToString();
                return Roles.FirstOrDefault(r => r.Role == job).Label ?? "Your job is one of: " + job.Replace('_', ' ');
            case "ObjectData":
                var name = Name(c.GetProperty("baseId").GetUInt32());
                var value = c.GetProperty("value").ToString();
                return c.GetProperty("property").ToString() == "IsTargetable" ? $"{name} {(value == "0" ? "can't" : "can")} be used" : $"{name}: {c.GetProperty("property")} is {value}";
            case "Distance" when Distance(c) is { } d:
                return $"You're {(d.Near ? "within" : "more than")} {d.Yalms:0.#} yalms {(d.Near ? "of" : "from")} {d.Place.X:0}, {d.Place.Y:0}, {d.Place.Z:0}";
            case "ItemCount":
                return $"You have {c.GetProperty("operatorValue")} {c.GetProperty("quantity")} of {Game.Inventory.Name(c.GetProperty("itemId").GetUInt32())}";
            default:
                return kind + ": " + string.Join(", ", c.EnumerateObject().Where(p => p.Name != "$type").Select(p => $"{p.Name} {p.Value}"));
        }
    }

    private static string Name(uint id)
    {
        var name = id >= 2_000_000 ? Services.Data.GetExcelSheet<EObjName>().GetRowOrDefault(id)?.Singular.ExtractText() : Services.Data.GetExcelSheet<ENpcResident>().GetRowOrDefault(id)?.Singular.ExtractText();
        return string.IsNullOrEmpty(name) ? $"Object {id}" : char.ToUpperInvariant(name[0]) + name[1..];
    }
}
