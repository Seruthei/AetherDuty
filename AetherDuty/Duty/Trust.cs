using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;

namespace AetherDuty.Duty;

/// <summary>No Trust party can be made for a duty. Leveling tries a lower one instead.</summary>
internal sealed class NoTrustParty(string message) : System.Exception(message);

/// <summary>Duty Support didn't start a dungeon it lists. Leveling tries a lower one instead.</summary>
internal sealed class SupportRefused(string message) : System.Exception(message);

/// <summary>Registering with a Trust party.</summary>
internal static class Trust
{
    private const int Companions = 3;

    internal sealed record Member(byte Index, string Name, int Level, long Exp, long MaxExp);

    private static List<(uint Id, string Name)>? everyone;

    /// <summary>Everyone who can come along somewhere. Some have several entries, one for each role or job.</summary>
    public static List<(uint Id, string Name)> Everyone => everyone ??= Services.Data.GetExcelSheet<DawnGrowMember>()
        .Select(m => (m.RowId, Name: m.Class.ValueNullable?.Name.ExtractText() ?? "")).Where(m => m.Name.Length > 0).DistinctBy(m => m.Name).ToList();

    public static async Task Register(DutyInfo d, Configuration cfg, CancellationToken ct)
    {
        Open(d.Id);
        await Wait.Must(() => GameUi.IsReady("Dawn") && Loaded(), 10_000, "The Trust window didn't open. Check that you've unlocked Trust", ct);
        // It should open on the duty; if not, it's selected the same way as in Duty Support.
        bool shown = await Wait.For(() => Shows(d), 2500, ct);
        foreach (var n in Numbers(d))
        {
            if (shown) break;
            Select(n);
            shown = await Wait.For(() => Shows(d), 1500, ct);
        }
        if (!shown) throw new RunStopped($"Couldn't select {d.Name} in the Trust window. Check that it's in your list there");
        await Wait.Ms(500, ct);

        var members = Members();
        foreach (var m in members) RunLog.Add($"Trust: {m.Name}, level {m.Level}", LogKind.Detail);
        var mine = Everyone.Where(e => cfg.TrustMembers.Contains(e.Id)).Select(e => e.Name).ToHashSet();
        // Leveling Trust members: the party the plan picked comes first.
        bool planned = TrustPlan.Active(cfg) && TrustPlan.Party.Length > 0;
        if (planned) mine = TrustPlan.Party.ToHashSet();
        // Your own picks come first when you made any; after that, whoever needs the experience most.
        var order = members.Where(m => m.Level == 0 || m.Level >= d.Level)
            .OrderByDescending(m => (planned || !cfg.TrustLowest) && mine.Contains(m.Name)).ThenBy(m => m.Level).ThenBy(m => m.Exp).ToList();
        var party = Choose(order);
        if (party == null)
        {
            Close();
            throw new NoTrustParty($"No Trust party fits {d.Name}. Its members have to be level {d.Level} and match your role");
        }
        RunLog.Add("Trust party: " + string.Join(", ", party.Select(m => m.Name)));
        if (planned && party.Exists(m => !mine.Contains(m.Name)))
            RunLog.Add("The game didn't take the planned party, so others filled in. The plan is worked out again after this run", LogKind.Warning);
        else if (!planned && !cfg.TrustLowest && mine.Count > 0 && party.Exists(m => !mine.Contains(m.Name)))
            RunLog.Add("Not everyone you picked could come, so others filled in", LogKind.Warning);
        Refresh();
        await Wait.Ms(500, ct);
        Go();
    }

    /// <summary>The first party of three, going by the order given, that the game accepts. It's left selected.</summary>
    private static List<Member>? Choose(List<Member> order)
    {
        var sets = from a in Enumerable.Range(0, order.Count)
                   from b in Enumerable.Range(a + 1, order.Count - a - 1)
                   from c in Enumerable.Range(b + 1, order.Count - b - 1)
                   orderby a + b + c
                   select new List<Member> { order[a], order[b], order[c] };
        return sets.FirstOrDefault(s => s.Count == Companions && Try(s));
    }

    private static unsafe void Open(uint duty) => RaptureAtkModule.Instance()->OpenDawn(duty);
    private static unsafe void Close() => AgentDawn.Instance()->Hide();
    private static unsafe bool Loaded() => AgentDawn.Instance()->Data != null && AgentDawn.Instance()->Data->ContentData.ContentEntryCount > 0;
    private static unsafe void Select(uint i) => AgentDawn.Instance()->SelectContentEntry(i);

    private static unsafe bool Shows(DutyInfo d)
    {
        var c = &AgentDawn.Instance()->Data->ContentData;
        int i = c->SelectedContentEntry;
        return i < c->ContentEntryCount && i < c->ContentEntries.Length && c->ContentEntries[i].ContentFinderConditionId == d.Id;
    }

    private static unsafe uint[] Numbers(DutyInfo d)
    {
        var c = &AgentDawn.Instance()->Data->ContentData;
        for (int i = 0; i < c->ContentEntryCount && i < c->ContentEntries.Length; i++)
            if (c->ContentEntries[i].ContentFinderConditionId == d.Id) return [(uint)i, c->ContentEntries[i].Index, c->ContentEntries[i].DawnContentId];
        return [];
    }
    private static unsafe void Refresh() => AgentDawn.Instance()->UpdateAddon();
    private static unsafe void Go() => AgentDawn.Instance()->RegisterForDuty();

    private static unsafe List<Member> Members()
    {
        var res = new List<Member>();
        var data = &AgentDawn.Instance()->Data->MemberData;
        var all = data->GetMembers(data->CurrentMembersIndex);
        int n = data->GetMemberCount(data->CurrentMembersIndex);
        for (byte i = 0; all != null && i < n; i++) res.Add(new Member(i, all[i].Name.ToString(), all[i].Level, all[i].Exp, all[i].MaxExp));
        return res;
    }

    /// <summary>
    /// Opens the Trust window on a dungeon and reads its expansion's members. With <paramref name="parties"/>, also finds every
    /// party of three the game allows with your current job: each set of three is tried in every order, since someone who
    /// can take more than one role may only fit in some. Closes the window again.
    /// </summary>
    public static async Task<(List<Member> Members, List<int[]> Parties)> Look(DutyInfo d, bool parties, CancellationToken ct)
    {
        Open(d.Id);
        try
        {
            await Wait.Must(() => GameUi.IsReady("Dawn") && Loaded(), 10_000, "The Trust window didn't open. Check that you've unlocked Trust", ct);
            bool shown = await Wait.For(() => Shows(d), 2500, ct);
            foreach (var n in Numbers(d))
            {
                if (shown) break;
                Select(n);
                shown = await Wait.For(() => Shows(d), 1500, ct);
            }
            if (!shown) throw new RunStopped($"Couldn't select {d.Name} in the Trust window");
            await Wait.Ms(500, ct);
            var members = Members();
            var found = new List<int[]>();
            if (parties)
            {
                int[][] orders = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];
                for (int a = 0; a < members.Count; a++)
                    for (int b = a + 1; b < members.Count; b++)
                        for (int c = b + 1; c < members.Count; c++)
                        {
                            int[] set = [a, b, c];
                            if (orders.Any(o => Try([members[set[o[0]]], members[set[o[1]]], members[set[o[2]]]]))) found.Add(set);
                        }
                ClearParty();
            }
            return (members, found);
        }
        finally { Close(); }
    }

    private static unsafe void ClearParty() => AgentDawn.Instance()->Data->PartyData.ClearParty();

    private static unsafe bool Try(List<Member> members)
    {
        var data = AgentDawn.Instance()->Data;
        var all = data->MemberData.GetMembers(data->MemberData.CurrentMembersIndex);
        data->PartyData.ClearParty();
        foreach (var m in members)
            if (!data->PartyData.CanAddMember(m.Index, all + m.Index) || !data->PartyData.AddMember(m.Index, all + m.Index)) return false;
        return data->PartyData.IsFull();
    }
}
