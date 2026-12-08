using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace AetherDuty.Duty;

/// <summary>Blue Mage spells, by their number in the spellbook.</summary>
internal static class BlueMage
{
    private static List<(uint Id, int Number, string Name, uint Link)>? spells;

    public static List<(uint Id, int Number, string Name, uint Link)> Spells => spells ??= Services.Data.GetExcelSheet<AozAction>()
        .Where(a => a.Action.RowId != 0 && a.Action.ValueNullable != null)
        .Select(a => (a.RowId, (int)(Services.Data.GetExcelSheet<AozActionTransient>().GetRowOrDefault(a.RowId)?.Number ?? 0), a.Action.Value.Name.ExtractText(), a.Action.Value.UnlockLink.RowId))
        .Where(a => a.Item3.Length > 0).OrderBy(a => a.Item2).ToList();

    public static unsafe bool Learned(uint id) => Spells.Find(s => s.Id == id) is { Link: > 0 } spell && UIState.Instance()->IsUnlockLinkUnlockedOrQuestCompleted(spell.Link);
}