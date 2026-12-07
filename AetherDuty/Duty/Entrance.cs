using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Game;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace AetherDuty.Duty;

/// <summary>Getting into a duty and back out.</summary>
internal static class Entrance
{
    public static async Task Enter(DutyInfo d, EntryMode mode, CancellationToken ct)
    {
        if (mode == EntryMode.DutySupport) await RegisterSupport(d, ct);
        else await RegisterUnsynced(d, ct);

        // The confirmation names the duty, so a wrong selection is caught here and never accepted.
        await Wait.Must(() => GameUi.IsReady("ContentsFinderConfirm") || GameUi.Loading || GameUi.InDuty, 60_000, "The duty didn't become ready", ct);
        if (GameUi.IsReady("ContentsFinderConfirm"))
        {
            if (!await Wait.For(() => IsPopped(d), 3000, ct)) throw new RunStopped($"The duty that came up isn't {d.Name}, so it wasn't accepted");
            Commence();
        }
        await Wait.Must(() => GameUi.InDuty && !GameUi.Loading && Services.ClientState.TerritoryType == d.Territory, 120_000, $"Didn't arrive in {d.Name}", ct);
        await Wait.Must(() => GameUi.Ready, 180_000, "Couldn't move after arriving", ct);
        await Wait.Must(() => Ipc.NavReady, 600_000, "vnavmesh didn't finish the map", ct);
        // The barrier at the start drops when the duty begins.
        await Wait.Must(() => Services.DutyState.IsDutyStarted, 120_000, "The duty didn't start", ct);
    }

    private static unsafe bool IsPopped(DutyInfo d) =>
        ContentsFinder.Instance()->QueueInfo.PoppedQueueEntry.Id == d.Id || GameUi.ShowsText("ContentsFinderConfirm", d.Name);

    private static unsafe void Commence() => new AddonMaster.ContentsFinderConfirm(GameUi.Get("ContentsFinderConfirm")).Commence();

    // ---------------- Duty Support ----------------

    private static async Task RegisterSupport(DutyInfo d, CancellationToken ct)
    {
        Open();
        await Wait.Must(() => GameUi.IsReady("DawnStory") && Entries() > 0, 10_000, "The Duty Support window didn't open", ct);
        await Wait.Ms(500, ct);
        var pos = Position(d.Id);
        if (pos < 0) throw new RunStopped($"{d.Name} isn't in your Duty Support list");
        // Which number the game wants here isn't documented, so each is tried until the right duty is the selected one.
        bool selected = IsSelected(d.Id);
        foreach (var n in Numbers(pos))
        {
            if (selected) break;
            Select(n);
            selected = await Wait.For(() => IsSelected(d.Id), 1500, ct);
        }
        if (!selected) throw new RunStopped($"Couldn't select {d.Name} in Duty Support");
        Party();
        await Wait.Ms(500, ct);
        Register();
    }

    private static unsafe void Open() => AgentDawnStory.Instance()->Show();
    private static unsafe int Entries() => AgentDawnStory.Instance()->Data == null ? 0 : AgentDawnStory.Instance()->Data->ContentData.ContentEntryCount;
    private static unsafe void Select(uint i) => AgentDawnStory.Instance()->SelectContentEntry(i);
    private static unsafe void Party() => AgentDawnStory.Instance()->SetupDefaultParty();
    private static unsafe void Register() => AgentDawnStory.Instance()->RegisterForDuty();

    private static unsafe uint[] Numbers(int pos)
    {
        var e = AgentDawnStory.Instance()->Data->ContentData.ContentEntries[pos];
        return [(uint)pos, e.Index, e.DawnContentId];
    }

    private static unsafe int Position(uint duty)
    {
        var all = AgentDawnStory.Instance()->Data->ContentData.ContentEntries;
        for (int i = 0; i < Entries() && i < all.Length; i++)
            if (all[i].ContentFinderConditionId == duty) return i;
        return -1;
    }

    private static unsafe bool IsSelected(uint duty)
    {
        var c = &AgentDawnStory.Instance()->Data->ContentData;
        int i = c->SelectedContentEntry;
        return i < Entries() && i < c->ContentEntries.Length && c->ContentEntries[i].ContentFinderConditionId == duty;
    }

    // ---------------- unsynced ----------------

    private static async Task RegisterUnsynced(DutyInfo d, CancellationToken ct)
    {
        var before = Settings();
        Apply((true, false, false, false, false));
        try
        {
            Queue(d.Id);
            await Wait.For(() => GameUi.IsReady("ContentsFinderConfirm") || GameUi.Loading, 20_000, ct);
        }
        finally { Apply(before); }
    }

    private static unsafe (bool Unrestricted, bool Sync, bool MinIl, bool NoEcho, bool Explorer) Settings()
    {
        var f = ContentsFinder.Instance();
        return (f->IsUnrestrictedParty, f->IsLevelSync, f->IsMinimalIL, f->IsSilenceEcho, f->IsExplorerMode);
    }

    private static unsafe void Apply((bool Unrestricted, bool Sync, bool MinIl, bool NoEcho, bool Explorer) s)
    {
        var f = ContentsFinder.Instance();
        f->IsUnrestrictedParty = s.Unrestricted;
        f->IsLevelSync = s.Sync;
        f->IsMinimalIL = s.MinIl;
        f->IsSilenceEcho = s.NoEcho;
        f->IsExplorerMode = s.Explorer;
    }

    private static unsafe void Queue(uint duty) => ContentsFinder.Instance()->QueueInfo.QueueDuties(&duty, 1, 0);

    // ---------------- leaving ----------------

    public static async Task Leave(CancellationToken ct)
    {
        await Wait.Must(() => !GameUi.InDuty || (GameUi.Ready && CanLeave()), 180_000, "Couldn't leave the duty", ct);
        if (GameUi.InDuty) LeaveNow();
        await Wait.Must(() => !GameUi.InDuty && GameUi.Ready, 120_000, "Couldn't leave the duty", ct);
    }

    private static unsafe bool CanLeave() => EventFramework.CanLeaveCurrentContent();
    private static unsafe void LeaveNow() => EventFramework.LeaveCurrentContent(true);
}
