using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using GameModes;
using GameResources;
using MoreMountains.TopDownEngine;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using CorridorSide = StagedDungeonGenerationManager.CorridorSide;
using Object = UnityEngine.Object;
using Order = SquadOrderRunner.Order;
using RoundState = RoundManager.RoundState;
using static PlayCheck;

/// <summary>
/// The camp, caches, altars, shops and the tape of a round, and the upgrades for souls, in Play Mode.
/// Run it from the menu or with -batchmode -executeMethod PlacesPlayCheck.Run. It uses its own save slot.
/// </summary>
[InitializeOnLoad]
public static class PlacesPlayCheck
{
    private const int CheckSlot = 93;
    private const string LastSlotKey = "RoomHorror.LastSlot";
    private const int CampRound = 60;
    private const int AltarPrice = 10; // 4 souls and a tenth of 60 cells

    static PlacesPlayCheck() => PlayCheck.Resume(nameof(PlacesPlayCheck), CheckSlot, Check(), 4f);

    /// <summary>The tree and the machines have given something already: souls and gifts multiply it. All blueprints are known, so no message about one comes.</summary>
    [MenuItem("Tools/Room Horror/Check Places and Souls (Play Mode)")]
    public static void Run() => PlayCheck.Start(nameof(PlacesPlayCheck), CheckSlot, slot =>
    {
        slot.BaseSeed = 12345;
        slot.Scholarship = 5000;
        slot.Machines = new List<int> { 1, 1, 1, 1 };
        slot.Blueprints = new List<MachineType> { MachineType.Press, MachineType.Grinder, MachineType.Laminator, MachineType.ScholarTable };
        slot.Resources = Price.Types.Select(type => new SaveSlot.StoredResource { Type = type, Amount = 5000 }).ToList();
        slot.Upgrades = new[] { UpgradeType.DenseCardboard, UpgradeType.QuickHands, UpgradeType.WarriorTraining, UpgradeType.LightSoles, UpgradeType.Magnifier, UpgradeType.OldMap, UpgradeType.QuietHalls }
            .Select(type => type.ToString()).ToList();
        slot.Squad = new List<CharacterRoleType> { CharacterRoleType.Worker, CharacterRoleType.Worker, CharacterRoleType.Warrior, CharacterRoleType.Scientist };
    });

    private static List<CharacterRoleProfile> Tribe => CharacterTaskManager.Instance.RegisteredCharacters;
    private static RoundManager Rounds => RoundManager.Instance;
    private static StagedDungeonGenerationManager Generator => Object.FindFirstObjectByType<StagedDungeonGenerationManager>();
    private static RoundContents Contents => Generator.GetComponent<RoundContents>();
    private static ManipulatorMode Selection => CameraManager.Instance.GetComponent<ManipulatorMode>();
    private static MessageBox Messages => Object.FindFirstObjectByType<MessageBox>(FindObjectsInactive.Include);
    private static SquadOrderRunner RunnerOf(Component unit) => unit.GetComponent<SquadOrderRunner>();
    private static Health HealthOf(CharacterRoleProfile unit) => unit.Character.CharacterHealth;
    private static CharacterRoleProfile[] Units(CharacterRoleType role) => Tribe.Where(unit => unit.Role == role).ToArray();
    private static Vector3 OnPath(int cell) => Generator.CellToWorld(Generator.Layout.Path[cell]);
    private static float Flat(Vector3 offset) => Vector3.ProjectOnPlane(offset, Vector3.up).magnitude;
    private static int Amount(ResourceType type) => CollectedResourcesManager.Instance.GetAmount(type);
    private static int Souls => Amount(ResourceType.Souls);

    /// <summary>The fire, not the corridor beside it.</summary>
    private static Vector3 Fire => RoundCamp.Current.transform.position;

    private static IEnumerator Check()
    {
        yield return AtBase();
        yield return Wait(1f);
        CheckCampPlans();
        CheckShopDeals();
        yield return CheckFirstLevels();

        yield return BeginCampRound();
        yield return CheckCache();
        yield return CheckTape();
        yield return CheckAltar();
        yield return CheckShop();
        yield return CheckReload();
        yield return CheckCamp();
        yield return CheckWarrior();
        yield return CheckOtherGifts();
        yield return CheckSaved();
        yield return CheckBounty();
        yield return CheckReturn();

        yield return CheckDroppedRound();
        yield return CheckLostRound();
        CheckPrices();
    }

    // ===== What a unit must have. The bonuses of souls and gifts are counted here from the numbers of the specs =====

    private static readonly Dictionary<SoulUpgradeType, int> Levels = SoulUpgrades.All.ToDictionary(type => type, _ => 0);
    private static AltarGifts s_gifts;

    private static float Percent(float percent) => 1f + percent / 100f;
    private static float ByGift(AltarGifts gift, float percent) => (s_gifts & gift) != 0 ? Percent(percent) : 1f;

    private static void RequireStats(string when)
    {
        Require(Rounds.Gifts == s_gifts, $"{when} the gifts must be {s_gifts}, they are {Rounds.Gifts}");
        foreach (CharacterRoleProfile unit in Tribe)
        {
            CharacterSpawner.RoleSpawnDefinition role = CharacterSpawner.Instance.GetRole(unit.Role);
            float health = Mathf.RoundToInt((role.Health + Upgrades.Of(UpgradeType.DenseCardboard) + DungeonMaster.BonusOf(MachineType.Laminator))
                * Percent(5f * Levels[SoulUpgradeType.Health]) * ByGift(AltarGifts.ThickCardboard, 50f));
            float training = unit.Role == CharacterRoleType.Warrior ? Upgrades.Of(UpgradeType.WarriorTraining) : 0f;
            float damage = role.Damage * Percent(training + DungeonMaster.BonusOf(MachineType.Grinder)) * Percent(5f * Levels[SoulUpgradeType.Damage]) * ByGift(AltarGifts.Fury, 50f);
            float swift = ByGift(AltarGifts.QuickFeet, 40f);
            float speed = Mathf.Min(16f, role.WalkSpeed * Percent(Upgrades.Of(UpgradeType.LightSoles)) * Percent(50f * (1f - Mathf.Pow(0.93f, Levels[SoulUpgradeType.Speed]))) * swift);

            float walks = unit.Character.FindAbility<CharacterMovement>().WalkSpeed;
            Require(HealthOf(unit).MaximumHealth == health && HealthOf(unit).CurrentHealth <= health && Mathf.Abs(RunnerOf(unit).Damage - damage) < 0.051f && Mathf.Abs(walks - speed) < 0.01f,
                $"{when} a {unit.Role} must have {health} health, {damage:0.0#} damage, speed {speed:0.0#}, it has {HealthOf(unit).CurrentHealth} of {HealthOf(unit).MaximumHealth}, {RunnerOf(unit).Damage}, {walks:0.0#}");
            if (!unit.Gatherer) continue;
            float work = Percent(Upgrades.Of(UpgradeType.QuickHands) + DungeonMaster.BonusOf(MachineType.Conveyor)) * Percent(5f * Levels[SoulUpgradeType.Gathering]) * swift;
            Require(Mathf.Abs(unit.Gatherer.WorkSpeed - work) < 0.01f, $"{when} a worker must gather ×{work:0.00}, it gathers ×{unit.Gatherer.WorkSpeed:0.00}");
        }
    }

    // ===== Souls =====

    private static void SetSouls(int amount)
    {
        CollectedResourcesManager.Instance.TrySpendResource(ResourceType.Souls, Souls);
        CollectedResourcesManager.Instance.AddResource(ResourceType.Souls, amount);
    }

    /// <summary>The first level of everything, with the last soul. The others have not changed.</summary>
    private static IEnumerator CheckFirstLevels()
    {
        yield return CheckNode();
        RequireStats("Before the first purchase");
        foreach (SoulUpgradeType type in SoulUpgrades.All)
        {
            SetSouls(3);
            Require(SoulUpgrades.PriceOf(type) == 4 && !SoulUpgrades.TryBuy(type) && Souls == 3 && SoulUpgrades.LevelOf(type) == 0, $"The first level of {type} costs {SoulUpgrades.PriceOf(type)} souls and must not be sold for 3");
            RequireStats("Without a purchase");
            SetSouls(4);
            Require(SoulUpgrades.TryBuy(type) && Souls == 0 && SoulUpgrades.LevelOf(type) == 1 && SoulUpgrades.PriceOf(type) == 5, $"The first level of {type}: {Souls} souls are left, level {SoulUpgrades.LevelOf(type)}, the next one costs {SoulUpgrades.PriceOf(type)}");
            Levels[type]++;
            RequireStats($"With {type}");
            Require(Stored().SoulLevels.Sum() == Levels.Values.Sum(), $"The slot file has {Stored().SoulLevels.Sum()} levels instead of {Levels.Values.Sum()}");
        }
        Require(Mathf.Abs(SoulUpgrades.BonusAt(SoulUpgradeType.Speed, 1) - 3.5f) < 0.05f, $"The first level of the speed gives {SoulUpgrades.BonusAt(SoulUpgradeType.Speed, 1)} %");
        Require(SlotSummary.Text(SaveSlot.Current, null).Contains(Loc.F("Усилений за души: {0}", 4)), "The summary of the slot must tell about 4 levels: " + SlotSummary.Text(SaveSlot.Current, null));
        Debug.Log("[PlacesPlayCheck] the first levels for souls work");
    }

    /// <summary>The table of the spec: what so many levels of one upgrade have cost and what the next one costs.</summary>
    private static void CheckPrices()
    {
        var table = new Dictionary<int, (int spent, int next)> { { 1, (4, 5) }, { 10, (84, 18) }, { 20, (461, 78) }, { 30, (2121, 343) } };
        int spent = 4, last = SoulUpgrades.PriceOf(SoulUpgradeType.Damage);
        SetSouls(5000);
        for (int level = 1;; level++)
        {
            int price = SoulUpgrades.PriceOf(SoulUpgradeType.Damage), souls = Souls;
            Require(price >= last, $"Level {level + 1} costs {price}, the one before {last}");
            if (table.TryGetValue(level, out var row)) Require(spent == row.spent && price == row.next, $"{level} levels have cost {spent} souls instead of {row.spent}, the next one costs {price} instead of {row.next}");
            if (level == 30) break;
            Require(SoulUpgrades.TryBuy(SoulUpgradeType.Damage) && souls - Souls == price, $"Level {level + 1} for {price} souls has taken {souls - Souls}");
            spent += last = price;
        }
        Levels[SoulUpgradeType.Damage] = 30;
        for (; Levels[SoulUpgradeType.Speed] < 10; Levels[SoulUpgradeType.Speed]++) Require(SoulUpgrades.TryBuy(SoulUpgradeType.Speed), "A level of the speed was not sold");
        RequireStats("With 30 levels of damage and 10 of speed");
        Require(Mathf.Abs(SoulUpgrades.BonusAt(SoulUpgradeType.Speed, 10) - 26f) < 0.5f && SoulUpgrades.BonusAt(SoulUpgradeType.Speed, 1000) <= 50f,
            $"Ten levels of the speed give {SoulUpgrades.BonusAt(SoulUpgradeType.Speed, 10)} %, a thousand {SoulUpgrades.BonusAt(SoulUpgradeType.Speed, 1000)} %");
        Require(SlotSummary.Text(SaveSlot.Current, null).Contains(Loc.F("Усилений за души: {0}", Levels.Values.Sum())), "The summary of the slot must tell about all levels: " + SlotSummary.Text(SaveSlot.Current, null));
        Debug.Log("[PlacesPlayCheck] the prices of the levels work");
    }

    // ===== The plan of the round =====

    private static RoundLayout Plan(int seed, int length, RoundPerks perks)
    {
        RectInt cells = Generator.BaseCells;
        return RoundLayout.Generate(seed, cells, cells.min + cells.size / 2 + Vector2Int.right * (cells.width / 2), Vector2Int.right, length, perks);
    }

    /// <summary>The cell of the main way the short passage of the camp begins at, -1 when there is none so near.</summary>
    private static int JunctionOf(RoundLayout layout)
    {
        RoundLayout.Room camp = layout.Rooms.First(room => room.Kind == RoundLayout.RoomKind.Camp);
        return Enumerable.Range(2, 2).Select(steps => layout.Path.IndexOf(camp.Door + camp.Outward * steps)).DefaultIfEmpty(-1).Max();
    }

    /// <summary>The camp is there only with its upgrade and from 60 cells, about the middle of the way, one or two cells aside from it.</summary>
    private static void CheckCampPlans()
    {
        for (int seed = 0; seed < 20; seed++)
        {
            bool HasCamp(int length, RoundPerks perks) => Plan(seed, length, perks | RoundPerks.Buildings).Rooms.Any(room => room.Kind == RoundLayout.RoomKind.Camp);
            Require(!HasCamp(59, RoundPerks.Camp) && !HasCamp(CampRound, RoundPerks.None), $"Seed {seed}: a camp in 59 cells or without its upgrade");
            RoundLayout layout = Plan(seed, CampRound, RoundPerks.Camp | RoundPerks.Buildings);
            Require(layout.Rooms.Count(room => room.Kind == RoundLayout.RoomKind.Camp) == 1, $"Seed {seed}: a long round must have one camp");
            int step = JunctionOf(layout) + 1;
            Require(step >= CampRound * 0.4f && step <= CampRound * 0.6f, $"Seed {seed}: the way to the camp leaves the main one at its cell {step} of {CampRound}");
        }
    }

    /// <summary>The node costs a point, 160 cardboard and 50 iron. The next round has the camp.</summary>
    private static IEnumerator CheckNode()
    {
        UpgradeTree.Node node = Upgrades.Current.Tree.Nodes.First(each => each.Type == UpgradeType.Camp);
        int points = Upgrades.Current.Points, cardboard = Amount(ResourceType.Wood), iron = Amount(ResourceType.Metal);
        Require((StagedDungeonGenerationManager.NextPerks & RoundPerks.Camp) == 0, "There is a camp before its upgrade is learnt");
        Require(Upgrades.Current.TryLearn(node), "The camp was not learnt");
        Require(points - Upgrades.Current.Points == 1 && cardboard - Amount(ResourceType.Wood) == 160 && iron - Amount(ResourceType.Metal) == 50,
            $"The camp has cost {points - Upgrades.Current.Points} points, {cardboard - Amount(ResourceType.Wood)} cardboard, {iron - Amount(ResourceType.Metal)} iron");
        Require((StagedDungeonGenerationManager.NextPerks & RoundPerks.Camp) != 0, "The next round has no camp");
        yield return null;
    }

    private enum End { Empty, Cache, Altar, Shop }

    /// <summary>What lies in the dead ends of a round: the game takes it from the same numbers.</summary>
    private static End[] EndsOf(int seed, RoundLayout layout) => layout.DeadEnds.Select((_, i) =>
    {
        UnityEngine.Random.InitState(seed + 5000 + i);
        int dice = UnityEngine.Random.Range(0, 100);
        return dice < 35 ? End.Cache : dice < 50 ? End.Altar : dice < 65 ? End.Shop : End.Empty;
    }).ToArray();

    /// <summary>The next round gets the first plan that fits: the game takes its seed from the same chance.</summary>
    private static IEnumerator BeginRound(int distance, Func<RoundLayout, End[], bool> fits)
    {
        RoundPerks perks = StagedDungeonGenerationManager.NextPerks;
        int chance = Enumerable.Range(0, 3000).First(i =>
        {
            UnityEngine.Random.InitState(i);
            int seed = UnityEngine.Random.Range(int.MinValue, int.MaxValue);
            RoundLayout layout = Plan(seed, distance, perks);
            return layout != null && fits(layout, EndsOf(seed, layout));
        });
        UnityEngine.Random.InitState(chance);
        Require(Rounds.StartRound(distance, CorridorSide.East), "The round was not started");
        yield return Built(RoundState.Running, "the round was not built");
    }

    /// <summary>A camp with a straight piece of the corridor behind it, a tape, an altar, a shop and two caches, one of them much farther than the other.</summary>
    private static IEnumerator BeginCampRound()
    {
        yield return BeginRound(CampRound, (layout, ends) =>
        {
            int[] caches = layout.DeadEnds.Where((_, i) => ends[i] == End.Cache).Select(layout.DepthOf).ToArray();
            return ends.Contains(End.Altar) && ends.Contains(End.Shop) && caches.Length >= 2 && caches.Max() - caches.Min() >= 20
                && layout.Rooms.Any(room => room.Kind == RoundLayout.RoomKind.Tape) && JunctionOf(layout) is int junction && junction > 0
                && layout.Path.Skip(junction).Take(5).All(layout.Corridor.Contains);
        });

        RoundLayout.Room camp = Generator.Layout.Rooms.First(room => room.Kind == RoundLayout.RoomKind.Camp);
        Require(Rounds.Enemies.All(enemy => !camp.Contains(FogOfWar.Current.CellOf(enemy.transform.position))), "There are enemies in the camp");
        Require(Contents.Places.Values.Any(place => place.Type == RoundPlace.Kind.Altar) && Contents.Places.Values.Any(place => place.Type == RoundPlace.Kind.Shop), "The dead ends have no altar or no shop: " + PlacesNow());

        // Nothing is seen or works until the fog is gone.
        List<Component> things = Contents.Places.Values.Cast<Component>().Concat(Contents.Finds.Values).ToList();
        Require(!RoundCamp.Current && things.All(thing => thing.gameObject.activeInHierarchy == FogOfWar.Current.IsOpen(thing.transform.position)) && things.Count(thing => !thing.gameObject.activeInHierarchy) > 3,
            "The camp and the things of the round must sleep in the fog");
        FogOfWar.Current.Look(Generator.Layout.Path[0], 10000);
        RemoveEnemies();
        yield return null;
        Require(RoundCamp.Current, "The camp has not come out of the fog");
        Light fire = RoundCamp.Current.GetComponentInChildren<Light>();
        Require(fire && fire.enabled && fire.intensity > 0f && fire.color.r > fire.color.b, "The camp has no warm light");
        // The things of hidden rooms are behind their walls.
        foreach (Component thing in things.Where(thing => FogOfWar.Current.IsOpen(thing.transform.position)).Append(RoundCamp.Current)) RequireOnMap(thing);
        Debug.Log("[PlacesPlayCheck] the round has " + PlacesNow());
    }

    /// <summary>The map is a picture from above: it shows the drawing of a thing that is awake and on a layer its camera takes.</summary>
    private static void RequireOnMap(Component thing)
    {
        Camera map = Object.FindFirstObjectByType<RealtimeMinimapController>(FindObjectsInactive.Include).MinimapCamera;
        SpriteRenderer picture = thing.GetComponentsInChildren<SpriteRenderer>().FirstOrDefault(each => (map.cullingMask & 1 << each.gameObject.layer) != 0);
        Require(thing.gameObject.activeInHierarchy && picture && picture.enabled && picture.sprite, $"The map does not show {thing.name} at {thing.transform.position}");
    }

    /// <summary>Only the places are checked. The ones without the fog over them would come to the tribe.</summary>
    private static void RemoveEnemies()
    {
        foreach (Health enemy in Rounds.Enemies) enemy.gameObject.SetActive(false);
    }

    /// <summary>Everything the slot must bring back.</summary>
    private static string PlacesNow() => string.Join("; ", Contents.Places.OrderBy(place => place.Key).Select(place =>
            $"{place.Key} {place.Value.Type} {place.Value.transform.position:F1} used {place.Value.IsUsed} [{string.Join(", ", place.Value.Gifts)}{string.Join(", ", place.Value.Deals.Select((deal, i) => $"{DealOf(deal)} made {place.Value.MadeOf(i)}"))}]"))
        + "; " + string.Join(", ", Contents.Finds.OrderBy(find => find.Key).Select(find => $"{find.Key} {Contents.SpotOf(find.Key).kind} {Contents.SpotOf(find.Key).cell} {(find.Value && !find.Value.IsTaken ? find.Value.Loot.ToString() : "taken")}"));

    // ===== Caches and the tape =====

    private static RoundFind[] CachesInSight => Contents.Finds.Values.Where(find => find && find.Type == RoundFind.Kind.Cache && find.gameObject.activeInHierarchy)
        .OrderBy(DepthOf).ToArray();

    private static int DepthOf(Component thing) => Generator.Layout.DepthOf(FogOfWar.Current.CellOf(thing.transform.position));

    private static int[] InStock() => Price.Types.Select(Amount).ToArray();

    /// <summary>How rich a cache is, whatever lies in it: 40 cardboard are worth 16 iron or 7 circuits.</summary>
    private static float RichnessOf(RoundFind cache) => cache.Loot.Cardboard / 40f + cache.Loot.Iron / 16f + cache.Loot.Circuits / 7f;

    /// <summary>Somebody comes near, that is enough.</summary>
    private static IEnumerator Take(RoundFind find)
    {
        CharacterRoleProfile unit = Tribe[0];
        Put(unit, find.transform.position + Vector3.right * 1.1f);
        yield return Until(() => find.IsTaken, 2f, () => $"nobody takes the {find.Type} at {find.transform.position}, a worker is at {unit.transform.position}");
        yield return null;
    }

    private static float s_farthestRichness;

    private static IEnumerator CheckCache()
    {
        RoundFind[] caches = CachesInSight;
        foreach (RoundFind cache in caches)
            Require(Price.Types.Where((_, i) => cache.Loot[i] > 0).Count() == 1, $"One kind of resource must lie in a cache, there is {cache.Loot}");
        RoundFind near = caches.First(), far = caches.Last();
        s_farthestRichness = RichnessOf(far);
        Require(DepthOf(far) - DepthOf(near) >= 20 && RichnessOf(far) > RichnessOf(near), $"The cache {DepthOf(far)} cells away has {far.Loot}, the one {DepthOf(near)} cells away {near.Loot}");

        int[] before = InStock();
        float start = Time.unscaledTime;
        Price loot = near.Loot;
        yield return Take(near);
        Require(Price.Types.Select((type, i) => Amount(type) - before[i] == loot[i]).All(isRight => isRight), $"A cache with {loot} has given {string.Join(" ", InStock().Zip(before, (now, then) => now - then))}");
        Require(Started(SoundId.FindTaken) >= start, "A taken cache is silent");
        yield return RequireTold(Loc.F("Тайник: {0}", loot));
        Debug.Log($"[PlacesPlayCheck] a cache has given {loot}");
    }

    private static IEnumerator CheckTape()
    {
        RoundFind tape = Contents.Finds.Values.First(find => find && find.Type == RoundFind.Kind.Tape && find.gameObject.activeInHierarchy);
        yield return Click(tape);
        Require(!tape.IsTaken && Rounds.Tapes == 0, "A click from afar must not take the tape");
        yield return RequireTold(Loc.T("Скотч спасает от смерти: пошлите сюда юнита"));
        yield return Take(tape);
        Require(Rounds.Tapes == 1 && Messages.IsOpen && Messages.Current.Title == Loc.T("Моток скотча"), $"A taken tape: {Rounds.Tapes} rolls, a message is open: {Messages.IsOpen}");
        CloseMessages();
        yield return RequireShown<RoundWindow>(Loc.F("Скотч: {0}", 1));
    }

    // ===== Altars =====

    private static readonly Dictionary<AltarGifts, string> GiftTitles = new Dictionary<AltarGifts, string>
        { { AltarGifts.Fury, "Ярость" }, { AltarGifts.ThickCardboard, "Толстый картон" }, { AltarGifts.QuickFeet, "Быстрые ноги" }, { AltarGifts.Bounty, "Щедрость" } };

    private static PlaceWindow Window => Object.FindFirstObjectByType<PlaceWindow>();
    private static ShopRow[] Rows => Window.GetComponentsInChildren<ShopRow>();

    private static void Press(Button button)
    {
        Require(button.interactable, $"The button {button.name} of {button.transform.parent.name} is off");
        button.onClick.Invoke();
    }

    /// <summary>The player's click opens the window of this very place.</summary>
    private static IEnumerator OpenWindow(RoundPlace place, string title)
    {
        if (Window) Object.FindFirstObjectByType<Desktop>().Close(Window.GetComponent<DesktopWindow>());
        yield return Click(place);
        Require(Window && Window.Place == place, $"The click on {place.name} opens no window");
        Require(Rows.Length == 3 && Window.GetComponent<DesktopWindow>().TitleBar.GetComponentInChildren<TMP_Text>().text == Loc.T(title), $"The window must be called {title} and have three offers, it has {Rows.Length}");
    }

    /// <summary>The window looks at the stock four times a second.</summary>
    private static IEnumerator Refreshed()
    {
        float end = Time.unscaledTime + 0.3f;
        while (Time.unscaledTime < end) yield return null;
    }

    private static IEnumerator TakeGift(RoundPlace altar, AltarGifts gift, int price)
    {
        yield return OpenWindow(altar, "Алтарь");
        int offer = altar.Gifts.ToList().IndexOf(gift);
        Require(altar.Gifts.Distinct().Count() == 3 && Rows.Select(row => row.Title.text).SequenceEqual(altar.Gifts.Select(each => Loc.T(GiftTitles[each]))), "The window does not show the three gifts of the altar");
        Require(altar.GiftPrice == price, $"A gift costs {altar.GiftPrice} souls instead of {price}");

        SetSouls(price - 1);
        yield return Refreshed();
        Require(!Rows[offer].Buy.interactable && !altar.TryTakeGift(gift) && Souls == price - 1 && !altar.IsUsed, $"A gift for {price} souls must not be sold for {Souls}");
        SetSouls(price + 100);
        yield return Refreshed();
        string sounds = SoundsOf(() => Press(Rows[offer].Buy));
        s_gifts |= gift;
        Require(altar.IsUsed && Souls == 100 && sounds == "AltarGift", $"{gift}: the altar is used {altar.IsUsed}, {Souls} souls are left of {price + 100}, it sounds like '{sounds}'");
        RequireStats($"With {gift}");
        Require(Rows.All(row => !row.Buy.interactable) && altar.Gifts.All(each => !altar.TryTakeGift(each)) && Souls == 100, "One altar has given more than one gift");
        yield return RequireShown<RoundWindow>(string.Join(", ", GiftTitles.Where(each => (s_gifts & each.Key) != 0).Select(each => Loc.T(each.Value).ToLower())));
    }

    private static IEnumerator CheckAltar()
    {
        RoundPlace altar = Contents.Places.Values.First(place => place.Type == RoundPlace.Kind.Altar && place.gameObject.activeInHierarchy);
        yield return TakeGift(altar, altar.Gifts.First(gift => gift != AltarGifts.Bounty), AltarPrice); // its number comes later, it would change the cargo
        Require(Stored().Round.Gifts == s_gifts, $"The slot file has the gifts {Stored().Round.Gifts} instead of {s_gifts}");
        Debug.Log($"[PlacesPlayCheck] the altar has given {s_gifts}");
    }

    /// <summary>An altar of the check at the base that offers this gift: one round has one or two of its own.</summary>
    private static RoundPlace PutAltar(AltarGifts gift, int distance)
    {
        RoundPlace altar = Object.Instantiate(AssetDatabase.LoadAssetAtPath<RoundPlace>("Assets/Prefabs/Finds/Altar.prefab"), Generator.CellToWorld(new Vector2Int(-3, 3)), Quaternion.identity, Generator.RoundRoot);
        do altar.Setup(distance, false, _ => 0); while (!altar.Gifts.Contains(gift));
        return altar;
    }

    // ===== Shops =====

    private static string DealOf(RoundPlace.Deal deal) => $"{deal.GiveAmount} {deal.Give} for {deal.GetAmount} {deal.Get}";

    /// <summary>Every deal of the spec is met, those with circuits only from 60 cells, and one of three always gives souls.</summary>
    private static void CheckShopDeals()
    {
        string[] always = { "150 Wood for 6 Souls", "60 Metal for 8 Souls", "120 Wood for 40 Metal", "50 Metal for 140 Wood" }, far = { "90 Metal for 25 Circuits", "20 Circuits for 12 Souls" };
        var shop = Object.Instantiate(AssetDatabase.LoadAssetAtPath<RoundPlace>("Assets/Prefabs/Finds/Shop.prefab"));
        foreach (int distance in new[] { 20, 59, 60, 150 })
        {
            var met = new HashSet<string>();
            for (int i = 0; i < 100; i++)
            {
                shop.Setup(distance, false, _ => 0);
                Require(shop.Deals.Count == 3 && shop.Deals.Select(DealOf).Distinct().Count() == 3 && shop.Deals.Any(deal => deal.Get == ResourceType.Souls), "A shop has " + string.Join(", ", shop.Deals.Select(DealOf)));
                met.UnionWith(shop.Deals.Select(DealOf));
            }
            Require(met.SetEquals(distance < 60 ? always : always.Concat(far)), $"The shops of {distance} cells exchange " + string.Join(", ", met));
        }
        Object.Destroy(shop.gameObject);
    }

    private static IEnumerator CheckShop()
    {
        RoundPlace shop = Contents.Places.Values.First(place => place.Type == RoundPlace.Kind.Shop && place.gameObject.activeInHierarchy);
        yield return OpenWindow(shop, "Лавка");
        RoundPlace.Deal deal = shop.Deals[0];
        for (int i = 1; i <= RoundPlace.DealLimit; i++)
        {
            yield return null; // two sounds of one frame could not be told apart
            int gives = Amount(deal.Give), gets = Amount(deal.Get);
            string sounds = SoundsOf(() => Press(Rows[0].Buy));
            Require(gives - Amount(deal.Give) == deal.GiveAmount && Amount(deal.Get) - gets == deal.GetAmount && shop.MadeOf(0) == i && sounds == "ShopDeal",
                $"{DealOf(deal)}: {gives - Amount(deal.Give)} are given, {Amount(deal.Get) - gets} got, made {shop.MadeOf(0)} times, it sounds like '{sounds}'");
        }
        Require(RoundPlace.DealLimit == 3 && !Rows[0].Buy.interactable && !shop.TryTrade(0) && shop.MadeOf(0) == 3, "One deal can be made more than three times");

        // Without the resource there is no deal.
        deal = shop.Deals[1];
        int stock = Amount(deal.Give);
        CollectedResourcesManager.Instance.TrySpendResource(deal.Give, stock);
        CollectedResourcesManager.Instance.AddResource(deal.Give, deal.GiveAmount - 1);
        yield return Refreshed();
        Require(!Rows[1].Buy.interactable && !shop.TryTrade(1) && shop.MadeOf(1) == 0 && Amount(deal.Give) == deal.GiveAmount - 1, $"{DealOf(deal)} is made without the resource");
        CollectedResourcesManager.Instance.AddResource(deal.Give, stock);
        yield return Refreshed();
        Press(Rows[1].Buy);
        Require(shop.MadeOf(1) == 1, $"{DealOf(deal)} is not made");
        Debug.Log("[PlacesPlayCheck] the shop exchanges");
    }

    // ===== Save slot =====

    /// <summary>The game is closed in the middle of the round.</summary>
    private static IEnumerator CheckReload()
    {
        string places = PlacesNow();
        int souls = Souls;
        Require(places.Contains("used True") && places.Contains("made 3") && places.Contains("taken"), "Nothing is taken before loading: " + places);
        int lastSlot = PlayerPrefs.GetInt(LastSlotKey, 0);
        Require(Rounds.SwitchSlot(CheckSlot), "The slot was not written");
        PlayerPrefs.SetInt(LastSlotKey, lastSlot);
        yield return AfterLoading(RoundState.Running);
        RemoveEnemies();
        Require(PlacesNow() == places, $"The places were '{places}', after loading '{PlacesNow()}'");
        Require(Rounds.Tapes == 1 && Souls == souls, $"After loading there are {Rounds.Tapes} rolls of tape and {Souls} souls instead of {souls}");
        RequireStats("After loading");
        Require(Tribe.Count == 4 && Tribe.All(unit => HealthOf(unit).CurrentHealth == HealthOf(unit).MaximumHealth), "The tribe has lost its health with the loading");
        Require(!Window, "The window of a place is open after loading");
        yield return OpenWindow(Contents.Places.Values.First(place => place.IsUsed), "Алтарь");
        Require(Rows.All(row => !row.Buy.interactable), "A used altar offers its gifts again after loading");
        Debug.Log("[PlacesPlayCheck] the slot brings the places back");
    }

    private static IEnumerator AfterLoading(RoundState state)
    {
        yield return null;
        yield return null;
        yield return Built(state, $"the game is not {state} after loading");
        yield return Wait(0.5f);
    }

    // ===== The camp =====

    /// <summary>One worker unloads at the camp, another one, near the base, at the dungeon master. Then the camp heals as the base does, the corridor does not.</summary>
    private static IEnumerator CheckCamp()
    {
        CharacterRoleProfile[] workers = Units(CharacterRoleType.Worker);
        CharacterRoleProfile atCamp = workers[0], atBase = workers[1];
        RoundLayout.Room camp = Generator.Layout.Rooms.First(room => room.Kind == RoundLayout.RoomKind.Camp);
        Vector2Int side = new Vector2Int(camp.Outward.y, camp.Outward.x);
        var prefab = AssetDatabase.LoadAssetAtPath<ResourceNode>("Assets/Prefabs/Resources/ResourceWood.prefab");
        // In the far corner: the way in stays free.
        ResourceNode node = Object.Instantiate(prefab, Generator.CellToWorld(camp.Center - camp.Outward + side) + Vector3.up * prefab.transform.position.y, Quaternion.identity);
        yield return null;

        Put(atCamp, Generator.CellToWorld(camp.Door + camp.Outward));
        atCamp.Gatherer.SetCargo(ResourceType.Wood, atCamp.Gatherer.Capacity);
        Put(atBase, OnPath(1));
        atBase.Gatherer.SetCargo(ResourceType.Metal, atBase.Gatherer.Capacity);
        int wood = Amount(ResourceType.Wood), metal = Amount(ResourceType.Metal), load = atCamp.Gatherer.Capacity;
        float start = Time.unscaledTime;
        CameraManager.Instance.TeleportTargetTo(Fire); // farther away the cargo is silent
        Require(RunnerOf(atCamp).TryGather(node) && RunnerOf(atBase).TryGather(node), "A worker has refused to gather");
        yield return Until(() =>
        {
            Require(atBase.Gatherer.Cargo > 0 || Rounds.IsAtBase(atBase), "The cargo has gone away before the worker is at the base: " + Describe(atBase));
            Require(!Rounds.IsAtBase(atCamp), "The worker carries its cargo past the camp: " + Describe(atCamp));
            foreach (CharacterRoleProfile worker in workers)
                if (worker.Gatherer.Cargo == 0) RunnerOf(worker).CancelOrder(); // it would go back for more
            return workers.All(worker => worker.Gatherer.Cargo == 0);
        }, 30f, () => "the cargo is not delivered: " + Describe(atCamp, atBase));
        Require(Amount(ResourceType.Wood) == wood + load && Amount(ResourceType.Metal) == metal + atBase.Gatherer.Capacity,
            $"A full load of {load} cardboard and {atBase.Gatherer.Capacity} iron has given {Amount(ResourceType.Wood) - wood} and {Amount(ResourceType.Metal) - metal}");
        Require(Started(SoundId.CargoDelivered) > start, "The cargo is left at the camp without a sound");
        Object.Destroy(node.gameObject);
        yield return null;

        foreach (CharacterRoleProfile worker in workers)
        {
            RunnerOf(worker).CancelOrder();
            worker.Gatherer.SetCargo(ResourceType.Wood, 0);
            HealthOf(worker).SetHealth(50f);
        }
        Put(atCamp, Fire + Vector3.right * 2f);
        Put(atBase, OnPath(JunctionOf(Generator.Layout)));
        start = Time.time;
        yield return Wait(6f);
        float lasted = Time.time - start, healed = HealthOf(atCamp).CurrentHealth - 50f;
        Require(Mathf.Abs(healed - lasted) <= 1f, $"The camp has given {healed} health in {lasted:0.0} seconds, the base gives one in a second: " + Describe(atCamp));
        Require(HealthOf(atBase).CurrentHealth == 50f, "The camp heals in the corridor: " + Describe(atBase));
        Debug.Log("[PlacesPlayCheck] the camp takes cargo and heals");
    }

    /// <summary>It leaves its fight for the camp, not for the base, and comes back to the enemy when it is whole.</summary>
    private static IEnumerator CheckWarrior()
    {
        CharacterRoleProfile warrior = Units(CharacterRoleType.Warrior).Single();
        SquadOrderRunner runner = RunnerOf(warrior);
        int junction = JunctionOf(Generator.Layout);
        Health enemy = AddEnemies(OnPath(junction + 4)).GetComponentInChildren<Health>();
        RunnerOf(enemy).enabled = false; // a target that does not hit back
        enemy.MaximumHealth = 100000f; // the warrior goes on hitting for up to a second after it is wounded
        IEnumerator Fight(string why) => Until(() =>
        {
            enemy.ResetHealthToMaxHealth();
            return runner.Target == enemy;
        }, 25f, () => why + ": " + Describe(warrior));

        Put(warrior, OnPath(junction + 2));
        Require(runner.TryMove(OnPath(junction + 2)), "The warrior has refused to go");
        runner.CancelOrder();
        yield return Fight("the warrior does not fight at its post");
        HealthOf(warrior).SetHealth(HealthOf(warrior).MaximumHealth * 0.2f);
        yield return Until(() => runner.Current == Order.None && RoundCamp.IsAt(warrior.transform.position), 15f, () => "the wounded warrior does not come to the camp: " + Describe(warrior));
        float before = HealthOf(warrior).CurrentHealth;
        yield return Wait(3f);
        Require(RoundCamp.IsAt(warrior.transform.position) && HealthOf(warrior).CurrentHealth >= before + 2f, "The warrior does not recover at the camp: " + Describe(warrior));
        HealthOf(warrior).SetHealth(HealthOf(warrior).MaximumHealth - 2f);
        yield return Until(() =>
        {
            enemy.ResetHealthToMaxHealth();
            Require(!Rounds.IsAtBase(warrior), "The warrior has gone to the base: " + Describe(warrior));
            Require(HealthOf(warrior).CurrentHealth >= HealthOf(warrior).MaximumHealth || RoundCamp.IsAt(warrior.transform.position), "The warrior leaves the camp before it is whole: " + Describe(warrior));
            return runner.Target == enemy;
        }, 25f, () => $"the warrior does not come back to the enemy at {(enemy ? $"{enemy.transform.position:F1}, health {enemy.CurrentHealth}, active {enemy.isActiveAndEnabled}" : "nowhere")}, its post is {OnPath(junction + 2):F1}: " + Describe(warrior));
        Object.Destroy(enemy.transform.parent.gameObject);
        yield return null;
        Debug.Log("[PlacesPlayCheck] the warrior recovers at the camp");
    }

    // ===== The other gifts, the tape at work =====

    private static IEnumerator CheckOtherGifts()
    {
        foreach (AltarGifts gift in GiftTitles.Keys.Where(gift => (s_gifts & gift) == 0).ToList())
        {
            RoundPlace altar = PutAltar(gift, CampRound);
            yield return null;
            // A gift that works already is not sold twice.
            foreach (AltarGifts taken in altar.Gifts.Where(each => (s_gifts & each) != 0)) Require(!altar.TryTakeGift(taken) && !altar.IsUsed, $"{taken} is sold twice");
            yield return TakeGift(altar, gift, AltarPrice);
            Object.Destroy(altar.gameObject);
            yield return null;
        }

        yield return Refreshed();
        Require(!Window, "The window stays open without its altar");
        int count = Tribe.Count;
        Require(DungeonMaster.Current.TryMakeTribesman(CharacterRoleType.Worker) && Tribe.Count == count + 1, "A worker was not made");
        yield return null;
        RequireStats("A new worker of the round");
        Debug.Log("[PlacesPlayCheck] all gifts work");
    }

    private static void Hit(CharacterRoleProfile unit, float damage) => HealthOf(unit).Damage(damage, null, 0f, 0f, Vector3.zero);

    /// <summary>Two rolls, three deadly blows. Several blows of one moment take one roll.</summary>
    private static IEnumerator CheckSaved()
    {
        yield return AddTape();
        Require(Rounds.Tapes == 2, $"Two rolls are found, {Rounds.Tapes} are kept");
        yield return RequireShown<RoundWindow>(Loc.F("Скотч: {0}", 2));

        CharacterRoleProfile unit = Units(CharacterRoleType.Worker).Last();
        float whole = HealthOf(unit).MaximumHealth;
        int count = Tribe.Count, lost = SaveSlot.Current.UnitsLost;
        HealthOf(unit).ResetHealthToMaxHealth();
        Hit(unit, 1f);
        Require(Rounds.Tapes == 2 && HealthOf(unit).CurrentHealth == whole - 1f, "A blow that does not kill must not take the tape: " + Describe(unit));
        for (int left = 1; left >= 0; left--)
        {
            string sounds = SoundsOf(() =>
            {
                Hit(unit, 10000f);
                Hit(unit, 10000f);
            });
            Require(Rounds.Tapes == left && HealthOf(unit).CurrentHealth == Mathf.Round(whole * 5f) / 10f && sounds.Contains("TapeSaved") && !sounds.Contains("TribeDeath"),
                $"A deadly blow: {Rounds.Tapes} rolls are left instead of {left}, it sounds like '{sounds}': " + Describe(unit));
            yield return RequireTold(Loc.F("Скотч спас: {0}", unit.DisplayName));
            yield return Wait(0.5f);
        }
        Rounds.SaveProgress();
        Require(Stored().Round.Tapes == 0 && SaveSlot.Current.UnitsLost == lost && Tribe.Count == count, "The saved one is counted as dead, or the slot still has the tape");
        Hit(unit, 10000f);
        yield return Until(() => Tribe.Count == count - 1, 5f, () => "without tape the deadly blow does not kill: " + Describe(unit));
        Require(SaveSlot.Current.UnitsLost == lost + 1, "The dead one is not counted");
        Debug.Log("[PlacesPlayCheck] the tape saves");
    }

    private static IEnumerator AddTape()
    {
        RoundFind tape = Object.Instantiate(AssetDatabase.LoadAssetAtPath<RoundFind>("Assets/Prefabs/Finds/Tape.prefab"), Generator.CellToWorld(new Vector2Int(3, -3)), Quaternion.identity, Generator.RoundRoot);
        yield return null;
        yield return Take(tape);
        CloseMessages();
    }

    /// <summary>Half as much again of the cargo, of a cache, of what the magnifier finds and of the reward for the boss. Not of the souls.</summary>
    private static IEnumerator CheckBounty()
    {
        CharacterRoleProfile worker = Units(CharacterRoleType.Worker)[0];
        int[] before = InStock();
        string Gained() => string.Join(" ", InStock().Zip(before, (now, then) => now - then));
        worker.Gatherer.SetCargo(ResourceType.Wood, 20);
        Put(worker, Fire + Vector3.right * 2f);
        yield return Until(() => worker.Gatherer.Cargo == 0, 1f, () => "the cargo is not taken at the camp: " + Describe(worker));
        Require(Gained() == "30 0 0", "20 cardboard with «Щедрость» have given " + Gained());

        RoundFind cache = CachesInSight.Last();
        before = InStock();
        Price loot = cache.Loot * 1.5f;
        yield return Take(cache);
        Require(Gained() == $"{loot.Cardboard} {loot.Iron} {loot.Circuits}", $"A cache with «Щедрость» has given {Gained()} instead of {loot}");

        before = InStock();
        for (int i = 0; i < 1000 && Gained() == "0 0 0"; i++) Upgrades.Current.Search(OnPath(0));
        Require(Gained() == "15 0 0", "The magnifier with «Щедрость» has found " + Gained());

        Health enemy = Rounds.Enemies.First(each => each != Rounds.Boss), boss = Rounds.Boss;
        int souls = Souls;
        foreach (Health target in new[] { enemy, boss })
        {
            target.gameObject.SetActive(true);
            RunnerOf(target).enabled = false;
        }
        before = InStock();
        while (enemy.CurrentHealth > 0f) enemy.Damage(10000f, null, 0f, 0f, Vector3.zero); // the first blow may only break a shield
        Require(Souls == souls + 1 && Gained() == "0 0 0", $"A dead enemy has given {Souls - souls} souls and {Gained()}");
        boss.Damage(10000f, null, 0f, 0f, Vector3.zero);
        Price reward = RoundManager.BossReward(CampRound, Generator.Perks) * 1.5f;
        Require(Rounds.BossIsDead && Souls == souls + 2 && Gained() == $"{reward.Cardboard} {reward.Iron} {reward.Circuits}", $"The boss is dead: {Rounds.BossIsDead}, it has given {Souls - souls - 1} souls and {Gained()} instead of {reward}");
        CloseMessages();
        Debug.Log("[PlacesPlayCheck] «Щедрость» works");
    }

    // ===== The end of the round =====

    /// <summary>The camp is not the base: the tribe leaves it, and one who stays there does not let the round end.</summary>
    private static IEnumerator CheckReturn()
    {
        yield return AddTape();
        CharacterRoleProfile stays = Units(CharacterRoleType.Scientist)[0], worker = Units(CharacterRoleType.Worker)[0];
        for (int i = 0; i < Tribe.Count; i++)
        {
            RunnerOf(Tribe[i]).CancelOrder();
            Put(Tribe[i], Fire + Quaternion.Euler(0f, 90f * i, 0f) * Vector3.forward * 2f);
        }
        yield return null;
        Press(Object.FindFirstObjectByType<RoundWindow>().GetComponentsInChildren<Button>().First(button => button.GetComponentInChildren<TMP_Text>()?.text == Loc.T("Вернуться на базу")));
        worker.Gatherer.SetCargo(ResourceType.Wood, 20);
        int wood = Amount(ResourceType.Wood);
        Require(Rounds.State == RoundState.Returning && Tribe.All(unit => RunnerOf(unit).Current == Order.Return), "Everybody must go home from the camp: " + Describe(Tribe.ToArray()));
        RunnerOf(stays).enabled = false;
        HealthOf(stays).SetHealth(50f);
        yield return Until(() => Tribe.All(unit => unit == stays || Rounds.IsAtBase(unit)), 60f, () => "the tribe has not come home from the camp: " + Describe(Tribe.ToArray()));
        yield return Wait(2f);
        Require(Rounds.State == RoundState.Returning && RoundCamp.IsAt(stays.transform.position) && HealthOf(stays).CurrentHealth == 50f, $"One is still at the camp, it is not the base: the round is {Rounds.State}, " + Describe(stays));
        yield return Until(() => Amount(ResourceType.Wood) == wood + 30, 10f, () => $"20 cardboard brought home with «Щедрость» have given {Amount(ResourceType.Wood) - wood}: " + Describe(worker));
        RunnerOf(stays).enabled = true;
        yield return Built(RoundState.AtBase, "the round is not closed when the last one is at home");
        RequireNothingLeft("After the return");
        Require(!RoundCamp.Current, "The camp has outlived its round");
        Debug.Log("[PlacesPlayCheck] the tribe comes home");
    }

    private static void RequireNothingLeft(string when)
    {
        s_gifts = AltarGifts.None;
        Require(Rounds.Tapes == 0, $"{when} {Rounds.Tapes} rolls of tape are left");
        RequireStats(when);
        Require(Tribe.All(unit => HealthOf(unit).CurrentHealth == HealthOf(unit).MaximumHealth), $"{when} the tribe must be whole: " + Describe(Tribe.ToArray()));
        Rounds.SaveProgress();
        Require(Stored().Round.Distance == 0 && Stored().Round.Gifts == AltarGifts.None && Stored().Round.Tapes == 0, $"{when} the slot file still has the round");
    }

    private static IEnumerator BeginShortRound(AltarGifts gift)
    {
        yield return BeginRound(RoundLayout.MinLength, (layout, ends) => ends.Where((end, i) => end == End.Cache && layout.DepthOf(layout.DeadEnds[i]) >= RoundLayout.MinLength / 2).Any());
        Require(!Generator.Layout.Rooms.Any(room => room.Kind == RoundLayout.RoomKind.Camp), "A short round has a camp");
        RemoveEnemies();
        yield return AddTape();
        RoundPlace altar = PutAltar(gift, RoundLayout.MinLength);
        yield return null;
        yield return TakeGift(altar, gift, 6);
        Object.Destroy(altar.gameObject);
    }

    /// <summary>The generator has changed since the slot was written: the stored round cannot be built again. Its gifts must go with it.</summary>
    private static IEnumerator CheckDroppedRound()
    {
        yield return BeginShortRound(AltarGifts.ThickCardboard);
        FogOfWar.Current.Look(Generator.Layout.Path[0], 10000);
        RemoveEnemies();
        RoundFind farthest = CachesInSight.Last();
        Require(RichnessOf(farthest) < s_farthestRichness, $"A short round has a cache with {farthest.Loot}, it is not poorer than in a long one");
        Rounds.SaveProgress();
        Require(Stored().Round.Gifts == AltarGifts.ThickCardboard && Stored().Round.Tapes == 1, "The slot file has no gift or no tape");
        SaveSlot.Current.Round.Plan++;
        Rounds.enabled = false; // it would write the right number again
        SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
        yield return AfterLoading(RoundState.AtBase);
        RequireNothingLeft("After a round that cannot be built");
        Debug.Log("[PlacesPlayCheck] a dropped round takes its gifts away");
    }

    private static IEnumerator CheckLostRound()
    {
        yield return BeginShortRound(AltarGifts.Fury);
        foreach (CharacterRoleProfile unit in Tribe.ToList()) Hit(unit, 10000f);
        yield return Wait(0.5f);
        CharacterRoleProfile saved = Tribe.Single(unit => HealthOf(unit).CurrentHealth > 0f); // by the tape
        Require(Rounds.State == RoundState.Running, $"One is alive, the round is {Rounds.State}");
        Hit(saved, 10000f);
        yield return Until(() => Rounds.State == RoundState.Lost && Messages.IsOpen, 10f, () => $"the tribe is dead, the round is {Rounds.State}");
        Messages.Answer(true);
        yield return Built(RoundState.AtBase, "the lost round is not closed");
        Require(DungeonMaster.Current.TryMakeTribesman(CharacterRoleType.Warrior), "A warrior was not made after the lost round");
        yield return null;
        RequireNothingLeft("After the lost round");
        Debug.Log("[PlacesPlayCheck] a lost round takes its gifts away");
    }

    // ===== What the player sees and hears =====

    /// <summary>The pointer of a batch run cannot be moved, so the camera is: the thing gets under the pointer until the end of the frame.</summary>
    private static IEnumerator Click(Component thing)
    {
        yield return null;
        Vector3 place = thing.GetComponent<Collider>().bounds.center;
        Transform camera = CameraManager.Instance.mainCamera.transform;
        Ray ray = CameraManager.Instance.mainCamera.ScreenPointToRay(Input.mousePosition);
        new Plane(Vector3.up, place).Raycast(ray, out float distance);
        camera.position += place - ray.GetPoint(distance);
        CameraManager.Instance.PointerRaycast(out RaycastHit hit);
        Require(hit.collider && hit.collider.transform.IsChildOf(thing.transform), $"The pointer is over {(hit.collider ? hit.collider.name : "nothing")} instead of {thing.name}");
        typeof(ManipulatorMode).GetMethod("PerformClickSelection", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(Selection, null);
    }

    private static bool Shows<T>(string text) where T : Component => Object.FindFirstObjectByType<T>() is T window && window.GetComponentsInChildren<TMP_Text>().Any(label => label.text.Contains(text));

    private static string Texts<T>() where T : Component => Object.FindFirstObjectByType<T>() is T window ? string.Join(" | ", window.GetComponentsInChildren<TMP_Text>().Select(label => label.text)) : "it is closed";

    private static IEnumerator RequireShown<T>(string text) where T : Component => Until(() => Shows<T>(text), 4f, () => $"{typeof(T).Name} does not show '{text}': {Texts<T>()}");

    /// <summary>A line in the squad window.</summary>
    private static IEnumerator RequireTold(string text)
    {
        Require(Selection.Feedback == text, $"The game must say '{text}', it says '{Selection.Feedback}'");
        yield return RequireShown<SquadWindow>(text);
    }

    private static void CloseMessages()
    {
        while (Messages.IsOpen) Messages.Answer(false);
    }

    private static object Field(object owner, string name) => owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(owner);

    /// <summary>When an event was heard last, in unscaled time. Only reflection can see it.</summary>
    private static float Started(SoundId id)
    {
        object player = typeof(Sound).GetField("_current", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        return (float)Field(((IDictionary)Field(player, "_tracks"))[id], "Started");
    }

    private static readonly SoundId[] AllSounds = (SoundId[])Enum.GetValues(typeof(SoundId));

    /// <summary>Everything an action has made audible at once.</summary>
    private static string SoundsOf(Action action)
    {
        float[] before = AllSounds.Select(Started).ToArray();
        action();
        return string.Join(" ", AllSounds.Where((id, i) => Started(id) != before[i]));
    }

    /// <summary>What is on the disk, not in memory.</summary>
    private static SaveSlot Stored()
    {
        SaveSlot.Flush();
        return JsonUtility.FromJson<SaveSlot>(File.ReadAllText(Path.Combine(Application.persistentDataPath, $"slot{CheckSlot + 1}.json")));
    }

    private static string Describe(params CharacterRoleProfile[] units) => string.Join("; ", units.Select(unit =>
        $"{unit.Role} {unit.transform.position:F1} {RunnerOf(unit).Current}, health {HealthOf(unit).CurrentHealth} of {HealthOf(unit).MaximumHealth}, cargo {(unit.Gatherer ? unit.Gatherer.Cargo : 0)}, target {(RunnerOf(unit).Target ? RunnerOf(unit).Target.name : "none")}"));
}
