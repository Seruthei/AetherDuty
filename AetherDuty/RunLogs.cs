using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace AetherDuty;

/// <summary>One run's log, as listed on the Log page.</summary>
public sealed record KeptLog(string File, DateTime Time, string Duty);

/// <summary>
/// Every run's log in a file of its own, for a week. Problems are often only reported after more runs, when the log itself has
/// moved on. Written line by line, so it's also there after a crash. Names and folders are already taken out by then.
/// </summary>
public static class RunLogs
{
    public const int Days = 7;
    /// <summary>Far more than a run needs, so something that keeps going wrong can't fill the disk.</summary>
    private const int Biggest = 2_000_000;
    private const string Stamp = "yyyy-MM-dd HH.mm.ss", Result = "Result: ", Issue = "Issue: ";
    private static readonly object gate = new();
    private static readonly Dictionary<string, (string Result, List<string> Issues)> known = [];
    private static StreamWriter? writer;
    private static int written;
    private static bool hasResult;

    private static string Folder => Path.Combine(Services.PluginInterface.GetPluginConfigDirectory(), "Runs");

    /// <summary>The file being written to, or null between runs.</summary>
    public static string? Current { get; private set; }

    /// <param name="about">Version, plugins and settings, as they are for this run.</param>
    public static void Begin(string duty, string about)
    {
        lock (gate)
        {
            Close();
            try
            {
                Directory.CreateDirectory(Folder);
                Tidy(DateTime.Now);
                var name = $"{DateTime.Now.ToString(Stamp, CultureInfo.InvariantCulture)} {string.Concat(duty.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? ' ' : c))}";
                var path = Path.Combine(Folder, name + ".txt");
                for (int n = 2; File.Exists(path); n++) path = Path.Combine(Folder, $"{name} ({n}).txt");
                writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
                (Current, written, hasResult) = (path, 0, false);
                Write($"{duty}, {DateTime.Now:yyyy-MM-dd HH:mm}\n{about}\n\nLog of this run:");
            }
            catch (Exception ex) { Close(); Services.Log.Warning("This run's log can't be kept: " + ex.Message); }
        }
    }

    /// <summary>Called for every line of the log.</summary>
    public static void Add(DateTime time, LogKind kind, string text)
    {
        lock (gate)
            if (writer != null) Write($"{time.ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} {(kind >= LogKind.Warning ? kind.ToString().ToUpperInvariant() + " " : "")}{text}");
    }

    private static void Write(string text)
    {
        if (writer == null || written > Biggest) return;
        try
        {
            writer.WriteLine(text);
            written += text.Length;
            if (written > Biggest) writer.WriteLine("The rest was left out: this log got too long.");
        }
        catch (Exception ex) { Close(); Services.Log.Warning("This run's log can't be written any more: " + ex.Message); }
    }

    /// <summary>How the run went. What's said last counts, since something can still go wrong on the way to the next one.</summary>
    public static void Ended(string how)
    {
        lock (gate)
        {
            if (writer == null) return;
            hasResult = true;
            written = Math.Min(written, Biggest);                        // always fits
            Write(Result + Privacy.Clean(how).ReplaceLineEndings(" "));
        }
    }

    /// <summary>Something went wrong, even if the run finishes after all.</summary>
    public static void Trouble(string what)
    {
        lock (gate)
        {
            if (writer == null) return;
            written = Math.Min(written, Biggest);
            Write(Issue + Privacy.Clean(what).ReplaceLineEndings(" "));
        }
    }

    /// <summary>The runs are over.</summary>
    /// <param name="problem">Why, if something went wrong.</param>
    public static void End(string? problem = null)
    {
        lock (gate)
        {
            if (problem != null) { Trouble(problem); Ended(problem); }
            else if (!hasResult) Ended("Stopped");
            Close();
        }
    }

    /// <summary>Without saying how it ended, as when the plugin is unloaded in the middle of it.</summary>
    public static void Close()
    {
        lock (gate)
        {
            try { writer?.Dispose(); } catch (IOException) { }
            (writer, Current) = (null, null);
        }
    }

    private static KeptLog? Parse(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name.Length > Stamp.Length && DateTime.TryParseExact(name[..Stamp.Length], Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? new(path, t, name[Stamp.Length..].Trim()) : null;
    }

    /// <summary>Deletes what's older than a week. Only files it named itself.</summary>
    public static void Tidy(DateTime now)
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var f in Directory.GetFiles(Folder, "*.txt"))
                if (Parse(f) is { } l && l.Time < now.AddDays(-Days) && f != Current) File.Delete(f);
        }
        catch (Exception ex) { Services.Log.Warning("Old logs couldn't be deleted: " + ex.Message); }
    }

    /// <summary>Newest first.</summary>
    public static List<KeptLog> All()
    {
        try { return !Directory.Exists(Folder) ? [] : Directory.GetFiles(Folder, "*.txt").Select(Parse).OfType<KeptLog>().Where(l => l.Time >= DateTime.Now.AddDays(-Days)).OrderByDescending(l => l.Time).ThenByDescending(l => l.File).ToList(); }
        catch (Exception ex) { Services.Log.Warning("The kept logs can't be listed: " + ex.Message); return []; }
    }

    /// <summary>The log as it's shared, or null when it's gone.</summary>
    public static string? Read(KeptLog l)
    {
        try
        {
            using var f = new StreamReader(new FileStream(l.File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return f.ReadToEnd();
        }
        catch (Exception ex) { Services.Log.Warning("A kept log can't be read: " + ex.Message); return null; }
    }

    /// <summary>How that run went and what went wrong in it, for the list.</summary>
    public static (string Result, List<string> Issues) About(KeptLog l)
    {
        bool running = l.File == Current;
        if (!running && known.TryGetValue(l.File, out var k)) return k;
        var lines = (Read(l) ?? "").Split('\n');
        var issues = lines.Where(x => x.StartsWith(Issue, StringComparison.Ordinal)).Select(x => x[Issue.Length..].Trim()).Distinct().ToList();
        if (running) return ("Running now", issues);
        var last = lines.LastOrDefault(x => x.StartsWith(Result, StringComparison.Ordinal))?[Result.Length..].Trim();
        if (last == null) issues.Add("The game or AetherDuty closed during this run");
        return known[l.File] = (last ?? "Cut off", issues);
    }

    public static void Clear()
    {
        try { foreach (var l in All().Where(l => l.File != Current)) File.Delete(l.File); }
        catch (Exception ex) { Services.Log.Warning("The kept logs couldn't be deleted: " + ex.Message); }
    }
}