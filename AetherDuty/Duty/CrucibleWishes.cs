using System.Collections.Generic;
using System.Linq;

namespace AetherDuty.Duty;

/// <summary>What you want from a Crucible board.</summary>
/// <param name="First">Bought and taken before anything else, in this order.</param>
/// <param name="Never">Not bought, taken or used.</param>
/// <param name="Only">Buy nothing besides First.</param>
internal sealed record CrucibleWishes(List<uint> First, HashSet<uint> Never, bool Only)
{
    public static CrucibleWishes Of(Configuration cfg) => new(cfg.CrucibleWanted, cfg.CrucibleUnwanted, cfg.CrucibleOnlyWanted);
}

/// <summary>Which familiars you'd rather use.</summary>
/// <param name="Order">The best ones first. Everyone else comes after them, by rank.</param>
/// <param name="Home">Never added to the team.</param>
/// <param name="Bench">Only fight when nobody else can.</param>
internal sealed record CrucibleTiers(List<uint> Order, HashSet<uint> Home, HashSet<uint> Bench)
{
    public static CrucibleTiers Of(Configuration cfg) => new(cfg.CrucibleOrder, cfg.CrucibleHome, cfg.CrucibleBench);

    public bool ForTeam => Order.Count > 0 || Home.Count > 0;
    public bool ForFights => Order.Count > 0 || Bench.Count > 0;

    public int Place(uint number) => Order.IndexOf(number) is >= 0 and var i ? i : int.MaxValue;

    /// <summary>The team with its empty places filled by the best ones you've caught.</summary>
    public HashSet<uint> Fill(IEnumerable<uint> team, IEnumerable<uint> caught, int size)
    {
        var res = team.ToHashSet();
        foreach (var n in caught.Where(n => !Home.Contains(n)).OrderBy(Place).ThenBy(n => n))
            if (res.Count < size) res.Add(n);
        return res;
    }
}
