using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Game;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace AetherDuty.Duty;

/// <summary>Getting into a duty and back out.</summary>
internal static class Entrance
{
    public static async Task Enter(DutyInfo d, EntryMode mode, Configuration cfg, Action<string> status, CancellationToken ct)
    {
        // As a party member, the leader may have registered already.
        if (Waiting() && Party.Leading) throw new RunStopped("You're already waiting for another duty. Withdraw from that first");
        try
        {
            switch (mode)
            {
                case EntryMode.DutySupport: await RegisterSupport(d, ct); break;
                case EntryMode.Trust: await Trust.Register(d, cfg, ct); break;
                case EntryMode.Squadron: await Squadron.Register(d, cfg, status, ct); break;
                case EntryMode.Variant: await RegisterVariant(d, ct); break;
                case EntryMode.Novice: await RegisterExercise(d, ct); break;
                case EntryMode.Crucible: await Crucible.Register(d, cfg, status, ct); break;
                default: await RegisterInFinder(d, mode == EntryMode.Unsynced, status, ct); break;
            }
            await Accept(d, mode, cfg, status, ct);
        }
        // Duty Support has no queue to wait in: when it doesn't start, the game refused, most often over item level.
        catch (RunStopped ex) when (mode == EntryMode.DutySupport && !Waiting() && !GameUi.Loading && !GameUi.InDuty)
        {
            throw new SupportRefused(ex.Message);
        }
        catch when (Waiting())
        {
            Withdraw();                                                  // stopping mustn't leave you in the queue
            throw;
        }
        await Wait.Must(() => GameUi.InDuty && !GameUi.Loading && Services.ClientState.TerritoryType == d.Territory, 120_000, $"Didn't arrive in {d.Name}", ct);
        await Wait.Must(() => GameUi.Ready, 180_000, "Couldn't move after arriving", ct);
        await Wait.Must(() => Ipc.NavReady, 600_000, "vnavmesh didn't finish the map", ct);
        if (mode is EntryMode.Novice or EntryMode.Crucible) { await Wait.For(() => Services.DutyState.IsDutyStarted, 5000, ct); return; }
        // The barrier at the start drops when the duty begins.
        await Wait.Must(() => Services.DutyState.IsDutyStarted, 120_000, "The duty didn't start", ct);
    }

    /// <summary>Waits for the duty to come up and accepts it. When someone else declines, the game puts you back in the queue and this waits again.</summary>
    private static async Task Accept(DutyInfo d, EntryMode mode, Configuration cfg, Action<string> status, CancellationToken ct)
    {
        bool finder = mode == EntryMode.DutyFinder, others = finder || Party.Size > 1, queued = false;
        long began = Pause.Now, seen = began, limit = finder || !Party.Leading ? cfg.QueueMinutes * 60_000L : others ? 600_000 : 60_000;
        bool Going() => GameUi.Loading || GameUi.InDuty;
        while (!Going())
        {
            if (Pause.Now - began > limit) throw new RunStopped(finder || !Party.Leading ? $"Waiting for the duty took longer than {cfg.QueueMinutes} minutes" : "The duty didn't become ready");
            if (Waiting()) (queued, seen) = (true, Pause.Now);
            if (!GameUi.IsReady("ContentsFinderConfirm"))
            {
                // Out of the queue without getting in: you withdrew, or someone in your party did.
                if (queued && Party.Leading && Pause.Now - seen > 20_000) throw new RunStopped($"You're no longer registered for {d.Name}");
                if (finder && queued) status($"In the Duty Finder for {d.Name}, {(Pause.Now - began) / 60_000} min");
                await Wait.For(() => GameUi.IsReady("ContentsFinderConfirm") || Going(), 2000, ct);
                continue;
            }
            // The confirmation names the duty, so a wrong selection is caught here and never accepted.
            if (!await Wait.For(() => IsPopped(d), 3000, ct)) throw new RunStopped($"The duty that came up isn't {d.Name}, so it wasn't accepted");
            Commence();
            status($"Accepted {d.Name}");
            seen = Pause.Now + 60_000;
            // With others it stays up until everyone has answered.
            await Wait.For(() => Going() || !GameUi.IsReady("ContentsFinderConfirm"), others ? 60_000 : 10_000, ct);
            await Wait.For(Going, 5000, ct);
            seen = Pause.Now;
        }
    }

    private static unsafe bool Waiting() => ContentsFinder.Instance()->QueueInfo.QueueState is ContentsFinderQueueState.Pending or ContentsFinderQueueState.Queued;
    private static unsafe void Withdraw() => ContentsFinder.Instance()->QueueInfo.CancelQueue();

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
        DefaultParty();
        await Wait.Ms(500, ct);
        Register();
    }

    private static unsafe void Open() => AgentDawnStory.Instance()->Show();
    private static unsafe int Entries() => AgentDawnStory.Instance()->Data == null ? 0 : AgentDawnStory.Instance()->Data->ContentData.ContentEntryCount;
    private static unsafe void Select(uint i) => AgentDawnStory.Instance()->SelectContentEntry(i);
    private static unsafe void DefaultParty() => AgentDawnStory.Instance()->SetupDefaultParty();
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

    // ---------------- Duty Finder ----------------

    /// <summary>With your party if you have one. Only the leader can register; for everyone else it comes up by itself.</summary>
    private static async Task RegisterInFinder(DutyInfo d, bool unsynced, Action<string> status, CancellationToken ct)
    {
        if (!Party.Leading) { status($"Waiting for your party leader to register for {d.Name}"); return; }
        var before = Settings();
        Apply((unsynced, false, false, false, false));
        try
        {
            Queue(d.Id);
            await Wait.Must(() => Waiting() || GameUi.IsReady("ContentsFinderConfirm") || GameUi.Loading, 20_000, $"Couldn't register for {d.Name}. The game's message in chat says why", ct);
        }
        finally { Apply(before); }
    }

    // ---------------- Hall of the Novice ----------------

    // Where the game's own window asks for an exercise. Found through AutoDuty.
    private const string ExerciseSignature = "E8 ?? ?? ?? ?? 48 8B 07 48 8B CF C7 47 ?? ?? ?? ?? ?? FF 50 28 40 B6 01";
    private static nint exercise;

    private static async Task RegisterExercise(DutyInfo d, CancellationToken ct)
    {
        if (exercise == 0 && !Services.SigScanner.TryScanText(ExerciseSignature, out exercise)) throw new RunStopped("Hall of the Novice doesn't work with this version of the game yet");
        Ask(d.Exercise);
        await Wait.Must(() => Waiting() || GameUi.IsReady("ContentsFinderConfirm") || GameUi.Loading, 20_000, $"Couldn't register for {d.Name}. Talk to the Smith in an adventurers' guild first if you haven't been to the Hall of the Novice", ct);
        static unsafe void Ask(uint row) => ((delegate* unmanaged<uint, byte>)exercise)(row);
    }

    // ---------------- variant dungeons ----------------

    private static HashSet<string>? variants;

    private static async Task RegisterVariant(DutyInfo d, CancellationToken ct)
    {
        variants ??= Services.Data.GetExcelSheet<Lumina.Excel.Sheets.ContentFinderCondition>().Where(c => c.ContentType.RowId == 30)
            .Select(c => c.Name.ExtractText()).Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        OpenVariants();
        int at = -1;
        await Wait.Must(() => (at = WindowText.PositionOf("VVDFinder", d.Name, variants)) >= 0, 10_000, $"{d.Name} isn't in your V&C Dungeon Finder", ct);
        await Wait.Ms(700, ct);
        GameUi.Fire("VVDFinder", 13, at + 1);                                   // the list starts with a heading
        await Wait.Ms(500, ct);
        GameUi.Fire("VVDFinder", 12, 1);
        await Wait.Ms(500, ct);
        GameUi.Fire("VVDFinder", 4, 0);
        // Going in with fewer than four, it asks whether you're sure.
        await Wait.For(() => GameUi.IsReady("ContentsFinderConfirm") || GameUi.Loading || GameUi.YesNo(true), 5000, ct);
    }

    private static unsafe void OpenVariants() => AgentVVDFinder.Instance()->Show();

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

    /// <param name="evenDown">Also while you're dead or in a fight, for giving a run up.</param>
    public static async Task Leave(CancellationToken ct, bool evenDown = false)
    {
        await Wait.Must(() => !GameUi.InDuty || ((GameUi.Ready || evenDown && !GameUi.Loading) && CanLeave()), 180_000, "Couldn't leave the duty", ct);
        if (GameUi.InDuty) LeaveNow();
        await Wait.Must(() => !GameUi.InDuty && GameUi.Ready, 120_000, "Couldn't leave the duty", ct);
    }

    private static unsafe bool CanLeave() => EventFramework.CanLeaveCurrentContent();
    private static unsafe void LeaveNow() => EventFramework.LeaveCurrentContent(true);
}
