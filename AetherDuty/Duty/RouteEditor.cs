using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;

namespace AetherDuty.Duty;

/// <summary>The route of your own that's open for editing. Changes are saved by themselves; Undo takes them back.</summary>
public sealed class RouteEditor(Catalog catalog)
{
    private readonly Stack<List<PathStep>> undo = new();
    private JsonElement? meta;
    private string fileName = "";
    private long saveAt, lastReplace;
    private int lastReplaced = -1;

    public bool IsOpen => fileName.Length > 0;
    public uint Territory { get; private set; }
    public string Name { get; private set; } = "";
    public List<PathStep> Steps { get; private set; } = [];
    /// <summary>The step whose details are shown, or -1. New steps go after it.</summary>
    public int Selected { get; set; } = -1;
    public bool CanUndo => undo.Count > 0;
    /// <summary>Why the last save failed, or empty.</summary>
    public string Error { get; private set; } = "";

    public PathFile? File => catalog.Own.Find(p => p.FileName == fileName);

    // ---------------- opening ----------------

    public void Open(PathFile own)
    {
        Close();
        (Territory, Name, Steps, meta, fileName) = (own.Territory, own.Label, [.. own.Steps], own.Meta, own.FileName);
    }

    /// <summary>Makes a route of your own, empty or as a copy, and opens it.</summary>
    public void Create(uint territory, string name, PathFile? from = null) => Create(territory, name, from?.Steps ?? [], from?.Meta);

    private void Create(uint territory, string name, List<PathStep> steps, JsonElement? m)
    {
        Close();
        (Territory, Steps, meta) = (territory, [.. steps], m);
        fileName = FreeName(name);
        Name = LabelOf(fileName);
        Save();
    }

    public void Close()
    {
        if (saveAt != 0) Save();
        undo.Clear();
        (fileName, Name, Steps, Selected, Error, lastReplaced) = ("", "", [], -1, "", -1);
    }

    /// <summary>A name that's safe for a file and not taken by another of your routes.</summary>
    private string FreeName(string name, string current = "")
    {
        var clean = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? ' ' : c)).Trim().TrimEnd('.');
        while (clean.Contains("  ")) clean = clean.Replace("  ", " ");
        if (clean.Length == 0) clean = "My route";
        if (clean.Length > 80) clean = clean[..80].Trim();
        for (int n = 1; ; n++)
        {
            var f = $"({Territory}) {clean}{(n == 1 ? "" : $" {n}")}.json";
            if (f.Equals(current, StringComparison.OrdinalIgnoreCase) || !System.IO.File.Exists(Path.Combine(Catalog.OwnFolder, f))) return f;
        }
    }

    private static string LabelOf(string file) => Path.GetFileNameWithoutExtension(file)[(file.IndexOf(')') + 2)..];

    public void Rename(string name)
    {
        var to = FreeName(name, fileName);
        if (to == fileName) return;
        try
        {
            Save();
            System.IO.File.Move(Path.Combine(Catalog.OwnFolder, fileName), Path.Combine(Catalog.OwnFolder, to));
        }
        catch (Exception ex) { Error = "Couldn't rename the route: " + ex.Message; return; }
        catalog.Renamed(fileName, to, Current(to));
        (fileName, Name) = (to, LabelOf(to));
    }

    public void Delete()
    {
        try { System.IO.File.Delete(Path.Combine(Catalog.OwnFolder, fileName)); }
        catch (Exception ex) { Error = "Couldn't delete the route: " + ex.Message; return; }
        catalog.Remove(fileName);
        saveAt = 0;
        Close();
    }

    // ---------------- saving ----------------

    private PathFile Current(string file) => PathFile.Of(file, Territory, [.. Steps], meta, own: true);

    public void Tick()
    {
        if (saveAt != 0 && Environment.TickCount64 > saveAt) Save();
    }

    public void Save()
    {
        if (!IsOpen) return;
        saveAt = 0;
        var now = Current(fileName);
        try
        {
            Directory.CreateDirectory(Catalog.OwnFolder);
            // Written next to it first, so a crash can't leave half a route behind.
            var path = Path.Combine(Catalog.OwnFolder, fileName);
            System.IO.File.WriteAllText(path + ".tmp", now.ToJson());
            System.IO.File.Move(path + ".tmp", path, true);
            Error = "";
        }
        catch (Exception ex)
        {
            Error = "Couldn't save the route: " + ex.Message;
            RunLog.Add(ex, "Saving a route failed");
        }
        catalog.Put(now);
    }

    public string Share() => PathFile.Of(fileName, Territory, Steps, meta, own: true).ToJson(Name);

    /// <summary>Opens a copied route. Returns why that didn't work, or null.</summary>
    public string? Import(string text, uint territory)
    {
        try
        {
            var (t, name, file) = PathFile.FromShared(text);
            if (t == 0) t = territory;
            if (t == 0) return "The copied route doesn't say which duty it's for. Go into that duty, or pick it, and try again";
            Create(t, name.Length > 0 ? name : "Copied route", file.Steps, file.Meta);
            return null;
        }
        catch (Exception ex)
        {
            Services.Log.Debug("Import: " + ex.Message);
            return "There's no route on the clipboard";
        }
    }

    // ---------------- changing ----------------

    private void Change(List<PathStep> to)
    {
        undo.Push(Steps);
        Steps = to;
        lastReplaced = -1;
        saveAt = Environment.TickCount64 + 800;
    }

    public void Undo()
    {
        if (!undo.TryPop(out var before)) return;
        Steps = before;
        Selected = Math.Min(Selected, Steps.Count - 1);
        lastReplaced = -1;
        saveAt = Environment.TickCount64 + 800;
    }

    /// <summary>Adds a step after the selected one, or at the end, and selects nothing else: the next one follows it.</summary>
    public void Add(PathStep s)
    {
        int at = Selected >= 0 && Selected < Steps.Count ? Selected + 1 : Steps.Count;
        var order = Enumerable.Range(0, Steps.Count).ToList();
        order.Insert(at, -1);
        Change(Reorder(Steps, order, s));
        if (Selected >= 0) Selected = at;
    }

    public void Remove(int i)
    {
        var order = Enumerable.Range(0, Steps.Count).ToList();
        order.RemoveAt(i);
        Change(Reorder(Steps, order));
        Selected = Math.Min(i, Steps.Count - 1);
    }

    public void Move(int i, int by)
    {
        int to = i + by;
        if (to < 0 || to >= Steps.Count) return;
        var order = Enumerable.Range(0, Steps.Count).ToList();
        (order[i], order[to]) = (order[to], order[i]);
        Change(Reorder(Steps, order));
        Selected = to;
    }

    public void Replace(int i, PathStep s)
    {
        // Holding down a + button is one change, not fifty.
        bool same = lastReplaced == i && Environment.TickCount64 - lastReplace < 1000;
        var to = Steps.ToList();
        to[i] = s;
        if (same) { Steps = to; saveAt = Environment.TickCount64 + 800; }
        else Change(to);
        (lastReplaced, lastReplace) = (i, Environment.TickCount64);
    }

    // ---------------- keeping jumps right ----------------

    /// <summary>Where a step jumps to, as a step's index, or -1 when it doesn't jump.</summary>
    public static int Target(PathStep s, int at) => JumpText(s) is { Length: > 0 } j && int.TryParse(j, out _) ? PathRules.Jump(at, j) : -1;

    private static string? JumpText(PathStep s)
    {
        if (s.Name == "ModifyIndex") return s.Arg(0);
        if (s.Name != "ConditionAction" || s.Args.Count == 0) return null;
        var last = s.Args.FindLast(a => a.Contains("ModifyIndex;"));
        return last?[(last.LastIndexOf(';') + 1)..].Trim();
    }

    public static PathStep JumpTo(PathStep s, int at, int target)
    {
        var old = JumpText(s)!;
        var now = old.Length == 0 || old[0] is '+' or '-' ? (target >= at ? "+" : "-") + Math.Abs(target - at) : target.ToString();
        if (s.Name == "ModifyIndex") return s with { Args = [now] };
        int i = s.Args.FindLastIndex(a => a.Contains("ModifyIndex;"));
        var args = s.Args.ToList();
        args[i] = args[i][..(args[i].LastIndexOf(';') + 1)] + now;
        return s with { Args = args };
    }

    /// <summary>
    /// Puts steps in a new order, where each number is the step's old place and -1 is the added one. Steps that jump to
    /// another step keep jumping to that same step; when it's gone, to the closest one on the same side.
    /// </summary>
    public static List<PathStep> Reorder(List<PathStep> old, List<int> order, PathStep? added = null)
    {
        var place = new Dictionary<int, int>();
        for (int i = 0; i < order.Count; i++) if (order[i] >= 0) place[order[i]] = i;
        place[old.Count] = order.Count;
        var res = new List<PathStep>();
        for (int i = 0; i < order.Count; i++)
        {
            if (order[i] < 0) { res.Add(added!); continue; }
            var s = old[order[i]];
            int to = Target(s, order[i]);
            if (to >= 0 && to <= old.Count)
            {
                bool back = to < order[i];
                int t = to;
                while (!place.ContainsKey(t) && t > 0 && back) t--;
                while (!place.ContainsKey(t)) t++;
                int now = place[t];
                if (now == i && to != order[i]) now = i + 1;             // never left jumping to itself
                if (now != Target(s, i)) s = JumpTo(s, i, now);
            }
            res.Add(s);
        }
        return res;
    }

    // ---------------- new steps ----------------

    public static PathStep Step(string name, Vector3 at = default, string arg = "", string note = "") =>
        new(name, new(StringComparer.OrdinalIgnoreCase), at, [arg], [], note);
}
