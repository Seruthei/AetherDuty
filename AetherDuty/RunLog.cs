using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace AetherDuty;

public enum LogKind { Detail, Info, Warning, Error }

/// <summary>
/// What AetherDuty did lately, for the Log page and problem reports. It's also kept in a file, so it's still there after a
/// crash or restart. Everything goes to Dalamud's log too. Names and folders are taken out before anything is kept.
/// </summary>
public static class RunLog
{
    private const int Most = 3000, KeptFromBefore = 1500;
    private const long Biggest = 1_000_000;
    private const string TimeFormat = "yyyy-MM-dd HH:mm:ss";
    private static readonly object gate = new();
    private static readonly List<(DateTime Time, LogKind Kind, string Text)> lines = [];
    private static StreamWriter? file;

    private static string FilePath => Path.Combine(Services.PluginInterface.GetPluginConfigDirectory(), "log.txt");

    /// <summary>A copy, so it can be read while lines are added.</summary>
    public static List<(DateTime Time, LogKind Kind, string Text)> Lines { get { lock (gate) return [.. lines]; } }
    public static int Count { get { lock (gate) return lines.Count; } }

    public static void Add(string text, LogKind kind = LogKind.Info)
    {
        text = Privacy.Clean(text);
        lock (gate)
        {
            if (lines.Count >= Most) lines.RemoveRange(0, Most / 10);
            var line = (Time: DateTime.Now, kind, text);
            lines.Add(line);
            RunLogs.Add(line.Time, kind, text);
            try { file?.WriteLine($"{line.Time.ToString(TimeFormat, CultureInfo.InvariantCulture)}\t{(int)kind}\t{text.Replace("\r", "").Replace("\n", "\\n")}"); }
            catch (Exception ex) { file = null; Services.Log.Warning("The log can't be written to its file any more: " + ex.Message); }
        }
        if (kind >= LogKind.Warning) Services.Log.Warning(text); else Services.Log.Information(text);
    }

    /// <summary>An error with everything needed to find it in the code.</summary>
    public static void Add(Exception ex, string what) => Add($"{what}: {ex}", LogKind.Error);

    public static void Open()
    {
        lock (gate)
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var before = File.ReadLines(FilePath).TakeLast(KeptFromBefore).ToList();
                    foreach (var l in before)
                    {
                        var p = l.Split('\t', 3);
                        if (p.Length == 3 && DateTime.TryParseExact(p[0], TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) && int.TryParse(p[1], out var k) && Enum.IsDefined((LogKind)k))
                            lines.Add((t, (LogKind)k, p[2].Replace("\\n", "\n")));
                    }
                    if (new FileInfo(FilePath).Length > Biggest) File.WriteAllLines(FilePath, before);
                }
                Start(append: true);
            }
            catch (Exception ex) { Services.Log.Warning("The log file can't be used: " + ex.Message); }
        }
    }

    private static void Start(bool append) =>
        file = new StreamWriter(new FileStream(FilePath, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };

    public static void Close()
    {
        lock (gate)
        {
            file?.Dispose();
            file = null;
        }
    }

    public static void Clear()
    {
        lock (gate)
        {
            lines.Clear();
            try { file?.Dispose(); file = null; Start(append: false); }
            catch (Exception ex) { Services.Log.Warning("The log file couldn't be cleared: " + ex.Message); }
        }
    }
}
