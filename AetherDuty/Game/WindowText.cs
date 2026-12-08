using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AetherDuty.Game;

internal static class WindowText
{
    /// <summary>
    /// Which row of a window's list a name is on, counting only rows with one of the known names. -1 if it isn't there.
    /// Read from what the game gave the window, so rows that are scrolled out of sight count too.
    /// </summary>
    public static unsafe int PositionOf(string window, string name, HashSet<string> known)
    {
        var a = GameUi.Get(window);
        if (a == null) return -1;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in a->AtkValuesSpan)
        {
            if ((v.Type & AtkValueType.TypeMask) is not (AtkValueType.String or AtkValueType.ConstString)) continue;
            var text = v.GetValueAsString().Trim();
            if (!known.Contains(text) || !seen.Add(text)) continue;
            if (text.Equals(name, StringComparison.OrdinalIgnoreCase)) return seen.Count - 1;
        }
        return -1;
    }
}
