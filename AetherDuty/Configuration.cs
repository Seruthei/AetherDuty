using System;
using System.Collections.Generic;
using Dalamud.Configuration;

namespace AetherDuty;

/// <summary>Who goes to the Crucible: the team set in the game, that one filled up, only the picked familiars, or the lowest ranks with some strong ones.</summary>
public enum CrucibleTeam { AsSet, Fill, Picks, Lowest }
/// <summary>How to get into a duty. Saved as numbers, so new ones go at the end.</summary>
public enum EntryMode { DutySupport, Unsynced, Trust, Squadron, DutyFinder, Variant, Novice, Crucible }
public enum GoalCount { ObtainedThisSession, HeldInTotal }
public enum PlayMode { OneDuty, Playlist, Leveling }
public enum RepairMode { Off, Myself, Mender }
/// <summary>AsTheGame: where the new piece was. Bags leaves a piece a gear set still uses in the armoury chest.</summary>
public enum TakenOffTo { AsTheGame, Armoury, Bags }
/// <summary>Need also means greed or pass when the game doesn't allow more.</summary>
public enum RollMode { Off, Need, Greed, Pass }
public enum LearnMode { Off, Untradable, All }
/// <summary>Saved as numbers, so new ones go at the end.</summary>
public enum WaitPlace { Nowhere, Inn, House, SharedHouse, FreeCompany, Apartment, Barracks }
/// <summary>In the order AutoRetainer numbers them.</summary>
public enum MultiModeWork { Retainers, Submersibles, Both }
public enum TargetOrder { MostMaxHp, LeastMaxHp, MostHp, LeastHp, Nearest }
public enum MeleeSide { Anywhere, Flank, Rear }
/// <summary>Saved as numbers, so new ones go at the end.</summary>
public enum AtEnd { Nothing, LogOut, CloseGame, MultiMode, NightMode, ShutDown }
public enum LeaveMode { RightAway, AfterWait, Myself }
/// <summary>Who decides what the best gear is.</summary>
public enum GearSource { Game, Gearsetter, Stylist }
/// <summary>What's done after a run, in the usual order. Saved as numbers, so new ones go at the end.</summary>
public enum AfterRun { Learn, Open, Store, Desynth, Discard, Cards, TurnIn, Seals }
/// <summary>What's done before a run, in the usual order. Saved as numbers, so new ones go at the end.</summary>
public enum BeforeRun { Commands, Shop, Retainers, Characters, Gear, Repair, Materia, Sell }

/// <summary>Who sends retainers out.</summary>
public enum RetainerWork { AutoRetainer, AetherDuty }
/// <summary>What a retainer does next: the same venture, a quick one, or nothing.</summary>
public enum VentureMode { Same, Quick, Collect }

/// <summary>Buy something with seals until you have this many.</summary>
[Serializable]
public sealed class SealBuy
{
    public uint ItemId { get; set; }
    public int Amount { get; set; } = 1;
}

/// <summary>Something in the world you picked, such as a mender.</summary>
[Serializable]
public sealed class Spot
{
    public uint Territory { get; set; }
    /// <summary>The object or NPC there.</summary>
    public uint Id { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    [Newtonsoft.Json.JsonIgnore] public System.Numerics.Vector3 Position => new(X, Y, Z);
}

/// <summary>A saved copy of most settings. See Profiles for which.</summary>
[Serializable]
public sealed class Profile
{
    public string Name { get; set; } = "";
    public string Json { get; set; } = "";
}

[Serializable]
/// <summary>What to do when a run is stuck for good. Restarting counts as a failed run.</summary>
public enum StuckMode { Restart, Pause }

/// <summary>The plugin that sells between runs.</summary>
public enum Seller { AutoSeller, AetherMarket }

/// <summary>A job to level in Leveling mode, and the level to take it to.</summary>
public sealed class JobTarget
{
    public uint Job { get; set; }
    public int Level { get; set; } = 100;
}

public sealed class PlaylistEntry
{
    public uint Duty { get; set; }
    public EntryMode Entry { get; set; }
    public int Runs { get; set; } = 1;
}

/// <summary>Stop once this many of an item are reached.</summary>
[Serializable]
public sealed class LootGoal
{
    public uint ItemId { get; set; }
    public int Target { get; set; } = 1;
    public bool Enabled { get; set; } = true;
}

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    // ---- run ----
    public uint SelectedDuty { get; set; }
    public EntryMode Entry { get; set; } = EntryMode.DutySupport;
    /// <summary>0 = until a loot goal is met or you press Stop.</summary>
    public int Runs { get; set; } = 1;
    public bool LootCoffers { get; set; } = true;
    public bool BossCoffersOnly { get; set; }
    /// <summary>How far to leave the route for a coffer, in yalms.</summary>
    public float CofferRange { get; set; } = 6;
    public RollMode Roll { get; set; } = RollMode.Off;
    /// <summary>Pass on cards, minions and so on that you already have.</summary>
    public bool PassKnown { get; set; } = true;
    public PlayMode Mode { get; set; } = PlayMode.OneDuty;
    public List<PlaylistEntry> Playlist { get; set; } = new();
    public bool RepeatPlaylist { get; set; }
    public bool DrawEditedRoute { get; set; } = true;
    public bool DrawRunRoute { get; set; }
    /// <summary>Level with Trust where there is one, instead of Duty Support.</summary>
    public bool LevelWithTrust { get; set; }
    /// <summary>Leveling goes through Jobs in turn, switching gear sets, instead of staying on the job you're on. Off by default.</summary>
    public bool SwitchJobs { get; set; }
    public List<JobTarget> Jobs { get; set; } = new();
    /// <summary>Take the Trust members with the lowest level. Off = the picked ones first.</summary>
    public bool TrustLowest { get; set; } = true;
    public HashSet<uint> TrustMembers { get; set; } = new();
    /// <summary>Leveling levels your Trust members instead of your job, switching between a tank and a damage job. Off by default.</summary>
    public bool LevelTrust { get; set; }
    /// <summary>The jobs for leveling Trust members; 0 = your highest-level one of that role with a gear set.</summary>
    public uint TrustTank { get; set; }
    public uint TrustDamage { get; set; }
    /// <summary>0: your highest-level healer with a gear set, if one is level 71 or higher. NoHealer: don't use one.</summary>
    public uint TrustHealer { get; set; }
    public const uint NoHealer = uint.MaxValue;
    /// <summary>Pick the squadron members with the lowest level instead of leaving your own choice.</summary>
    public bool SquadronLowest { get; set; }
    /// <summary>Give up when the Duty Finder takes longer than this.</summary>
    public int QueueMinutes { get; set; } = 60;
    /// <summary>Which way to take through The Merchant's Tale.</summary>
    public int VariantPath { get; set; } = 1;
    /// <summary>The Crucible's degree: 0 for standard, 1 to 3, or -1 for what was last set in the game.</summary>
    public int CrucibleDegree { get; set; } = -1;
    public CrucibleTeam CrucibleTeam { get; set; } = CrucibleTeam.AsSet;
    /// <summary>The familiars to take, by their number in the bestiary.</summary>
    public HashSet<uint> CrucibleFamiliars { get; set; } = new();
    /// <summary>With the lowest ranks: how many of the strongest come along, and how many places stay empty.</summary>
    public int CrucibleStrong { get; set; } = 3;
    public int CrucibleEmpty { get; set; }
    public bool CrucibleShop { get; set; } = true;
    public bool CrucibleItems { get; set; } = true;
    /// <summary>Bought and taken first, in this order (XBMItem rows).</summary>
    public List<uint> CrucibleWanted { get; set; } = new();
    /// <summary>Never bought, taken or used.</summary>
    public HashSet<uint> CrucibleUnwanted { get; set; } = new();
    /// <summary>Buy nothing that isn't in CrucibleWanted.</summary>
    public bool CrucibleOnlyWanted { get; set; }
    /// <summary>Sell what's in CrucibleUnwanted when there's a shop.</summary>
    public bool CrucibleSell { get; set; } = true;
    /// <summary>The best familiars first, by their number in the bestiary.</summary>
    public List<uint> CrucibleOrder { get; set; } = new();
    /// <summary>Familiars that are never added to the team.</summary>
    public HashSet<uint> CrucibleHome { get; set; } = new();
    /// <summary>Familiars that only fight when nobody else can.</summary>
    public HashSet<uint> CrucibleBench { get; set; } = new();
    /// <summary>BossMod fights switched off by a route and not back on yet.</summary>
    public HashSet<string> ModulesOff { get; set; } = new();
    /// <summary>The small window shown while a run is going.</summary>
    public bool Overlay { get; set; } = true;
    /// <summary>Don't draw the world during runs.</summary>
    public bool NoGraphics { get; set; }
    public LeaveMode Leave { get; set; } = LeaveMode.RightAway;
    public int LeaveSeconds { get; set; } = 10;
    public List<Profile> Profiles { get; set; } = new();

    // ---- before each run ----
    public bool EquipBest { get; set; }
    public GearSource GearFrom { get; set; } = GearSource.Game;
    public bool SaveGearset { get; set; }
    /// <summary>Where gear goes that putting on your best gear took off.</summary>
    public TakenOffTo TakenOff { get; set; } = TakenOffTo.AsTheGame;
    public RepairMode Repair { get; set; } = RepairMode.Off;
    /// <summary>Also repair gear in the bags and armoury chest, not only what's worn.</summary>
    public bool RepairEverything { get; set; }
    /// <summary>Repair once the most worn piece is below this percentage.</summary>
    public int RepairBelow { get; set; } = 40;
    /// <summary>Null = the one in your Grand Company's city.</summary>
    public Spot? Mender { get; set; }
    public bool ExtractMateria { get; set; }
    /// <summary>Food to keep up, with 1,000,000 added for high quality. 0 = none.</summary>
    public uint Food { get; set; }
    /// <summary>Eat again when fewer minutes than this are left.</summary>
    public int FoodMinutes { get; set; } = 15;
    /// <summary>Potions and squadron manuals to keep up, numbered like Food.</summary>
    public HashSet<uint> Boosts { get; set; } = new();
    /// <summary>Say so when this many or fewer of the food or a potion to keep up are left. 0: only when they're gone.</summary>
    public int SuppliesLow { get; set; } = 3;
    public int WaitBetween { get; set; }
    /// <summary>The order between runs. Empty = the usual one. Read them through Cleanup.Order.</summary>
    public List<AfterRun> AfterOrder { get; set; } = new();
    public List<BeforeRun> BeforeOrder { get; set; } = new();
    /// <summary>Where to be between runs.</summary>
    public WaitPlace WaitAt { get; set; } = WaitPlace.Nowhere;
    /// <summary>When Lifestream's walk to an inn stops moving, stop it and go to another city's inn. Off by default.</summary>
    public bool OtherInnWhenStuck { get; set; }
    /// <summary>When Lifestream's walk to an inn stops moving, jump, then walk the rest with vnavmesh. On by default.</summary>
    public bool FreeInnWhenStuck { get; set; } = true;
    /// <summary>Let Knightshopper buy what's on your list there.</summary>
    public bool Shop { get; set; }
    /// <summary>Knightshopper's number for the currency. 7 is tomestones.</summary>
    public int ShopCurrency { get; set; } = 7;
    public int ShopEvery { get; set; } = 10;
    /// <summary>Let AutoSeller or AetherMarket sell and reprice through your retainers.</summary>
    public bool Sell { get; set; }
    public Seller SellWith { get; set; } = Seller.AutoSeller;
    public int SellEvery { get; set; } = 5;
    /// <summary>Send retainers out again when they're back.</summary>
    public bool Retainers { get; set; }
    public RetainerWork RetainersBy { get; set; } = RetainerWork.AutoRetainer;
    /// <summary>These are for when AetherDuty does it.</summary>
    public VentureMode Ventures { get; set; } = VentureMode.Same;
    public bool TakeGil { get; set; }
    public bool EntrustDuplicates { get; set; }
    /// <summary>Retainers that are left alone, by the game's number for them.</summary>
    public HashSet<ulong> RetainersOut { get; set; } = new();
    /// <summary>Where the summoning bell is. Nowhere = the one in Bell.</summary>
    public WaitPlace BellAt { get; set; } = WaitPlace.Inn;
    public Spot? Bell { get; set; }
    /// <summary>Let AutoRetainer log in to your other characters every so many minutes, then come back.</summary>
    public bool MultiMode { get; set; }
    public MultiModeWork MultiModeWork { get; set; } = MultiModeWork.Retainers;
    public int MultiModeMinutes { get; set; } = 60;
    /// <summary>Chat commands, separated by semicolons.</summary>
    public string CommandsAtStart { get; set; } = "";
    public string CommandsBetween { get; set; } = "";
    public string CommandsAtEnd { get; set; } = "";

    // ---- other ways to stop ----
    public bool StopAtLevel { get; set; }
    public int StopLevel { get; set; } = 100;
    public bool StopAtItemLevel { get; set; }
    public int StopItemLevel { get; set; } = 700;
    public bool StopWithoutRested { get; set; }
    /// <summary>Stop once you have every card, minion and so on the duty drops.</summary>
    public bool StopWhenLearned { get; set; }
    /// <summary>Stop once GlamourLog has everything the duty drops.</summary>
    public bool StopWhenStored { get; set; }
    /// <summary>Stop once all of these Blue Mage spells are learned (AozAction rows).</summary>
    public HashSet<uint> StopSpells { get; set; } = new();
    public int MinFreeSlots { get; set; } = 5;
    /// <summary>How often a run that ended early is tried again before the runs stop. In a row: a finished run starts the count over.</summary>
    public int RetryRuns { get; set; } = 2;
    /// <summary>How often in one run it goes back to the entrance when it's stuck, before giving up on that run.</summary>
    public int StuckReturns { get; set; } = 2;
    public StuckMode WhenStuck { get; set; } = StuckMode.Restart;
    /// <summary>Dying more often than this ends the run.</summary>
    public int MaxDeaths { get; set; } = 3;
    /// <summary>Log back in with Lifestream when the game loses its connection, and carry on.</summary>
    public bool Reconnect { get; set; } = true;
    public AtEnd AtEnd { get; set; } = AtEnd.Nothing;
    public bool SoundAtEnd { get; set; } = true;
    /// <summary>A .wav file. Empty = one of the game's sounds.</summary>
    public string SoundFile { get; set; } = "";
    /// <summary>Flash the game's taskbar button when the runs end or need you.</summary>
    public bool FlashWindow { get; set; } = true;
    /// <summary>A Discord webhook link of your own. A secret: anyone who has it can post there.</summary>
    public string NotifyWebhook { get; set; } = "";
    /// <summary>Your Discord user ID, to be pinged. Empty = a post without a ping.</summary>
    public string NotifyUser { get; set; } = "";
    public bool NotifyEnded { get; set; } = true;
    public bool NotifyPaused { get; set; } = true;
    /// <summary>When a run failed or was stuck and the duty is started over.</summary>
    public bool NotifyRetry { get; set; } = true;
    /// <summary>Hand you the controls when a GM is close by or writes to you.</summary>
    public bool PauseOnGm { get; set; } = true;
    public bool PauseOnTell { get; set; }
    /// <summary>For the Wondrous Tails playlist: go in unsynced wherever your level allows it.</summary>
    public bool TailsUnsynced { get; set; } = true;
    /// <summary>The quick setups on the Run page were used or put away.</summary>
    public bool SeenSetups { get; set; }

    /// <summary>Route picked per duty, separately for tanks and other jobs. Normal pulls when there's no entry.</summary>
    public Dictionary<string, string> Routes { get; set; } = new();
    /// <summary>Empty = the routes that come with AetherDuty.</summary>
    public string PathsFolder { get; set; } = "";

    // ---- combat ----
    /// <summary>Wrath Combo attacks instead of BossMod. BossMod moves you either way.</summary>
    public bool UseWrath { get; set; }
    /// <summary>Rotation Solver attacks instead. Never on together with UseWrath.</summary>
    public bool UseRotationSolver { get; set; }
    [Newtonsoft.Json.JsonIgnore] public bool OthersAttack => UseWrath || UseRotationSolver;
    /// <summary>Who to attack first, when Wrath Combo or Rotation Solver attacks.</summary>
    public TargetOrder TankTargets { get; set; } = TargetOrder.MostMaxHp;
    public TargetOrder OtherTargets { get; set; } = TargetOrder.LeastHp;
    public MeleeSide MeleeSide { get; set; } = MeleeSide.Anywhere;
    /// <summary>Wait for the other players in your party before walking up to a boss.</summary>
    public bool WaitForParty { get; set; }
    /// <summary>How close to stand to the target, in yalms.</summary>
    public float MeleeRange { get; set; } = 2.6f;
    public float RangedRange { get; set; } = 10f;

    // ---- loot ----
    /// <summary>Items never desynthesized or turned in.</summary>
    public HashSet<uint> KeptItems { get; set; } = new();
    public List<LootGoal> Goals { get; set; } = new();
    public GoalCount GoalCounting { get; set; } = GoalCount.ObtainedThisSession;
    public bool NeedAllGoals { get; set; }

    // ---- between runs (these use up or destroy items, so they all start off) ----
    public bool OpenCoffers { get; set; }
    public LearnMode Learn { get; set; } = LearnMode.Off;
    public bool StoreArmoire { get; set; }
    public bool StoreDresser { get; set; }
    public bool SellCards { get; set; }
    /// <summary>Only go once this many cards can be sold.</summary>
    public int SellCardsFrom { get; set; } = 10;
    public bool Discard { get; set; }
    /// <summary>The only items that are ever thrown away.</summary>
    public HashSet<uint> DiscardItems { get; set; } = new();
    public bool Desynth { get; set; }
    /// <summary>Only desynthesize what still raises your skill. Same rule as AetherTweaks' Desynthesis XP Highlight.</summary>
    public bool DesynthOnlyForExp { get; set; }
    /// <summary>An item gives experience while your skill is below its item level + this.</summary>
    public int DesynthExpRange { get; set; } = 50;
    /// <summary>Which kinds of gear to desynthesize.</summary>
    public bool DesynthWeapons { get; set; } = true;
    public bool DesynthArmor { get; set; } = true;
    public bool DesynthAccessories { get; set; } = true;
    public bool TurnIn { get; set; }
    /// <summary>Only touch items on the loot table of the duty being run.</summary>
    public bool OnlyThisDutysLoot { get; set; } = true;
    /// <summary>Go and turn in once fewer than this many bag slots are free.</summary>
    public int TurnInBelowSlots { get; set; } = 20;
    /// <summary>Go after every run, however much room there is.</summary>
    public bool TurnInEveryRun { get; set; }
    /// <summary>Turn in any gear in your bags, not only what the runs brought in. Doesn't change what's desynthesized or discarded.</summary>
    public bool TurnInEverything { get; set; }
    public bool SpendSeals { get; set; }
    /// <summary>What to buy, the most important first.</summary>
    public List<SealBuy> SealList { get; set; } = new();
    /// <summary>Go once seals are at this percentage of what you can hold.</summary>
    public int SealsFull { get; set; } = 80;
    /// <summary>Never go below this many seals.</summary>
    public int SealsKept { get; set; }
    public bool UseTickets { get; set; }
    /// <summary>Also clear drops the game put in the armoury chest.</summary>
    public bool ArmouryToo { get; set; }
    public bool KeepHighQuality { get; set; } = true;
    /// <summary>Gear of these colours is never desynthesized or turned in, by the game's rarity: 2 green, 3 blue, 4 purple.</summary>
    public HashSet<byte> KeepColours { get; set; } = new();
    /// <summary>Ask Gearsetter whether something would improve one of your gear sets, and keep it if so.</summary>
    public bool KeepUpgrades { get; set; }

    /// <summary>Kept by hand, or the subject of a goal: an item you're collecting is always safe.</summary>
    public bool IsKept(uint itemId) => KeptItems.Contains(itemId) || Goals.Exists(g => g.ItemId == itemId);

    /// <summary>A copy with something set differently, for doing one chore. Its lists are the same ones, so keeping an item still works at once. Never save it.</summary>
    internal Configuration With(Action<Configuration> change)
    {
        var copy = (Configuration)MemberwiseClone();
        change(copy);
        return copy;
    }

    public void Save() => Services.PluginInterface.SavePluginConfig(this);
}
