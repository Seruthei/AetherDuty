using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace AetherDuty.Game;

/// <summary>The players you're grouped with, also across worlds.</summary>
internal static unsafe class Party
{
    private static bool CrossWorld => InfoProxyCrossRealm.IsCrossRealmParty();

    /// <summary>Including you, so 1 when you're alone.</summary>
    public static int Size
    {
        get
        {
            int n = CrossWorld ? InfoProxyCrossRealm.GetPartyMemberCount() : GroupManager.Instance()->MainGroup.MemberCount;
            return n < 1 ? 1 : n;
        }
    }

    /// <summary>Only the leader can register for a duty. Alone, that's you.</summary>
    public static bool Leading
    {
        get
        {
            if (Size == 1) return true;
            if (CrossWorld) return InfoProxyCrossRealm.IsLocalPlayerPartyLeader();
            return Services.ObjectTable.LocalPlayer is { } me && GroupManager.Instance()->MainGroup.IsEntityIdPartyLeader(me.EntityId);
        }
    }
}
