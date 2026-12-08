using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AetherDuty;

/// <summary>Takes out what says who someone is. Reports are posted where anyone can read them.</summary>
public static partial class Privacy
{
    private static volatile string[] names = [];
    private static long next;

    /// <summary>The folder after "Users" or "home" is named after the person.</summary>
    [GeneratedRegex(@"(?<=[\\/](Users|home|Documents and Settings)[\\/]+)[^\\/\r\n""<>|:*?]+", RegexOptions.IgnoreCase)] private static partial Regex PersonalFolder();

    /// <summary>Remembers your characters' names, to take them out. Called every frame, looks every few seconds.</summary>
    public static void Tick()
    {
        if (Environment.TickCount64 < next) return;
        next = Environment.TickCount64 + 2000;
        if (Services.PlayerState.IsLoaded) Know(Services.PlayerState.CharacterName);
    }

    public static void Know(string name)
    {
        if (name.Length > 2 && !names.Contains(name)) names = [.. names, name];
    }

    public static string Clean(string text)
    {
        foreach (var n in names) text = text.Replace(n, "[character]", StringComparison.OrdinalIgnoreCase);
        return PersonalFolder().Replace(text, "[user]");
    }

    /// <summary>"/tell Someone hello" becomes "/tell ...": what comes after a command can be anything.</summary>
    public static string Command(string c)
    {
        c = c.Trim();
        int end = c.IndexOf(' ');
        return end < 0 ? c : c[..end] + " ...";
    }
}
