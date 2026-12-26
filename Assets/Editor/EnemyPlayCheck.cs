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
using CorridorSide = StagedDungeonGenerationManager.CorridorSide;
using Object = UnityEngine.Object;
using Order = SquadOrderRunner.Order;
using static PlayCheck;

/// <summary>
/// Fights in Play Mode: the brawl of two, what every kind of enemy does, the rage of the boss, the conditions of a round, and the sounds of all that.
/// Run it from the menu or with -batchmode -executeMethod EnemyPlayCheck.Run. It uses its own save slot.
/// </summary>
[InitializeOnLoad]
public static class EnemyPlayCheck
{
    private const int CheckSlot = 97;
    private const string LastSlotKey = "RoomHorror.LastSlot";
    private const string Crate = "HostileCrate", Runner = "HostileRunner", Shooter = "HostileShooter", Bomber = "HostileBomber", Shield = "HostileShield";
    private const int LongRound = 100, AmbushRound = 39, ShortRound = RoundLayout.MinLength; // all kinds; crates and runners, an ambush too; only crates
    private const float Tough = 5000f; // health of those who only have to stand the blows

    static EnemyPlayCheck() => PlayCheck.Resume(nameof(EnemyPlayCheck), CheckSlot, Check(), 4f);

    /// <summary>The first boss is dead already: only then the conditions can be chosen.</summary>
    [MenuItem("Tools/Room Horror/Check Enemies and Fights (Play Mode)")]
    public static void Run() => PlayCheck.Start(nameof(EnemyPlayCheck), CheckSlot, slot =>
    {
        slot.BaseSeed = 12345;
        slot.RoundsWon = 1;
        slot.Squad = new List<CharacterRoleType> { CharacterRoleType.Warrior, CharacterRoleType.Warrior, CharacterRoleType.Warrior, CharacterRoleType.Warrior, CharacterRoleType.Worker };
    });

    /// <summary>Every event of the game, also one that is too far to be heard. In game time.</summary>
    private static readonly List<(SoundId id, float time)> Events = new List<(SoundId, float)>();

    private static RoundManager Rounds => RoundManager.Instance;
    private static StagedDungeonGenerationManager Generator => Object.FindFirstObjectByType<StagedDungeonGenerationManager>();
    private static List<CharacterRoleProfile> Tribe => CharacterTaskManager.Instance.RegisteredCharacters;
    private static SquadOrderRunner RunnerOf(Component unit) => unit.GetComponent<SquadOrderRunner>();
    private static Health HealthOf(Component unit) => unit.GetComponent<Health>();
    private static string TitleOf(Component enemy) => enemy.GetComponent<EnemyKind>().Title;
    private static SquadOrderRunner[] Warriors => Tribe.Where(unit => unit.Role == CharacterRoleType.Warrior).Select(RunnerOf).ToArray();
    private static SquadOrderRunner Worker => RunnerOf(Tribe.First(unit => unit.Role == CharacterRoleType.Worker));
    private static float Flat(Vector3 offset) => Vector3.ProjectOnPlane(offset, Vector3.up).magnitude;
    private static float Between(Component one, Component other) => Flat(one.transform.position - other.transform.position);
    private static int Souls => CollectedResourcesManager.Instance.GetAmount(ResourceType.Souls);
    private static int Times(SoundId id) => Events.Count(each => each.id == id);
    private static float LastTime(SoundId id) => Events.Last(each => each.id == id).time;
    private static FightCloud[] Clouds => Object.FindObjectsByType<FightCloud>(FindObjectsSortMode.None);
    private static MessageBox Messages => Object.FindFirstObjectByType<MessageBox>(FindObjectsInactive.Include);

    /// <summary>The northern half of the base, metres to the right of the middle: the only big place without walls, the dungeon master sits south of it.</summary>
    private static Vector3 At(float right, float forward = 0f) => Generator.CellToWorld(new Vector2Int(0, 3)) + new Vector3(right, 0f, forward);

    private static IEnumerator Check()
    {
        Sound.Played += id => Events.Add((id, Time.time));
        yield return AtBase();
        yield return Wait(1f);
        CheckNumbers();

        yield return CheckBrawl();
        yield return CheckCrowd();
        yield return CheckWeaker();
        yield return CheckRunner();
        yield return CheckShooter();
        yield return CheckShield();
        yield return CheckFuse();
        yield return CheckLongRound();
        yield return CheckPit();
        yield return CheckSouls();
        yield return CheckRage();
        yield return CheckStoredRound();
        yield return CheckHarderRound();
        yield return CheckTwoBosses();
    }

    /// <summary>What the rounds below do not reach: the borders between the distances and the reward for everything at once.</summary>
    private static void CheckNumbers()
    {
        foreach (var (distance, kinds) in new[]
        {
            (20, "Коробка"), (29, "Коробка"), (30, "Коробка Шустрый"), (49, "Коробка Шустрый"), (50, "Коробка Стрелок Шустрый"), (74, "Коробка Стрелок Шустрый"),
            (75, "Взрывной Коробка Стрелок Шустрый"), (99, "Взрывной Коробка Стрелок Шустрый"), (100, "Взрывной Коробка Стрелок Шустрый Щитоносец"), (150, "Взрывной Коробка Стрелок Шустрый Щитоносец")
        }) Require(Names(Rounds.KindsAt(distance).Select(kind => kind.Title)) == kinds, $"A round of {distance} cells can have '{Names(Rounds.KindsAt(distance).Select(kind => kind.Title))}' instead of '{kinds}'");

        int[] shares = new[] { RoundConditions.None, RoundConditions.Crowd, RoundConditions.AngryBoss, RoundConditions.TwoBosses }.Select(RoundManager.RewardOf).ToArray();
        Require(shares.SequenceEqual(new[] { 0, 60, 40, 100 }), "The conditions add " + string.Join(", ", shares) + " percent instead of 0, 60, 40, 100");
        RoundConditions all = RoundConditions.Crowd | RoundConditions.AngryBoss | RoundConditions.TwoBosses;
        Price reward = RoundManager.BossReward(150, RoundPerks.None, all), usual = RoundManager.BossReward(150, RoundPerks.None);
        Require(reward[0] == usual[0] * 3 && reward[1] == usual[1] * 3 && reward[2] == usual[2] * 3 && RoundManager.BossSouls(150, all) == 46 && RoundManager.BossSouls(150, RoundConditions.None) == 1,
            $"All conditions at 150 cells give {reward} instead of three times {usual}, and {RoundManager.BossSouls(150, all)} souls instead of 46");
    }

    // ===== Brawl =====

    /// <summary>A warrior and a stubborn crate: they come together, stay together and strike every two seconds until an order takes the warrior away.</summary>
    private static IEnumerator CheckBrawl()
    {
        SquadOrderRunner warrior = Warriors[0], crate = Place(Crate, At(3f));
        Health mine = HealthOf(warrior), its = HealthOf(crate);
        Stage(warrior);
        Station(warrior, At(1.3f)); // they reach each other already, but must come closer
        its.MaximumHealth = 200f; // ten blows of the warrior, the warrior stands twenty-five: both live as long as the step takes
        its.ResetHealthToMaxHealth();
        List<float> onWarrior = BlowsOn(mine), onCrate = BlowsOn(its);

        Require(Clouds.Length == 0, "There is a cloud without a fight");
        Require(warrior.TryAttack(its), "The warrior has refused to attack");
        yield return Until(() => warrior.Opponent == its && crate.Opponent == mine, 6f, () => "the two do not begin to brawl: " + Describe(warrior, crate));
        yield return Wait(1f); // both take their places

        Vector3 right = Camera.main.transform.right;
        float facing = Mathf.Sign(Vector3.Dot(crate.transform.position - warrior.transform.position, right));
        int scuffles = Times(SoundId.Scuffle), frames = 0;
        float advance = 0f, retreat = 0f, start = Time.time;
        Vector3 before = warrior.transform.position - crate.transform.position;
        while (Time.time < start + 8f)
        {
            Require(warrior.Opponent == its && crate.Opponent == mine, "The two have left the brawl: " + Describe(warrior, crate));
            Vector3 now = warrior.transform.position - crate.transform.position;
            Require(Flat(now) > 0.75f && Flat(now) < 1.35f && Flat(now - before) < 0.25f, $"The two must stand close together, there are {Flat(now):0.00} m between them, {Flat(before):0.00} a frame before: " + Describe(warrior, crate));
            before = now;
            Require(Walks(warrior) == facing && Walks(crate) == -facing, $"The two must face each other, they walk {Walks(warrior)} and {Walks(crate)}, the crate is on the side {facing}");
            Require(Clouds.Length == 1, $"{Clouds.Length} clouds hang over one pair");
            Vector3 middle = (warrior.transform.position + crate.transform.position) * 0.5f;
            float shift = Vector3.Dot(Clouds[0].transform.position - middle, right) * facing;
            Require(shift > 0.05f && shift < 0.4f, $"The cloud must be a little nearer to the weaker one, it is {shift:0.00} m from the middle");
            advance += Lean(warrior, right) * facing;
            retreat -= Lean(crate, right) * facing;
            frames++;
            yield return null;
        }
        Require(warrior.Edge > 0.2f && Mathf.Abs(warrior.Edge + crate.Edge) < 0.001f, $"The warrior is stronger, the edges are {warrior.Edge:0.00} and {crate.Edge:0.00}");
        Require(advance / frames > retreat / frames + 0.05f, $"The stronger one must advance and the weaker one back away, on the average they lean {advance / frames:0.00} and {retreat / frames:0.00} m forward");
        foreach (var (whose, blows) in new[] { ("the warrior", onWarrior), ("the crate", onCrate) })
            Require(blows.Count >= 4 && Gaps(blows).All(gap => gap > 1.9f && gap < 2.35f), $"One blow in two seconds must hit {whose}, the pauses are {string.Join(" ", Gaps(blows).Select(gap => gap.ToString("0.00")))}");
        Require(Mathf.Abs(its.LastDamage - warrior.Damage) < 0.01f && Mathf.Abs(mine.LastDamage - crate.Damage) < 0.01f, $"A blow costs {its.LastDamage} and {mine.LastDamage} instead of {warrior.Damage} and {crate.Damage}");
        Require(Times(SoundId.Scuffle) - scuffles >= 9 && Times(SoundId.Scuffle) - scuffles <= 14, $"The scuffle was heard {Times(SoundId.Scuffle) - scuffles} times in 8 seconds"); // once in 0.6 s
        RequireHeard(SoundId.Scuffle);

        // The order comes between two blows.
        int struck = onCrate.Count;
        yield return Until(() => onCrate.Count > struck, 3f, () => "the warrior strikes no more: " + Describe(warrior, crate));
        yield return Wait(0.6f);
        struck = onCrate.Count;
        Require(warrior.TryMove(At(-8f)), "The warrior has refused to leave");
        yield return null;
        Require(!warrior.Opponent && warrior.Current == Order.Move, "An order must end the brawl at once: " + Describe(warrior, crate));
        yield return Until(() => Clouds.Length == 0, 0.6f, "the cloud hangs over a brawl that is over");
        yield return Until(() => Between(warrior, crate) > 2.5f, 4f, () => "the warrior does not leave: " + Describe(warrior, crate));
        Require(warrior.Current == Order.Move && onCrate.Count == struck, "On its way the warrior must not fight: " + Describe(warrior, crate));
        Object.Destroy(crate.gameObject);
        Debug.Log("[EnemyPlayCheck] two brawl");
    }

    /// <summary>Four pairs in a heap.</summary>
    private static IEnumerator CheckCrowd()
    {
        SquadOrderRunner[] ours = Warriors.Take(4).ToArray(), theirs = new SquadOrderRunner[4];
        Stage(ours);
        for (int i = 0; i < 4; i++)
        {
            float side = i < 2 ? -1f : 1f, row = i % 2 - 0.5f;
            theirs[i] = Place(Crate, At(side * 1.8f, row));
            HealthOf(theirs[i]).MaximumHealth = Tough;
            HealthOf(theirs[i]).ResetHealthToMaxHealth();
            Station(ours[i], At(side * 0.6f, row)); // the weaker ones are inside, the clouds lean to them: all are closer than 3 m
        }
        for (int i = 0; i < 4; i++) Require(ours[i].TryAttack(HealthOf(theirs[i])), "A warrior has refused to attack");
        bool AllBrawl() => Enumerable.Range(0, 4).All(i => ours[i].Opponent == HealthOf(theirs[i]) && theirs[i].Opponent == HealthOf(ours[i]));
        yield return Until(AllBrawl, 3f, () => "four pairs do not brawl: " + Describe(ours.Concat(theirs).ToArray()));

        int most = 0;
        for (float end = Time.time + 3f; Time.time < end;)
        {
            Require(AllBrawl(), "A blow at everybody near must not mix the pairs: " + Describe(ours.Concat(theirs).ToArray()));
            most = Mathf.Max(most, Clouds.Length);
            string[] pairs = Clouds.Select(cloud => string.Join(" ", new[] { "_one", "_other" }.Select(name => ((Object)Field(cloud, name)).GetInstanceID()).OrderBy(id => id))).ToArray();
            Require(pairs.Length <= 3 && pairs.Distinct().Count() == pairs.Length, $"{pairs.Length} clouds hang over four pairs side by side: {string.Join(", ", Clouds.Select(cloud => $"{cloud.transform.position:F2}"))}, " + Describe(ours.Concat(theirs).ToArray()));
            yield return null;
        }
        Require(most == 3, $"Of four clouds side by side three must be seen, {most} were");

        foreach (SquadOrderRunner enemy in theirs) Hit(HealthOf(enemy), Tough * 2f);
        yield return Until(() => Clouds.Length == 0, 0.6f, () => $"{Clouds.Length} clouds hang over the dead");
        Require(ours.All(unit => !unit.Opponent), "Nobody is left to brawl with: " + Describe(ours));
        Debug.Log("[EnemyPlayCheck] a heap has three clouds");
    }

    /// <summary>A wounded worker stands three blows, the crate four of its blows.</summary>
    private static IEnumerator CheckWeaker()
    {
        SquadOrderRunner worker = Worker, crate = Place(Crate, At(1f));
        Stage(worker);
        Station(worker, At(-1f));
        HealthOf(worker).SetHealth(10f);
        yield return Until(() => worker.Opponent && crate.Opponent, 4f, () => "the worker and the crate do not brawl: " + Describe(worker, crate));
        Require(worker.Edge < 0f && crate.Edge > 0f, $"The wounded worker is the weaker one, the edges are {worker.Edge:0.00} and {crate.Edge:0.00}");
        Health mine = HealthOf(worker);
        yield return Until(() => mine.CurrentHealth <= 0f || HealthOf(crate).CurrentHealth <= 0f, 10f, () => "nobody loses: " + Describe(worker, crate));
        Require(mine.CurrentHealth <= 0f && HealthOf(crate).CurrentHealth > 0f && !crate.Opponent, $"The weaker one must lose, though it is ours: the worker has {mine.CurrentHealth} health, the crate {HealthOf(crate).CurrentHealth}");
        yield return Until(() => Clouds.Length == 0, 0.6f, "a cloud hangs over the dead");
        Object.Destroy(crate.gameObject);
        Debug.Log("[EnemyPlayCheck] the weaker one loses");
    }

    // ===== Kinds =====

    /// <summary>A runner and a crate beat two who do not answer, too far from each other to change places.</summary>
    private static IEnumerator CheckRunner()
    {
        SquadOrderRunner first = Warriors[0], second = Warriors[1];
        Stage();
        Station(first, At(-9f));
        Station(second, At(9f));
        Toughen(first);
        Toughen(second);
        List<float> ofRunner = BlowsOn(HealthOf(first)), ofCrate = BlowsOn(HealthOf(second));
        SquadOrderRunner crate = Place(Crate, At(7f)), runner = Place(Runner, At(-2f));

        yield return Until(() => Between(runner, first) < 6.2f, 4f, () => "the runner does not come: " + Describe(runner, first));
        float from = Between(runner, first), start = Time.time, distance = from, time = start;
        while (Between(runner, first) > 2.5f)
        {
            Require(Time.time < start + 2f, "The runner is stuck on its way: " + Describe(runner, first));
            distance = Between(runner, first);
            time = Time.time;
            yield return null;
        }
        float speed = (from - distance) / (time - start), usual = CharacterSpawner.SpeedOf(CharacterSpawner.Instance.GetRole(CharacterRoleType.Worker));
        Require(speed > usual * 1.15f, $"The runner runs {speed:0.0} m/s, a worker walks {usual:0.0}");

        yield return Until(() => ofCrate.Count >= 5 && ofRunner.Count >= 7, 14f, () => $"{ofRunner.Count} blows of the runner and {ofCrate.Count} of the crate: " + Describe(runner, crate));
        float ratio = Gaps(ofCrate).Average() / Gaps(ofRunner).Average();
        Require(ratio > 1.35f && ratio < 1.8f, $"The runner strikes {ratio:0.00} times as often as the crate instead of 1.6");
        Require(HealthOf(first).LastDamage < HealthOf(second).LastDamage, $"A blow of the runner costs {HealthOf(first).LastDamage}, one of the crate {HealthOf(second).LastDamage}");

        List<float> onRunner = BlowsOn(HealthOf(runner));
        Health its = HealthOf(runner);
        first.enabled = true;
        Require(first.TryAttack(its), "The warrior has refused to attack the runner");
        yield return Until(() => its.CurrentHealth <= 0f, 6f, () => "the runner does not fall: " + Describe(first));
        Require(onRunner.Count <= 2, $"The runner has stood {onRunner.Count} blows of a warrior");
        Object.Destroy(crate.gameObject);
        Debug.Log($"[EnemyPlayCheck] the runner: {speed:0.0} m/s, x{ratio:0.00}");
    }

    private static IEnumerator CheckShooter()
    {
        SquadOrderRunner target = Warriors[0];
        Stage();
        Station(target, At(-9f));
        Toughen(target);
        List<float> hits = BlowsOn(HealthOf(target));
        int shots = Times(SoundId.EnemyShot);
        SquadOrderRunner shooter = Place(Shooter, At(-1.1f)); // it sees 8 m, but shoots 7

        yield return Until(() => Times(SoundId.EnemyShot) > shots, 4f, () => "the shooter does not shoot: " + Describe(shooter, target));
        float distance = Between(shooter, target);
        Require(distance > 6f && distance <= 7.05f, $"The shooter must begin 7 m from its target, it is {distance:0.00} m from it");
        RequireHeard(SoundId.EnemyShot);
        PaperBall ball = Object.FindFirstObjectByType<PaperBall>();
        Require(ball && hits.Count == 0, "A shot must be a ball that flies, not a blow at once");
        yield return Until(() => hits.Count == 1, 1.5f, "the ball does not hit");
        Vector3 post = shooter.transform.position; // it has slid a little after the first shot
        Require(Time.time - LastTime(SoundId.EnemyShot) > 0.4f && HealthOf(target).LastDamage == shooter.Damage, $"The ball has flown {Time.time - LastTime(SoundId.EnemyShot):0.00} s and cost {HealthOf(target).LastDamage} instead of {shooter.Damage}");
        yield return Until(() => Times(SoundId.EnemyShot) == shots + 3, 6f, () => "the shooter shoots no more: " + Describe(shooter, target));
        Require(Flat(shooter.transform.position - post) < 0.05f, $"The shooter must stand while it shoots, it has gone {Flat(shooter.transform.position - post):0.00} m");

        // A wall rises in front of the flying ball.
        yield return Until(() => Times(SoundId.EnemyShot) == shots + 4, 4f, () => "the shooter shoots no more: " + Describe(shooter, target));
        Require(hits.Count == 3, $"{hits.Count} of three balls have hit");
        GameObject wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
        wall.layer = LayerMask.NameToLayer("Obstacle");
        wall.transform.position = Vector3.Lerp(shooter.transform.position, target.transform.position, 0.6f);
        wall.transform.localScale = new Vector3(0.3f, 4f, 8f);
        Physics.SyncTransforms();
        ball = Object.FindFirstObjectByType<PaperBall>();
        Require(ball, "The fourth ball is not there");
        float last = 0f;
        while (ball)
        {
            last = ball.transform.position.x;
            yield return null;
        }
        Require(last > wall.transform.position.x, "The ball has flown through the wall");
        yield return Wait(4f);
        Require(hits.Count == 3 && Times(SoundId.EnemyShot) == shots + 4, $"The wall must stop the ball and the shooter, {hits.Count - 3} balls have hit, {Times(SoundId.EnemyShot) - shots - 4} were shot at the wall: " + Describe(shooter, target));
        Object.Destroy(wall);
        yield return Until(() => hits.Count == 4, 5f, () => "without the wall the shooter must shoot again: " + Describe(shooter, target));
        Object.Destroy(shooter.gameObject);
        Debug.Log($"[EnemyPlayCheck] the shooter: {distance:0.00} m");
    }

    /// <summary>However strong the blows are, the shield counts them.</summary>
    private static IEnumerator CheckShield()
    {
        SquadOrderRunner warrior = Warriors[0], bearer = Place(Shield, At(0f));
        Stage(warrior);
        Station(warrior, At(-1.5f));
        warrior.Damage = 30f; // two of them would kill it
        bearer.enabled = false;
        Health its = HealthOf(bearer);
        var shield = bearer.GetComponentInChildren<EnemyShield>();
        var picture = (GameObject)Field(shield, "_picture");
        Require(picture.activeInHierarchy, "The shield cannot be seen");
        int held = Times(SoundId.ShieldHit), broken = Times(SoundId.ShieldBroken), hurt = Times(SoundId.EnemyHurt);
        List<float> blows = BlowsOn(its);
        Require(warrior.TryAttack(its), "The warrior has refused to attack");
        for (int blow = 1; blow <= 4; blow++)
        {
            yield return Until(() => blows.Count >= blow, 4f, () => $"blow {blow} does not come: " + Describe(warrior, bearer));
            string state = $"After {blows.Count} blows: {its.CurrentHealth} of {its.MaximumHealth} health, the shield is {(picture.activeSelf ? "seen" : "gone")}, held {Times(SoundId.ShieldHit) - held}, broken {Times(SoundId.ShieldBroken) - broken}, hurt {Times(SoundId.EnemyHurt) - hurt} times";
            Require(blows.Count == blow && Mathf.Abs(its.CurrentHealth - its.MaximumHealth + (blow == 4 ? 30f : 0f)) < 0.01f && picture.activeSelf == blow < 3
                && Times(SoundId.ShieldHit) - held == Mathf.Min(blow, 2) && Times(SoundId.ShieldBroken) - broken == (blow < 3 ? 0 : 1) && Times(SoundId.EnemyHurt) - hurt == (blow == 4 ? 1 : 0), state);
        }
        RequireHeard(SoundId.ShieldHit);
        RequireHeard(SoundId.ShieldBroken);
        CharacterSpawner.Instance.ApplyStats(warrior.GetComponent<CharacterRoleProfile>());
        Object.Destroy(bearer.gameObject);
        Debug.Log("[EnemyPlayCheck] the shield stands three blows");
    }

    /// <summary>A bomber killed while its fuse burns does not explode. The blast itself is in CheckSouls.</summary>
    private static IEnumerator CheckFuse()
    {
        SquadOrderRunner target = Warriors[0], bomber = Place(Bomber, At(3f));
        Stage();
        Station(target, At(-3f));
        List<float> hits = BlowsOn(HealthOf(target));
        int fuses = Times(SoundId.BombFuse), blasts = Times(SoundId.BombBlast);
        yield return Until(() => Times(SoundId.BombFuse) > fuses, 4f, () => "the bomber does not come: " + Describe(bomber, target));
        Require(Between(bomber, target) < 2f, $"The fuse burns {Between(bomber, target):0.00} m from the target");
        Light light = bomber.GetComponentInChildren<Light>();
        var glows = new HashSet<float>();
        yield return Until(() => { glows.Add(light.intensity); return Time.time - LastTime(SoundId.BombFuse) > 0.5f; }, 1f, "never");
        Require(glows.Count >= 2 && glows.Max() > glows.Min() + 1f, "The bomber must blink, its light was " + string.Join(" ", glows));
        Hit(HealthOf(bomber), 1000f);
        yield return Wait(2f);
        Require(Times(SoundId.BombBlast) == blasts && Times(SoundId.BombFuse) == fuses + 1 && hits.Count == 0, "A dead bomber has exploded");
        Debug.Log("[EnemyPlayCheck] a dead bomber is harmless");
    }

    // ===== A round with all kinds =====

    private static List<(string kind, Vector3 place, float health)> _roster;

    private static IEnumerator CheckLongRound()
    {
        // A pit one can shoot across.
        yield return Begin(LongRound, RoundConditions.None, layout => FindPit(layout, out _, out _));
        string kinds = Names(Rounds.Enemies.Select(TitleOf));
        Require(kinds == "Босс Взрывной Коробка Стрелок Шустрый Щитоносец", $"The round of {LongRound} cells has only '{kinds}'");
        RequireCount(1, 1);
        _roster = Roster();
        Debug.Log("[EnemyPlayCheck] a long round: " + string.Join(", ", Rounds.Enemies.GroupBy(TitleOf).Select(group => $"{group.Key} {group.Count()}")));
    }

    private static bool FindPit(RoundLayout layout, out Vector2Int pit, out Vector2Int step)
    {
        foreach (Vector2Int each in layout.Pits)
            foreach (Vector2Int side in RoundLayout.Directions)
                if (new[] { each + side, each - side }.All(cell => !layout.Pits.Contains(cell) && layout.AreLinked(each, cell)))
                {
                    pit = each;
                    step = side;
                    return true;
                }
        pit = step = default;
        return false;
    }

    private static IEnumerator CheckPit()
    {
        FindPit(Generator.Layout, out Vector2Int pit, out Vector2Int step);
        SquadOrderRunner target = Warriors[0];
        Stage();
        Station(target, Generator.CellToWorld(pit + step));
        Toughen(target);
        List<float> hits = BlowsOn(HealthOf(target));
        SquadOrderRunner shooter = Place(Shooter, Generator.CellToWorld(pit - step));
        Vector3 post = shooter.transform.position, hole = Generator.CellToWorld(pit);
        bool isOver = false;
        yield return Until(() =>
        {
            isOver |= Object.FindObjectsByType<PaperBall>(FindObjectsSortMode.None).Any(ball => Flat(ball.transform.position - hole) < 1.5f);
            return hits.Count > 0;
        }, 6f, () => $"nobody shoots over the pit {pit}: " + Describe(shooter, target));
        Require(isOver && Flat(shooter.transform.position - post) < 0.2f, "The ball must fly over the pit, the shooter must stay on its side: " + Describe(shooter, target));
        Object.Destroy(shooter.gameObject);
        Debug.Log("[EnemyPlayCheck] a ball has flown over a pit");
    }

    /// <summary>One of every kind falls, then a bomber takes a neighbour with it.</summary>
    private static IEnumerator CheckSouls()
    {
        foreach (string kind in new[] { "Коробка", "Шустрый", "Стрелок", "Взрывной", "Щитоносец" })
        {
            Health enemy = Rounds.Enemies.First(each => TitleOf(each) == kind);
            int before = Souls;
            for (int i = 0; i < 4; i++)
            {
                Require(enemy.CurrentHealth > 0f && Souls == before, $"{kind} is dead after {i} blows, {Souls - before} souls");
                Hit(enemy, 10000f);
                if (kind != "Щитоносец") break;
            }
            Require(enemy.CurrentHealth <= 0f && Souls == before + 1, $"{kind} has given {Souls - before} souls");
        }

        SquadOrderRunner target = Warriors[0], near = Warriors[1], far = Warriors[2];
        SquadOrderRunner bomber = RunnerOf(Rounds.Enemies.First(each => TitleOf(each) == "Взрывной"));
        Health[] crates = Rounds.Enemies.Where(each => TitleOf(each) == "Коробка").Take(3).ToArray();
        Stage();
        Station(target, At(-3f));
        foreach (SquadOrderRunner unit in new[] { target, near, far }) Toughen(unit);
        Post(HealthOf(bomber), At(3f));
        bomber.enabled = true;
        int fuses = Times(SoundId.BombFuse), blasts = Times(SoundId.BombBlast);
        yield return Until(() => Times(SoundId.BombFuse) > fuses, 5f, () => "the bomber does not come: " + Describe(bomber, target));
        float lit = LastTime(SoundId.BombFuse);

        // Two metres from the bomber and three and a half, on both sides: nobody of them moves.
        Vector3 center = bomber.transform.position;
        Station(near, center + Vector3.back * 2f);
        Station(far, center + Vector3.back * 3.5f);
        Post(crates[0], center + Vector3.forward * 2f);
        Post(crates[1], center + new Vector3(2f, 0f, 0f));
        Post(crates[2], center + new Vector3(1.5f, 0f, 3.2f));
        crates[0].SetHealth(1f);
        crates[1].MaximumHealth = Tough;
        crates[1].ResetHealthToMaxHealth();
        foreach (Health each in crates) RunnerOf(each).enabled = false;
        var hits = new[] { HealthOf(target), HealthOf(near), HealthOf(far), crates[1], crates[2] }.Select(BlowsOn).ToArray();
        int souls = Souls, killed = SaveSlot.Current.EnemiesKilled;
        float damage = bomber.Damage;
        yield return Until(() => Times(SoundId.BombBlast) > blasts, 1.5f, () => "the bomber does not explode: " + Describe(bomber, target));
        float burnt = LastTime(SoundId.BombBlast) - lit;
        Require(burnt >= 0.89f && burnt < 1.15f, $"The fuse has burnt {burnt:0.00} s instead of 0.9");
        Require(string.Join(" ", hits.Select(each => each.Count)) == "1 1 0 1 0", $"The blast must reach the target, a neighbour and a crate at 2 m, not those at 3.5: {string.Join(" ", hits.Select(each => each.Count))}");
        Require(HealthOf(near).LastDamage == damage && crates[1].LastDamage == damage, $"The blast costs ours {HealthOf(near).LastDamage} and theirs {crates[1].LastDamage} instead of {damage}");
        Require(crates[0].CurrentHealth <= 0f && HealthOf(bomber).CurrentHealth <= 0f && Souls == souls + 2 && SaveSlot.Current.EnemiesKilled == killed + 2,
            $"The bomber and the crate it has killed are two souls, {Souls - souls} have come, {SaveSlot.Current.EnemiesKilled - killed} are counted");
        RequireHeard(SoundId.BombFuse);
        RequireHeard(SoundId.BombBlast);
        yield return Wait(0.5f);
        Debug.Log($"[EnemyPlayCheck] everybody has a soul, the fuse burns {burnt:0.00} s");
    }

    /// <summary>The boss of a long round at the half of its health.</summary>
    private static IEnumerator CheckRage()
    {
        Health boss = Rounds.Boss;
        SquadOrderRunner itself = RunnerOf(boss), target = Warriors[0];
        Require((int)Field(boss.GetComponent<BossRage>(), "_fromDistance") == 40, "The rage must begin at 40 cells");
        Stage();
        Vector3 lair = boss.transform.position;
        CameraManager.Instance.TeleportTargetTo(Vector3.ProjectOnPlane(lair, Vector3.up));
        Station(target, lair + Vector3.right * 2f);
        Toughen(target);
        List<float> blows = BlowsOn(HealthOf(target));
        itself.enabled = true;
        yield return Until(() => blows.Count == 4, 10f, () => "the boss does not fight: " + Describe(itself, target));
        float calm = Gaps(blows).Average();

        var walk = boss.GetComponent<CharacterMovement>();
        Light light = boss.GetComponentInChildren<Light>();
        float speed = walk.MovementSpeed, glow = light.intensity;
        List<Health> before = Rounds.Enemies.ToList();
        Hit(boss, Mathf.Ceil(boss.MaximumHealth / 2f) - 1f);
        Require(Times(SoundId.BossRage) == 0 && walk.MovementSpeed == speed && Rounds.EnemiesLeft == before.Count, $"The boss is angry with {boss.CurrentHealth} of {boss.MaximumHealth} health");
        Hit(boss, 1f);
        List<Health> helpers = Rounds.Enemies.Except(before).ToList();
        int expected = PerRoom(LongRound) + 1;
        Require(Times(SoundId.BossRage) == 1 && Mathf.Abs(walk.MovementSpeed / speed - 1.4f) < 0.01f && light.intensity > glow * 1.5f,
            $"With {boss.CurrentHealth} of {boss.MaximumHealth} health the boss must be angry: heard {Times(SoundId.BossRage)} times, speed {speed} and {walk.MovementSpeed}, light {glow} and {light.intensity}");
        RequireHeard(SoundId.BossRage);
        RoundLayout.Room room = Generator.Layout.Rooms.Find(each => each.Kind == RoundLayout.RoomKind.Boss);
        Require(helpers.Count == expected && helpers.All(each => TitleOf(each) == "Шустрый" && each.gameObject.activeInHierarchy && room.Contains(FogOfWar.Current.CellOf(each.transform.position))),
            $"{expected} runners must come to the lair, {helpers.Count} have: {string.Join(", ", helpers.Select(each => $"{TitleOf(each)} {each.transform.position:F0}"))}");
        Require(CameraManager.Instance.GetComponent<ManipulatorMode>().Feedback == Loc.T("Босс в ярости!"), "The squad window does not tell about the rage");
        foreach (Health each in helpers) RunnerOf(each).enabled = false;

        yield return Until(() => blows.Count == 5, 3f, () => "the angry boss does not fight: " + Describe(itself, target)); // it was swinging already
        blows.Clear();
        yield return Until(() => blows.Count == 5, 10f, () => "the angry boss does not fight: " + Describe(itself, target));
        float angry = Gaps(blows).Average(); // a slow frame lengthens both pauses alike, so the ratio is a little less than 1.4
        Require(calm / angry > 1.2f && calm / angry < 1.6f, $"The angry boss strikes once in {angry:0.00} s, the calm one once in {calm:0.00}");
        Hit(boss, 10f);
        Require(Times(SoundId.BossRage) == 1 && Rounds.EnemiesLeft == before.Count + expected, "The boss gets angry once in a fight");
        itself.enabled = false;
        Debug.Log($"[EnemyPlayCheck] the boss is angry: once in {calm:0.00} s, then in {angry:0.00}");
    }

    /// <summary>The slot is written in the middle of the fight with the angry boss.</summary>
    private static IEnumerator CheckStoredRound()
    {
        foreach (SquadOrderRunner unit in Warriors) CharacterSpawner.Instance.ApplyStats(unit.GetComponent<CharacterRoleProfile>());
        foreach (SquadOrderRunner unit in Warriors) HealthOf(unit).ResetHealthToMaxHealth();
        List<int> dead = Stored().Round.Killed;
        Require(dead.Count == 7, $"{dead.Count} dead enemies are in the slot instead of 7, the round is {Rounds.State}, the slot has one of {Stored().Round.Distance} cells: " + Describe(Tribe.Select(RunnerOf).ToArray()));
        yield return Reload();
        var expected = _roster.Where((_, i) => !dead.Contains(i)).ToList();
        List<(string kind, Vector3 place, float health)> now = Roster();
        Require(now.Count == expected.Count, $"{now.Count} enemies are in the loaded round instead of {expected.Count}, the helpers must be gone");
        // Two bodies that have appeared in one place push each other out by less than a body.
        for (int i = 0; i < now.Count; i++)
            Require(now[i].kind == expected[i].kind && Flat(now[i].place - expected[i].place) < 1f && now[i].health == expected[i].health,
                $"Enemy {i} was {expected[i].kind} at {expected[i].place:F1} with {expected[i].health} health, after loading it is {now[i].kind} at {now[i].place:F1} with {now[i].health}");
        Health boss = Rounds.Boss;
        Require(boss.CurrentHealth == boss.MaximumHealth && !(bool)Field(boss.GetComponent<BossRage>(), "_isAngry") && Times(SoundId.BossRage) == 1, "The loaded boss must be whole and calm");
        yield return Win(LongRound, 1f, 1);
        yield return End();
        Debug.Log("[EnemyPlayCheck] the round is loaded as it was");
    }

    // ===== Conditions =====

    private static IEnumerator CheckHarderRound()
    {
        const RoundConditions both = RoundConditions.Crowd | RoundConditions.AngryBoss;
        yield return Begin(AmbushRound, both, layout => layout.Ambushes.Count > 0);
        RequireCount(2, 1);
        Require(Rounds.Conditions == both && Names(Rounds.Enemies.Select(TitleOf)) == "Босс Коробка Шустрый", $"The round with {Rounds.Conditions} has '{Names(Rounds.Enemies.Select(TitleOf))}'");
        Health boss = Rounds.Boss;
        float usual = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Enemies/HostileBoss.prefab").GetComponent<Health>().MaximumHealth * RoundManager.EnemyStrength(AmbushRound);
        Require(boss.MaximumHealth == Mathf.Round(usual * 1.5f), $"The angry boss has {boss.MaximumHealth} health, the usual one {usual}");

        int rages = Times(SoundId.BossRage), left = Rounds.EnemiesLeft;
        Hit(boss, 1f);
        Require(Times(SoundId.BossRage) == rages + 1 && Rounds.EnemiesLeft == left + PerRoom(AmbushRound) + 1, $"The first blow must enrage the boss, {Rounds.EnemiesLeft - left} helpers have come");
        yield return Win(AmbushRound, 2f, 1 + 2 * (AmbushRound / 10));
        yield return End();
        Debug.Log("[EnemyPlayCheck] a crowd and an angry boss");
    }

    private static IEnumerator CheckTwoBosses()
    {
        yield return Begin(ShortRound, RoundConditions.TwoBosses, _ => true);
        RequireCount(1, 2);
        Health[] bosses = Rounds.Bosses.ToArray();
        RoundLayout.Room lair = Generator.Layout.Rooms.Find(room => room.Kind == RoundLayout.RoomKind.Boss);
        Require(bosses.Length == 2 && bosses.All(boss => lair.Contains(FogOfWar.Current.CellOf(boss.transform.position))) && Mathf.Abs(Between(bosses[0], bosses[1]) - 6f) < 1f,
            $"Two bosses must stand side by side in the lair: {string.Join(" ", bosses.Select(boss => boss.transform.position.ToString("F1")))}");
        Require(Names(Rounds.Enemies.Select(TitleOf)) == "Босс Коробка", $"A round of {ShortRound} cells has '{Names(Rounds.Enemies.Select(TitleOf))}'");

        float each = bosses[0].MaximumHealth;
        int rages = Times(SoundId.BossRage), souls = Souls, won = SaveSlot.Current.RoundsWon;
        yield return RequireBar(each * 2f, each * 2f);
        Hit(bosses[0], Mathf.Floor(each * 0.7f));
        Require(Times(SoundId.BossRage) == rages, $"In a round of {ShortRound} cells the boss must keep calm");
        yield return RequireBar(each * 2f - Mathf.Floor(each * 0.7f), each * 2f);

        int[] stock = Stock();
        Hit(bosses[0], each);
        Require(!Rounds.BossIsDead && Souls == souls + 1 && SaveSlot.Current.RoundsWon == won && Stock().SequenceEqual(stock) && !Messages.IsOpen, "One dead boss of two is no victory yet");
        Require(Times(SoundId.BossRage) == rages + 1 && (bool)Field(bosses[1].GetComponent<BossRage>(), "_isAngry") && bosses[1].CurrentHealth == each, "The second boss must get angry as soon as the first one falls");
        yield return RequireBar(each, each * 2f);

        Require(Stored().Round.Conditions == RoundConditions.TwoBosses, $"The slot has the conditions {Stored().Round.Conditions}");
        yield return Reload();
        Health second = Rounds.Bosses.Single();
        Require(Rounds.Conditions == RoundConditions.TwoBosses && !Rounds.BossIsDead && second.CurrentHealth == each, $"The loaded round has {Rounds.Conditions} and a boss with {second.CurrentHealth} health");
        Require((bool)Field(second.GetComponent<BossRage>(), "_isAngry") && Times(SoundId.BossRage) == rages + 1, "The second boss was angry before loading and stays so, silently");
        yield return RequireBar(each, each * 2f);
        var window = Object.FindFirstObjectByType<RoundWindow>();
        Require(((TMP_Text)Field(window, "_facts")).text.Contains(Loc.T("Два босса").ToLower()), "The round window does not name the condition");
        yield return Win(ShortRound, 2f, 1 + ShortRound / 10);
        yield return End();
        Debug.Log("[EnemyPlayCheck] two bosses are one victory");
    }

    /// <summary>The health of the bosses in the round window.</summary>
    private static IEnumerator RequireBar(float health, float maximum)
    {
        string expected = Loc.F("{0:0} из {1:0}", health, maximum);
        var text = (TMP_Text)Field(Object.FindFirstObjectByType<RoundWindow>(), "_bossHealth");
        yield return Until(() => text.text == expected, 3f, () => $"the round window shows '{text.text}' instead of '{expected}'");
    }

    /// <summary>The last boss falls: the reward of the table, once, and its souls.</summary>
    private static IEnumerator Win(int distance, float share, int souls)
    {
        int[] before = Stock(), usual = { distance * 4, distance >= 30 ? distance / 2 : 0, distance >= 60 ? distance / 5 : 0 };
        int soulsBefore = Souls, won = SaveSlot.Current.RoundsWon;
        Hit(Rounds.Boss, 100000f);
        string got = string.Join(" ", Stock().Select((amount, i) => amount - before[i])), expected = string.Join(" ", usual.Select(amount => Mathf.RoundToInt(amount * share)));
        Require(Rounds.BossIsDead && got == expected && Souls - soulsBefore == souls && SaveSlot.Current.RoundsWon == won + 1,
            $"The boss of {distance} cells has given '{got}' and {Souls - soulsBefore} souls instead of '{expected}' and {souls}, {SaveSlot.Current.RoundsWon - won} victories");
        Require(Messages.IsOpen && Messages.Current.Title == Loc.T("Босс повержен"), "The victory is not reported");
        Messages.Answer(true);
        yield return null;
        Require(!Messages.IsOpen, "The victory is reported twice");
    }

    // ===== Rounds =====

    /// <summary>Starts a round with the first plan that fits and opens its fog: the game takes its seed from the same chance.</summary>
    private static IEnumerator Begin(int distance, RoundConditions conditions, Func<RoundLayout, bool> fits)
    {
        RectInt cells = Generator.BaseCells;
        RoundPerks perks = StagedDungeonGenerationManager.NextPerks;
        int chance = Enumerable.Range(0, 5000).First(i =>
        {
            UnityEngine.Random.InitState(i);
            RoundLayout layout = RoundLayout.Generate(UnityEngine.Random.Range(int.MinValue, int.MaxValue), cells, cells.min + cells.size / 2 + Vector2Int.right * (cells.width / 2), Vector2Int.right, distance, perks);
            return layout != null && fits(layout);
        });
        UnityEngine.Random.InitState(chance);
        Require(Rounds.StartRound(distance, CorridorSide.East, conditions), "The round was not started");
        yield return Built(RoundManager.RoundState.Running, $"the round of {distance} cells was not built");
        Require(Rounds.Enemies.All(enemy => !enemy.gameObject.activeSelf), "Enemies must sleep in the fog");
        StopEnemies();
        FogOfWar.Current.Look(Generator.Layout.Path[0], 10000); // everybody wakes up at once: later the fog would raise those who are dead by then
    }

    /// <summary>The tribe is at home, the round is closed and takes its conditions with it.</summary>
    private static IEnumerator End()
    {
        Stage();
        foreach (SquadOrderRunner unit in Tribe.Select(RunnerOf)) unit.enabled = true;
        Rounds.ReturnToBase();
        yield return Built(RoundManager.RoundState.AtBase, "the round was not closed");
        Require(Rounds.Conditions == RoundConditions.None, $"The conditions {Rounds.Conditions} have outlived their round");
    }

    private static IEnumerator Reload()
    {
        int lastSlot = PlayerPrefs.GetInt(LastSlotKey, 0);
        Require(Rounds.SwitchSlot(CheckSlot), "The slot was not written");
        PlayerPrefs.SetInt(LastSlotKey, lastSlot);
        yield return null;
        yield return null;
        yield return Built(RoundManager.RoundState.Running, "the stored round was not built");
        StopEnemies();
    }

    private static int PerRoom(int distance) => 1 + distance / 45;

    /// <param name="times">As many enemies as usual, or twice.</param>
    private static void RequireCount(int times, int bosses)
    {
        RoundLayout layout = Generator.Layout;
        int groups = layout.Rooms.Sum(room => room.Posts.Count + (room.IsGuarded ? 1 : 0)), perRoom = PerRoom(Rounds.Distance);
        int expected = (groups * perRoom + layout.Ambushes.Count * Mathf.Max(1, perRoom - 1)) * times + bosses;
        Require(Rounds.EnemiesLeft == expected && Rounds.Bosses.Count() == bosses, $"{Rounds.EnemiesLeft} enemies are in the round of {Rounds.Distance} cells with {Rounds.Conditions} instead of {expected}, {Rounds.Bosses.Count()} bosses");
    }

    private static List<(string, Vector3, float)> Roster() => Rounds.Enemies.Select(enemy => (TitleOf(enemy), enemy.transform.position, enemy.MaximumHealth)).ToList();

    /// <summary>Enemies of a round are targets here, a step lets the one it needs go.</summary>
    private static void StopEnemies()
    {
        foreach (Health enemy in Rounds.Enemies) RunnerOf(enemy).enabled = false;
    }

    /// <summary>Only these tribesmen do something, the others stand at the southern wall, farther than anybody sees.</summary>
    private static void Stage(params SquadOrderRunner[] actors)
    {
        // The base heals the wounded, that would lengthen the fights. The loaded scene begins to do it again.
        Rounds.CancelInvoke("HealAtBase");
        int i = 0;
        foreach (SquadOrderRunner unit in Tribe.Select(RunnerOf))
        {
            HealthOf(unit).ResetHealthToMaxHealth();
            unit.CancelOrder();
            unit.enabled = actors.Contains(unit);
            if (!unit.enabled) Put(unit, Generator.CellToWorld(new Vector2Int(-3, -3)) + Vector3.right * (1.5f * i++));
        }
    }

    /// <summary>Puts a tribesman to a place that is its post from now on.</summary>
    private static void Station(SquadOrderRunner unit, Vector3 place)
    {
        bool isActor = unit.enabled;
        unit.enabled = true;
        Put(unit, place);
        Require(unit.TryMove(place), $"{unit.name} has refused to go to {place}");
        unit.CancelOrder();
        unit.enabled = isActor;
    }

    private static void Toughen(Component unit)
    {
        Health health = HealthOf(unit);
        health.MaximumHealth = Tough;
        health.ResetHealthToMaxHealth();
    }

    /// <summary>Puts an enemy of the round to a place, whole again.</summary>
    private static void Post(Health enemy, Vector3 place)
    {
        Put(enemy, place);
        enemy.ResetHealthToMaxHealth();
    }

    /// <summary>One more enemy, with the numbers of its prefab.</summary>
    private static SquadOrderRunner Place(string kind, Vector3 place)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Prefabs/Enemies/{kind}.prefab");
        var body = prefab.GetComponent<CharacterController>();
        Vector3 height = Vector3.up * (body.height * 0.5f - body.center.y) * prefab.transform.localScale.y; // feet on the floor
        return Object.Instantiate(prefab, place + height, Quaternion.identity).GetComponent<SquadOrderRunner>();
    }

    // ===== Helpers =====

    private static void Hit(Health unit, float damage) => unit.Damage(damage, null, 0f, 0f, Vector3.zero);

    /// <summary>When every blow from now on comes.</summary>
    private static List<float> BlowsOn(Health victim)
    {
        var times = new List<float>();
        victim.OnHit += () => times.Add(Time.time);
        return times;
    }

    private static IEnumerable<float> Gaps(List<float> times) => times.Skip(1).Select((time, i) => time - times[i]);

    private static string Names(IEnumerable<string> titles) => string.Join(" ", titles.Distinct().OrderBy(title => title, StringComparer.Ordinal));

    private static int[] Stock() => Price.Types.Select(type => CollectedResourcesManager.Instance.GetAmount(type)).ToArray();

    /// <summary>To which side of the screen its legs go: -1, 1, or 0 for forward and back.</summary>
    private static float Walks(SquadOrderRunner unit) => Math.Sign(unit.GetComponent<Character>().CharacterAnimator.GetFloat("xSpeed"));

    /// <summary>How far the drawn unit has moved from its place on the floor.</summary>
    private static float Lean(SquadOrderRunner unit, Vector3 right) =>
        Vector3.Dot(((SpriteRenderer)Field(unit.GetComponent<CombatFeedback>(), "_sprite")).transform.position - unit.transform.position, right);

    private static object Field(object owner, string name) => owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(owner);

    /// <summary>The event was not only announced, its clip has begun. The game keeps the time, only reflection can see it.</summary>
    private static void RequireHeard(SoundId id)
    {
        object player = typeof(Sound).GetField("_current", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        Require((float)Field(((IDictionary)Field(player, "_tracks"))[id], "Started") > float.NegativeInfinity, $"{id} is silent");
    }

    /// <summary>What is on the disk, not in memory.</summary>
    private static SaveSlot Stored()
    {
        Rounds.SaveProgress();
        SaveSlot.Flush();
        return JsonUtility.FromJson<SaveSlot>(File.ReadAllText(Path.Combine(Application.persistentDataPath, $"slot{CheckSlot + 1}.json")));
    }

    private static string Describe(params SquadOrderRunner[] units) => string.Join("; ", units.Where(unit => unit).Select(unit =>
        $"{unit.name} {unit.transform.position:F1} {unit.Current}, health {HealthOf(unit).CurrentHealth:0}, target {(unit.Target ? unit.Target.name : "none")}, brawls with {(unit.Opponent ? unit.Opponent.name : "nobody")}"));
}
