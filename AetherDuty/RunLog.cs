using System;
using System.Collections.Generic;

namespace AetherDuty;

public enum LogKind { Detail, Info, Warning, Error }

/// <summary>What AetherDuty did lately, for the Log page. Everything also goes to Dalamud's log.</summary>
public static class RunLog
{
    private const int Most = 1000;
    private static readonly List<(DateTime Time, LogKind Kind, string Text)> lines = [];
    public static IReadOnlyList<(DateTime Time, LogKind Kind, string Text)> Lines => lines;

    public static void Add(string text, LogKind kind = LogKind.Info)
    {
        if (lines.Count >= Most) lines.RemoveRange(0, Most / 10);
        lines.Add((DateTime.Now, kind, text));
        if (kind >= LogKind.Warning) Services.Log.Warning(text); else Services.Log.Information(text);
    }

    public static void Clear() => lines.Clear();
}
