using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace AetherDuty.Duty;

/// <summary>One line of the journal.</summary>
/// <param name="Duty">What AetherDuty would run for it, or null.</param>
/// <param name="Why">Why nothing can be run for it, when nothing can.</param>
/// <param name="Done">The duty is done and its sticker is waiting in the journal, or already placed.</param>
public sealed record TailsTask(int Slot, string Label, bool Open, bool Done, DutyInfo? Duty, EntryMode Way, string Why);

/// <summary>Khloe's weekly journal: which of its sixteen duties are still open, and what to run for them.</summary>
public static unsafe class WondrousTails
{
    public static bool HasJournal => PlayerState.Instance() is var p && p != null && p->HasWeeklyBingoJournal && !p->IsWeeklyBingoExpired();
    public static int Stickers => PlayerState.Instance()->WeeklyBingoNumPlacedStickers;

    /// <summary>The sixteen lines, with what would be run for each open one.</summary>
    /// <param name="unsynced">Go in unsynced wherever your level allows it.</param>
    public static List<TailsTask> Tasks(Catalog catalog, bool unsynced)
    {
        var res = new List<TailsTask>();
        if (!HasJournal) return res;
        var p = PlayerState.Instance();
        var sheet = Services.Data.GetExcelSheet<WeeklyBingoOrderData>();
        for (int i = 0; i < 16; i++)
        {
            if (sheet.GetRowOrDefault(p->WeeklyBingoOrderData[i]) is not { } row) continue;
            var state = p->GetWeeklyBingoTaskStatus(i);
            bool open = state == PlayerState.WeeklyBingoTaskStatus.Open;
            var text = row.Text.ValueNullable?.Description.ExtractText() ?? "";
            var all = Candidates(row.Type, row.Data.RowId, text, catalog.Duties);
            var label = row.Type == 0 ? all.FirstOrDefault()?.Name ?? NameOf(row.Data.RowId) : text;
            var (duty, way, why) = open ? Pick(catalog, all, row.Type, unsynced) : (null, default, "");
            res.Add(new TailsTask(i, label, open, state == PlayerState.WeeklyBingoTaskStatus.Claimable, duty, way, why));
        }
        return res;
    }

    private static string NameOf(uint instance) =>
        Services.Data.GetExcelSheet<ContentFinderCondition>().FirstOrDefault(c => c.ContentLinkType == 1 && c.Content.RowId == instance).Name.ExtractText() is { Length: > 0 } n ? n : "A duty AetherDuty doesn't know";

    private static readonly string[] Expansions = ["A Realm Reborn", "Heavensward", "Stormblood", "Shadowbringers", "Endwalker", "Dawntrail"];

    /// <summary>Every duty with a route that counts for a line. The journal says which by a kind, a number and its text.</summary>
    public static List<DutyInfo> Candidates(uint type, uint data, string text, IEnumerable<DutyInfo> duties)
    {
        var levels = Levels(text);
        // Without levels in the text, the number is the highest level.
        bool Level(DutyInfo d) => levels.Count > 0 ? levels.Exists(l => d.Level >= l.From && d.Level <= l.To) : type == 1 ? d.Level == data : type == 2 ? d.Level > data - 9 && d.Level <= data : d.Level <= data;
        bool Is(DutyInfo d, DutyKind kind, bool hard = false) => d.Kind == kind && (d.Difficulty == Difficulty.Normal || hard && d.Difficulty == Difficulty.Hard) && Level(d);
        return type switch
        {
            0 => data == 0 ? [] : duties.Where(d => d.Instance == data).ToList(),          // one duty
            1 or 2 or 5 or 6 => duties.Where(d => Is(d, DutyKind.Dungeon, true)).ToList(), // "Dungeons (Lv. 51-59)", "High-level Dungeons (Lv. 50 & 60)"
            7 => duties.Where(d => Is(d, DutyKind.Trial)).ToList(),
            8 => duties.Where(d => Is(d, DutyKind.AllianceRaid)).ToList(),
            9 => duties.Where(d => Is(d, DutyKind.Raid)).ToList(),
            4 => Named(text, duties),                                                      // a tier of a raid
            _ => [],                                                                       // PvP, treasure maps, deep dungeons
        };
    }

    /// <summary>"Lv. 51-59/61-69" and "Lv. 50 &amp; 60" as ranges. Only what's in the brackets, so a "2" in a name isn't a level.</summary>
    public static List<(int From, int To)> Levels(string text)
    {
        var res = new List<(int, int)>();
        int open = text.IndexOf('(');
        if (open < 0) return res;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text[open..], @"(\d+)(?:\s*-\s*(\d+))?"))
        {
            int from = int.Parse(m.Groups[1].Value);
            res.Add((from, m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : from));
        }
        return res;
    }

    /// <summary>
    /// "Eden's Gate: Resurrection or Descent" is either of two fights, "Asphodelos: First to Fourth Circles" a whole tier,
    /// "Alliance Raids (Heavensward)" an expansion's. The names are all there is to go by.
    /// </summary>
    private static List<DutyInfo> Named(string text, IEnumerable<DutyInfo> duties)
    {
        static bool Has(string name, string part) => part.Length > 0 && name.Contains(part, StringComparison.OrdinalIgnoreCase);
        static string Word(string s) => (s.StartsWith("the ", StringComparison.OrdinalIgnoreCase) ? s[4..] : s).Split(' ')[0];
        var normal = duties.Where(d => d.Difficulty == Difficulty.Normal).ToList();
        if (text.Contains('('))
        {
            int expansion = Array.FindIndex(Expansions, e => Has(text, e));
            return expansion < 0 ? [] : normal.Where(d => d.Kind == DutyKind.AllianceRaid && d.Expansion == expansion).ToList();
        }
        int colon = text.IndexOf(':');
        string series = colon > 0 ? text[..colon].Trim() : "", rest = colon > 0 ? text[(colon + 1)..].Trim() : text.Trim();
        var sides = rest.Split([" or ", " to "], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (sides.Length == 0) return [];
        bool whole = rest.Contains(" to ");
        if (colon < 0 && sides.Length == 1) (series, whole) = (rest, true);                // "Eden's Gate"
        else if (colon < 0)                                                                // "AAC Light-heavyweight M1 or M2"
        {
            int last = sides[0].LastIndexOf(' ');
            if (last < 0) return [];
            (series, sides[0]) = (sides[0][..last], sides[0][(last + 1)..]);
        }
        var raids = normal.Where(d => d.Kind == DutyKind.Raid);
        // "Omega: Deltascape" is "Deltascape V1.0" in the list, without the series.
        if (colon > 0 && sides.Length == 1) return raids.Where(d => Has(d.Name, Word(sides[0]))).ToList();
        return raids.Where(d => Has(d.Name, series.StartsWith("the ", StringComparison.OrdinalIgnoreCase) ? series[4..] : series) && (whole || sides.Any(s => Has(d.Name, Word(s))))).ToList();
    }
    private static (DutyInfo? Duty, EntryMode Way, string Why) Pick(Catalog catalog, List<DutyInfo> all, uint type, bool unsynced)
    {
        if (type == 3) return (null, default, "Not something AetherDuty runs");
        if (all.Count == 0) return (null, default, "There's no route for it");
        // The lowest one is over quickest.
        if (unsynced && all.Where(d => catalog.CanEnter(d, EntryMode.Unsynced)).OrderBy(d => d.Level).FirstOrDefault() is { } quick) return (quick, EntryMode.Unsynced, "");
        // Never with strangers: that's only for when you pick it yourself.
        var alone = all.Where(d => catalog.FitOf(d).Ok && catalog.WayFor(d) != EntryMode.DutyFinder).OrderByDescending(d => catalog.WayFor(d) == EntryMode.Unsynced).ThenByDescending(d => d.Level).FirstOrDefault();
        if (alone != null) return (alone, catalog.WayFor(alone), "");
        if (all.Exists(d => catalog.FitOf(d).Ok)) return (null, default, "Only with other players, through the Duty Finder");
        return (null, default, all.Count == 1 ? catalog.FitOf(all[0]).Why : "None of them can be run on this job right now");
    }

    /// <summary>What to add to the playlist: only as many as the journal still has room for, the quick ones first.</summary>
    public static List<TailsTask> ToRun(List<TailsTask> tasks, int stickers)
    {
        // A finished duty's sticker still has to be placed by hand, so those count as taken.
        int room = Math.Max(0, 9 - stickers - tasks.Count(t => t.Done));
        return tasks.Where(t => t.Open && t.Duty != null).OrderByDescending(t => t.Way == EntryMode.Unsynced).ThenBy(t => t.Duty!.Level).Take(room).ToList();
    }
}
