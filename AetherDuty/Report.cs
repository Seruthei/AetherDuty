using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using AetherDuty.Duty;
using AetherDuty.Game;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;

namespace AetherDuty;

/// <summary>Puts together what's needed to find out what went wrong, without saying who it happened to.</summary>
public static class Report
{
    private const string Issues = "https://github.com/Seruthei/AetherDuty/issues/new";
    /// <summary>#duty-discussion on the Aether Plugins server. Only opens for members.</summary>
    public const string Discussion = "https://discord.com/channels/1579641844877369460/1579643776404562050";
    /// <summary>GitHub takes 65,536 characters in a post.</summary>
    private const int Longest = 58_000;
    /// <summary>GitHub refuses longer links, and signing in first makes them longer still.</summary>
    private const int LongestLink = 4500;

    private static readonly string[] Related = ["vnavmesh", "BossMod", "BossModReborn", "WrathCombo", "Lifestream", "AutoRetainer", "AutoDuty", "RotationSolver", "PandorasBox", "YesAlready", "TextAdvance", "SkipCutscene", "LazyLoot", "Gearsetter", "Stylist", "Knightshopper", "GlamourLog", "AutoSeller", "AetherMarket"];

    private static string Version => typeof(Report).Assembly.GetName().Version?.ToString(3) ?? "?";

    // ---------------- what it looked like when it happened ----------------

    /// <summary>Writes the situation into the log. Reports are often made later, when you've already left.</summary>
    internal static void Capture(DutyInfo? duty, PathRunner? runner)
    {
        try
        {
            var me = GameUi.Position;
            static string At(Vector3 p) => FormattableString.Invariant($"{p.X:0.0}, {p.Y:0.0}, {p.Z:0.0}");
            void Line(string s) => RunLog.Add("  " + s, LogKind.Detail);
            Line($"Duty: {duty?.Name ?? "none"} ({duty?.Id}), territory {Services.ClientState.TerritoryType}, at {At(me)}");
            Line("State: " + string.Join(", ", Enum.GetValues<ConditionFlag>().Distinct().Where(f => f != ConditionFlag.None && Services.Condition[f])));
            Line($"vnavmesh ready: {Ipc.NavReady}, moving: {Ipc.Moving}. BossMod preset: {(Presets.IsOurs(Ipc.ActivePreset()) ? Ipc.ActivePreset() : "not AetherDuty's")}");
            if (runner != null)
            {
                Line($"Route: {runner.Route.Label}, {runner.Route.File.FileName}, {runner.Mode}, deaths {runner.Deaths}");
                for (int i = Math.Max(0, runner.Index - 4); i < Math.Min(runner.Steps.Count, runner.Index + 4); i++)
                {
                    var s = runner.Steps[i];
                    bool command = s.Name.Equals("ChatCommand", StringComparison.OrdinalIgnoreCase);
                    Line($"{(i == runner.Index ? ">" : " ")} {i + 1} {s.Name} [{(command ? Privacy.Command(s.Arg(0)) : string.Join("|", s.Args))}] {(s.HasPosition ? "at " + At(s.Position) : "")} {StepKind.When(s)}");
                }
            }
            // Only the game's own: players, pets and companions have names people chose.
            foreach (var o in Services.ObjectTable
                .Where(o => o.ObjectKind is ObjectKind.EventObj or ObjectKind.EventNpc or ObjectKind.Treasure || (o is IBattleNpc n && n.BattleNpcKind == BattleNpcSubKind.Combatant))
                .Select(o => (Object: o, Far: Vector3.Distance(o.Position, me))).Where(o => o.Far < 40).OrderBy(o => o.Far).Take(12))
                Line($"Nearby: {o.Object.ObjectKind} {o.Object.BaseId} {o.Object.Name.TextValue}, {o.Far:0.0} yalms, {(o.Object.IsTargetable ? "targetable" : "not targetable")}{(o.Object.IsDead ? ", dead" : "")}");
        }
        catch (Exception ex) { RunLog.Add(ex, "Writing down the situation failed"); }
    }

    // ---------------- the report ----------------

    public static string Summary(Configuration cfg, Session session, Catalog catalog)
    {
        var s = new StringBuilder();
        var pi = Services.PluginInterface;
        s.AppendLine($"AetherDuty {Version}{(pi.IsDev ? " (own build)" : "")}, Dalamud {typeof(Dalamud.Plugin.IDalamudPluginInterface).Assembly.GetName().Version}, {Services.ClientState.ClientLanguage}{(Dalamud.Utility.Util.IsWine() ? ", Wine" : "")}");
        s.AppendLine("Plugins: " + string.Join(", ", pi.InstalledPlugins.Where(p => Related.Contains(p.InternalName, StringComparer.OrdinalIgnoreCase)).Select(p => $"{p.InternalName} {p.Version}{(p.IsLoaded ? "" : " (off)")}").Distinct()));
        if (Services.PlayerState.IsLoaded) s.AppendLine($"Job: {Services.PlayerState.ClassJob.ValueNullable?.Abbreviation.ExtractText()} {Services.PlayerState.Level}, item level {Inventory.EquippedItemLevel()}, party of {Party.Size}");
        var d = session.Current ?? (cfg.Mode == PlayMode.OneDuty ? catalog.Selected : null);
        s.AppendLine($"Running: {cfg.Mode}, {d?.Name ?? "no duty"}, {(cfg.Mode == PlayMode.OneDuty ? cfg.Entry : "")}, route: {(d == null ? "" : catalog.RouteFor(d)?.Label)}");
        s.AppendLine("Status: " + (session.PauseReason.Length > 0 ? "Paused: " + session.PauseReason : session.Status));
        if (d != null && catalog.RouteFor(d) is { } route && session.Trouble.Worst(3, route.File.FileName) is { Count: > 0 } worst)
            s.AppendLine($"Trouble on this route before, in {session.Trouble.Runs.GetValueOrDefault(route.File.FileName)} runs: " + string.Join("; ", worst.Select(w => $"step {w.Step + 1} {w.Name}: {w.Counts}")));
        s.AppendLine("Changed settings: " + Settings(cfg));
        return Privacy.Clean(s.ToString().TrimEnd());
    }

    /// <summary>Only switches and numbers. Anything typed in could be personal, so it just says whether it's filled in.</summary>
    public static string Settings(Configuration cfg)
    {
        var usual = new Configuration();
        var res = new List<string>();
        foreach (var p in typeof(Configuration).GetProperties().Where(p => p.CanWrite && p.Name is not (nameof(Configuration.SelectedDuty) or nameof(Configuration.Version))))
        {
            object? now = p.GetValue(cfg), was = p.GetValue(usual);
            if (now is string t) { if (t.Length > 0) res.Add($"{p.Name} filled in"); }
            else if (now is bool or int or uint or float or Enum) { if (!now.Equals(was)) res.Add(FormattableString.Invariant($"{p.Name} {now}")); }
            else if (now is System.Collections.IEnumerable e && e.Cast<object>().Count() is > 0 and var n) res.Add($"{p.Name} {n}");
        }
        return res.Count > 0 ? string.Join(", ", res) : "none";
    }

    /// <summary>One run's own report: what went wrong in it, and the log from its start.</summary>
    /// <returns>And whether all of the run's log fitted.</returns>
    public static (string Text, bool Whole) ForRun(Incident run, string summary, DateTime began)
    {
        var head = Privacy.Clean($"{run.Duty}, {run.Time:yyyy-MM-dd HH:mm}\nWhat went wrong:\n" + string.Join("\n", run.Events.Select(e => "- " + e)) + (run.Outcome.Length > 0 ? "\nHow it ended: " + run.Outcome : "")) + "\n\n" + summary;
        var log = Log(Longest - head.Length, out bool whole, since: began);
        return ($"{head}\n\nLog of this run:\n{log}".Replace("```", "'''"), whole);
    }

    /// <summary>The newest lines that fit, oldest first.</summary>
    public static string Log(int room, LogKind least = LogKind.Detail) => Log(room, out _, least);

    private static string Log(int room, out bool whole, LogKind least = LogKind.Detail, DateTime since = default)
    {
        var res = new List<string>();
        whole = true;
        foreach (var l in Enumerable.Reverse(RunLog.Lines).Where(l => l.Kind >= least && l.Time >= since))
        {
            var line = Privacy.Clean($"{l.Time:MM-dd HH:mm:ss} {(l.Kind >= LogKind.Warning ? l.Kind.ToString().ToUpperInvariant() + " " : "")}{l.Text}");
            if ((room -= line.Length + 1) < 0) { whole = false; break; }
            res.Add(line);
        }
        res.Reverse();
        return string.Join("\n", res);
    }

    public static string Full(string summary)
    {
        // Nothing in the log may end the block it's shown in.
        static string Safe(string s) => s.Replace("```", "'''");
        return $"{Safe(summary)}\n\nLog:\n{Safe(Log(Longest - summary.Length))}";
    }

    /// <summary>As it goes on the clipboard: folded up, so the post stays readable.</summary>
    public static string Folded(string full, string description = "") => (description.Trim().Length > 150 ? Privacy.Clean(description.Trim()) + "\n\n" : "") + $"<details><summary>AetherDuty report</summary>\n\n```\n{full}\n```\n\n</details>\n";

    /// <summary>A new GitHub post with the description, the main facts and the latest lines filled in. The whole log doesn't fit in a link.</summary>
    public static string Link(string description, string summary, string status)
    {
        description = Privacy.Clean(description.Trim());
        var title = (description.Length > 0 ? description.Split('\n')[0] : status).Trim();
        if (title.Length > 70) title = title[..70] + "...";
        string Url(string tail, int most = 1200)
        {
            var what = description.Length > most ? description[..most] + "... (the rest is in the full report)" : description.Length > 0 ? description : "(What were you doing, and what went wrong?)";
            var body = $"**What went wrong**\n{what}\n\n**Full report**\nClick on the next line and press Ctrl+V:\n\n\n\n**Summary**\n```\n{summary.Replace("```", "'''")}\n{tail.Replace("```", "'''")}\n```\n";
            return $"{Issues}?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body)}";
        }
        for (int room = 1500; room > 0; room -= 250)
            if (Url(Log(room, LogKind.Warning)) is { Length: <= LongestLink } u) return u;
        // Letters outside the Latin alphabet take up to nine characters each in a link.
        foreach (int most in new[] { 1200, 400, 150 })
            if (Url("", most) is { Length: <= LongestLink } u) return u;
        return Issues;
    }

    /// <summary>As plain text, for anywhere that isn't GitHub.</summary>
    public static string Plain(string description, string full) => (description.Trim().Length > 0 ? Privacy.Clean(description.Trim()) + "\n\n" : "") + full;

    /// <summary>Saves it as a file, for sending it some other way. Returns its path.</summary>
    public static string Save(string description, string full)
    {
        var folder = Path.Combine(Services.PluginInterface.GetPluginConfigDirectory(), "Reports");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"AetherDuty report {DateTime.Now:yyyy-MM-dd HH.mm.ss}.txt");
        File.WriteAllText(path, Plain(description, full));
        return path;
    }
}
