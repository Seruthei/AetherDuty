using System;
using FFXIVClientStructs.FFXIV.Client.Game.Event;

namespace AetherDuty.Duty;

/// <summary>
/// The game's own functions for what you carry on a Crucible board. You can rearrange things in the game's windows, so where
/// something is shown isn't its slot: that's looked up by what's in it.
/// </summary>
internal static unsafe class CrucibleGame
{
    public const int Slots = 10;
    private const int SlotSize = 12;

    private const string UseSignature = "E8 ?? ?? ?? ?? 83 7F 44 00 48 8D 57 44";
    private const string SellItemSignature = "E8 ?? ?? ?? ?? EB ?? 83 F9 ?? 73";
    private const string SellGearSignature = "E8 ?? ?? ?? ?? 84 C0 75 ?? 41 C7 86";
    /// <summary>Answers 0 when an item can be used now on this familiar, or otherwise the number of the game's message.</summary>
    private const string CheckSignature = "48 89 5C 24 ?? 48 89 74 24 ?? 57 48 83 EC 20 41 8B F8 48 8B D9 83 FA 0A 0F 83";

    private static bool looked;
    private static delegate* unmanaged<void*, uint, uint, void> use;
    private static delegate* unmanaged<void*, uint, uint, uint> check;
    private static delegate* unmanaged<void*, uint, byte> sellItem, sellGear;
    private static int itemsAt, gearAt;

    public static bool CanUse { get { Look(); return use != null && itemsAt > 0; } }
    public static bool CanRevive => CanUse && check != null;
    public static bool CanSell { get { Look(); return sellItem != null && sellGear != null && itemsAt > 0 && gearAt > 0; } }

    private static void Look()
    {
        if (looked) return;
        looked = true;
        if (Services.SigScanner.TryScanText(UseSignature, out var at)) use = (delegate* unmanaged<void*, uint, uint, void>)at;
        if (Services.SigScanner.TryScanText(CheckSignature, out at)) check = (delegate* unmanaged<void*, uint, uint, uint>)at;
        if (Services.SigScanner.TryScanText(SellItemSignature, out at))
        {
            sellItem = (delegate* unmanaged<void*, uint, byte>)at;
            itemsAt = SlotsAt(new ReadOnlySpan<byte>((void*)at, 80));
        }
        if (Services.SigScanner.TryScanText(SellGearSignature, out at))
        {
            sellGear = (delegate* unmanaged<void*, uint, byte>)at;
            gearAt = SlotsAt(new ReadOnlySpan<byte>((void*)at, 80));
        }
        if (use == null || itemsAt == 0) RunLog.Add("Using Crucible items doesn't work with this version of the game yet", LogKind.Warning);
        if (check == null) RunLog.Add("Reviving familiars with a horn doesn't work with this version of the game yet", LogKind.Warning);
        if (sellItem == null || sellGear == null || gearAt == 0) RunLog.Add("Selling in the Crucible doesn't work with this version of the game yet", LogKind.Warning);
    }

    /// <summary>Where the slots are: both selling functions start by comparing the slot with 0, so it's read from there. 0 when it isn't found.</summary>
    public static int SlotsAt(ReadOnlySpan<byte> code)
    {
        int i = code.IndexOf<byte>([0x66, 0x83, 0xBC, 0x8B]);
        if (i < 0 || i + 9 > code.Length || code[i + 8] != 0) return 0;
        int at = BitConverter.ToInt32(code.Slice(i + 4, 4));
        return at is > 0x1000 and < 0x4000 ? at : 0;
    }

    private static void* Director() => Crucible.IsBoard(Services.ClientState.TerritoryType) && EventFramework.Instance() != null ? EventFramework.Instance()->GetInstanceContentDirector() : null;

    /// <summary>-1 when you don't carry it.</summary>
    private static int Find(void* director, int at, uint id)
    {
        if (director != null && at > 0 && id != 0)
            for (int i = 0; i < Slots; i++)
                if (*(ushort*)((byte*)director + at + i * SlotSize) == id) return i;
        return -1;
    }

    /// <param name="familiar">By its number in the bestiary, or 0 for yourself.</param>
    public static bool Use(uint item, uint familiar = 0)
    {
        var d = Director();
        if (!CanUse || Find(d, itemsAt, item) is not (>= 0 and var slot)) return false;
        use(d, (uint)slot, familiar);
        return true;
    }

    /// <summary>Whether the game would let you use it on this familiar now.</summary>
    public static bool WouldWork(uint item, uint familiar)
    {
        var d = Director();
        return CanRevive && Find(d, itemsAt, item) is >= 0 and var slot && check(d, (uint)slot, familiar) == 0;
    }

    /// <summary>Only works in a shop. The game checks that too.</summary>
    public static bool Sell(uint id, bool gear)
    {
        var d = Director();
        if (!CanSell || Find(d, gear ? gearAt : itemsAt, id) is not (>= 0 and var slot)) return false;
        return (gear ? sellGear(d, (uint)slot) : sellItem(d, (uint)slot)) != 0;
    }
}
