using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Game;
using Dalamud.Interface;

namespace AetherDuty.Cleanup;

/// <param name="Key">What to type after /aed.</param>
/// <param name="Destroys">Items are gone afterwards, so its button asks first.</param>
public sealed record Chore(string Key, string Name, FontAwesomeIcon Icon, string Tip, bool Destroys = false, params string[] Others);

/// <summary>The things done between runs, one at a time and whenever you ask. They follow the same settings and the same protection.</summary>
internal static class Chores
{
    public static readonly Chore[] Tasks =
    [
        new("gear", "Put on best gear", FontAwesomeIcon.Tshirt, "From where you chose under Before each run.", Others: ["equip"]),
        new("repair", "Repair", FontAwesomeIcon.Hammer, "The way you chose below, or by yourself if that's off."),
        new("materia", "Extract materia", FontAwesomeIcon.Gem, "From worn gear at 100% spiritbond.", Others: ["extract"]),
        new("retainers", "Retainers", FontAwesomeIcon.Bell, "Goes to a summoning bell and sends them out again, the way you chose below.", Others: ["retainer"]),
        new("shop", "Shopping", FontAwesomeIcon.ShoppingCart, "Has Knightshopper buy your list for the currency you chose.", Others: ["shopping"]),
        new("sell", "Sell", FontAwesomeIcon.Coins, "Has AutoSeller or AetherMarket, whichever you chose under Selling, sell and reprice through your retainers the way it's set up.", Others: ["selling", "autoseller", "aethermarket"]),
        new("learn", "Learn unlocks", FontAwesomeIcon.BookOpen, "Cards, minions and so on you picked up since Start and don't have yet."),
        new("open", "Open coffers", FontAwesomeIcon.BoxOpen, "Gear coffers you picked up since Start.", Others: ["coffers"]),
        new("store", "Store gear", FontAwesomeIcon.Archive, "In the armoire, the glamour dresser or both, as chosen below. The armoire if neither is on."),
        new("desynth", "Desynthesize", FontAwesomeIcon.Recycle, "Destroys gear for good. The same pieces as after a run.", true, "desynthesize"),
        new("turnin", "Turn in gear", FontAwesomeIcon.Medal, "Gives gear to your Grand Company for good. The same pieces as after a run.", true, "deliver"),
        new("seals", "Spend seals", FontAwesomeIcon.Award, "Buys what's on your list at your Grand Company, however many seals you have.", Others: ["spend"]),
        new("cards", "Sell cards", FontAwesomeIcon.Coins, "Triple Triad cards you've learned, however few there are.", true),
        new("discard", "Discard", FontAwesomeIcon.Trash, "Destroys what's on your discard list for good.", true),
    ];

    public static readonly Chore[] Trips =
    [
        new("inn", "Inn room", FontAwesomeIcon.Bed, ""),
        new("home", "My house", FontAwesomeIcon.Home, "", Others: ["house"]),
        new("shared", "Shared house", FontAwesomeIcon.UserFriends, ""),
        new("fc", "Free company house", FontAwesomeIcon.Users, ""),
        new("apartment", "Apartment", FontAwesomeIcon.Building, ""),
        new("barracks", "Squadron barracks", FontAwesomeIcon.ShieldAlt, ""),
        new("gc", "Grand Company", FontAwesomeIcon.Flag, ""),
    ];

    /// <summary>By what was typed, with spaces and capitals ignored.</summary>
    public static Chore? Find(string key)
    {
        key = string.Concat(key.Where(c => !char.IsWhiteSpace(c) && c != '-')).ToLowerInvariant();
        return key.Length == 0 ? null : Tasks.Concat(Trips).FirstOrDefault(c => c.Key == key || c.Others.Contains(key));
    }

    private static WaitPlace Place(string key) => key switch
    {
        "inn" => WaitPlace.Inn, "home" => WaitPlace.House, "shared" => WaitPlace.SharedHouse, "fc" => WaitPlace.FreeCompany,
        "apartment" => WaitPlace.Apartment, "barracks" => WaitPlace.Barracks, _ => WaitPlace.Nowhere,
    };

    /// <summary>Your settings, with just this chore switched on if it wasn't.</summary>
    public static Configuration Settings(Configuration cfg, string key) => cfg.With(c =>
    {
        c.EquipBest = key == "gear";
        if (key != "repair") c.Repair = RepairMode.Off;
        else if (c.Repair == RepairMode.Off) c.Repair = RepairMode.Myself;
        if (key == "learn" && c.Learn == LearnMode.Off) c.Learn = LearnMode.Untradable;
        c.OpenCoffers = key == "open";
        if (key != "store") c.StoreArmoire = c.StoreDresser = false;
        else if (!c.StoreArmoire && !c.StoreDresser) c.StoreArmoire = true;
        (c.SellCards, c.SellCardsFrom) = (key == "cards", 1);
        c.Discard = key == "discard";
        c.Retainers = key == "retainers";
        c.Shop = key == "shop";
        c.Sell = key == "sell";
        c.MultiMode = false;
        if (key != "turnin") c.SpendSeals = key == "seals";
    });

    /// <summary>Why it can't be done now, or null. Takes what Settings made.</summary>
    public static string? Problem(Configuration c, string key)
    {
        bool walks = key is "turnin" or "seals" or "retainers" or "store" or "cards" || key == "repair" && c.Repair == RepairMode.Mender;
        if (walks && !Ipc.NavInstalled) return "vnavmesh isn't installed or enabled (it does the walking)";
        if (c.KeepUpgrades && key is ("desynth" or "turnin" or "discard") && !Ipc.GearsetterInstalled) return "Keeping upgrades needs the Gearsetter plugin";
        return key switch
        {
            "gear" or "repair" => Upkeep.Problem(c),
            "retainers" => Retainers.Problem(c),
            "shop" => Shopping.Problem(c),
            "sell" => Selling.Problem(c),
            "store" => Storage.Problem(c),
            "cards" => Cards.Problem(c),
            "desynth" => Desynth.Unlocked ? null : "Desynthesis isn't unlocked on this character",
            "turnin" => TurnIn.Problem(),
            "seals" => Seals.Problem(c),
            "discard" => c.DiscardItems.Count == 0 ? "Your discard list is empty" : null,
            "barracks" when !Duty.Squadron.HasBarracks => "The barracks need a Grand Company",
            "gc" when TurnIn.NoCompany => "You aren't in a Grand Company",
            "inn" or "home" or "shared" or "fc" or "apartment" or "barracks" or "gc" => Ipc.LifestreamInstalled ? null : "Travelling needs the Lifestream plugin",
            _ => null,
        };
    }

    /// <summary>Does it and says how it went.</summary>
    public static async Task<string> Run(Configuration c, string key, Protection protection, Action<string> status, CancellationToken ct)
    {
        await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 10_000, "Your character is busy", ct);
        Travel.Tickets = c.UseTickets;
        Travel.OtherInn = c.OtherInnWhenStuck;
        Travel.FreeInn = c.FreeInnWhenStuck;
        // What gave up during the runs gets another try.
        Retainers.Start();
        Shopping.Start();
        Selling.Start();
        Storage.Start();
        Cards.Start();
        TurnIn.Start();
        Seals.Start();
        protection.Wake();
        var since = c.OnlyThisDutysLoot ? ". Only what you got since the last Start counts, as set under What's safe" : "";
        switch (key)
        {
            case "gear":
                await Upkeep.Equip(c, status, ct);
                return "Your best gear is on";
            case "repair":
                int worn = Upkeep.LowestCondition(), spares = c.RepairEverything ? Upkeep.WornSpares().Count : 0;
                if (worn >= 100 && spares == 0) return "Nothing needs repairing";
                await Upkeep.Repair(c, status, ct);
                int left = c.RepairEverything ? Upkeep.WornSpares().Count : 0;
                if ((worn < 100 && Upkeep.LowestCondition() <= worn) || (spares > 0 && left == spares)) throw new RunStopped("Your gear wasn't repaired");
                return left > 0 ? $"Your gear is repaired, apart from {Pieces(left)} in your bags and armoury chest" : "Your gear is repaired";
            case "materia":
                int ready = Upkeep.ReadyForMateria();
                if (ready == 0) return "Nothing you're wearing is at 100% spiritbond";
                await Upkeep.Extract(status, ct);
                return $"Extracted materia from {Pieces(ready - Upkeep.ReadyForMateria())}";
            case "learn":
                return await Belongings.Learn(c, protection, status, ct) is > 0 and var l ? $"Learned {l}" : "There's nothing new to learn. Only what you got since the last Start counts";
            case "open":
                return await Belongings.Open(c, protection, status, ct) is > 0 and var o ? $"Opened {o}" : "There are no coffers to open. Only ones you got since the last Start count";
            case "store":
                await Storage.Run(c, protection, status, ct);
                return Done("storing gear", Storage.GaveUp);
            case "desynth":
                return await Desynth.Run(c, protection, status, ct) is > 0 and var d ? $"Desynthesized {Pieces(d)}" : "There's nothing to desynthesize" + since;
            case "turnin":
                if (!TurnIn.Worthwhile(c, protection)) return "There's nothing to turn in, or no room for more seals" + (c.TurnInEverything ? "" : since);
                return await TurnIn.Run(c, protection, status, ct) is > 0 and var t ? $"Turned in {Pieces(t)}" : throw new RunStopped("Nothing could be turned in");
            case "seals":
                if (!Seals.CanBuy(c)) return "There's nothing on your list you need, can pay for and have room for";
                int purchases = await Seals.Run(c, protection, status, ct);
                return Done("spending seals", Seals.GaveUp || purchases == 0);
            case "cards":
                await Cards.Run(c, protection, status, ct);
                return Done("selling cards", Cards.GaveUp);
            case "discard":
                protection.DiscardNow = true;
                try { return await Belongings.Discard(c, protection, status, ct) is > 0 and var g ? $"Discarded {g} stack{(g == 1 ? "" : "s")}" : "There's nothing to discard" + since; }
                finally { protection.DiscardNow = false; }
            case "retainers":
                if (!Retainers.Ready(c)) return "None of your retainers are back yet";
                await Retainers.Run(c, status, ct);
                return Done("with your retainers", Retainers.GaveUp);
            case "shop":
                await Shopping.Run(c, Math.Max(1, c.ShopEvery), protection, status, ct);
                return Done("shopping", Shopping.GaveUp);
            case "sell":
                await Selling.Run(c, 0, status, ct, now: true);
                return Done("selling", Selling.GaveUp);
            case "gc":
                status("Going to your Grand Company");
                await Travel.ToGrandCompany(ct);
                return "You're at your Grand Company";
            default:
                var place = Place(key);
                if (place is WaitPlace.Inn or WaitPlace.Barracks && Travel.At(place)) return "You're already there";
                status("Travelling");
                await Travel.To(place, ct, exactly: true);
                return "You've arrived";
        }
    }

    /// <summary>These log what went wrong and carry on, so that a run wouldn't end over it.</summary>
    private static string Done(string what, bool trouble) => trouble ? throw new RunStopped($"Not everything worked while {(what.StartsWith("with") ? "dealing " : "")}{what}. The log says why") : "Done " + what;

    private static string Pieces(int n) => $"{n} piece{(n == 1 ? "" : "s")}";
}
