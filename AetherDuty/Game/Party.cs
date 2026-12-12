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

    /// <summary>Every party member is alive and close to you.</summary>
    public static bool Together(float yalms)
    {
        var g = &GroupManager.Instance()->MainGroup;
        for (int i = 0; i < g->MemberCount && i < 8; i++)
        {
            uint id = g->PartyMembers[i].EntityId;
            if (Services.ObjectTable.SearchByEntityId(id) is not Dalamud.Game.ClientState.Objects.Types.ICharacter { CurrentHp: > 0 } c) return false;
            if (System.Numerics.Vector3.Distance(c.Position, GameUi.Position) > yalms) return false;
        }
        return true;
    }

    /// <summary>Someone you came with, a Duty Support member too, is alive, close by and in a fight.</summary>
    public static bool Fighting(float yalms) => System.Linq.Enumerable.Any(Services.ObjectTable, o =>
        o is Dalamud.Game.ClientState.Objects.Types.IBattleChara { CurrentHp: > 0 } c
        && c.StatusFlags.HasFlag(Dalamud.Game.ClientState.Objects.Enums.StatusFlags.InCombat)
        && (c.StatusFlags.HasFlag(Dalamud.Game.ClientState.Objects.Enums.StatusFlags.PartyMember)
            || c is Dalamud.Game.ClientState.Objects.Types.IBattleNpc { BattleNpcKind: Dalamud.Game.ClientState.Objects.Enums.BattleNpcSubKind.NpcPartyMember })
        && System.Numerics.Vector3.Distance(c.Position, GameUi.Position) <= yalms);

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
