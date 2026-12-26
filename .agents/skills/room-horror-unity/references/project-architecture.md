# Project architecture

How the systems connect and what must not break. Required behaviour is in `specs/*.md`, numbers in `game-loop-and-difficulty.md`, ownership rules in `orchestration.md`: these paths are from `C:/UnityProjs/docs-roomhorror`, the repository of documents.

## Scene

`Assets/Scenes/MainHideoutScene3D.unity` is the game, first in the build list: opening a save slot reloads it by build index. The whole interface is `Assets/Prefabs/UI/Desktop.prefab`. Serialized numbers live in prefabs, the scene and `Assets/ScriptableObjects`, a new default in a script does not change them. Difficulty, rewards and sight are in code; the table of places is in `game-loop-and-difficulty.md`.

## One owner per state

| State | Owner |
|---|---|
| selection | `ManipulatorMode` |
| round, its conditions, gifts of the altars, rolls of tape | `RoundManager` |
| found and broken fragile walls | `FragileWall` |
| resources | `CollectedResourcesManager` |
| fog | `FogOfWar` |
| things at the base | `DungeonMaster`, `Decor`, `ScholarTables` |
| scholarship, learnt upgrades | `Upgrades` |
| levels bought for souls | `SoulUpgrades` |
| switches of the automation | `Automation` |
| rounds without the player | `AutoRounds` |
| behaviour groups | `TribeBehavior` |
| parameters | `GameSettings` |
| everything that sounds | `Sound` |
| slot data | `SaveSlot` |

Windows only show and ask. They keep no game state.

## Control modes and camera (`specs/camera-and-controls.md`)

- `CameraManager` owns `FreeCamera` / `CharacterFollow` (`ToggleMode`, F4) and the view side (`ViewSide`, `TurnView`, Q/E). Camera is orthographic.
- `FreeCameraStateMachine` (keys 1-4): `None`, `Manipulator` (start), `Builder`, `Bulldozer`. `CameraManager` enables the one matching component on `OnStateChanged`.
- Direct control: `CharacterProvider.SetCharacterType` cancels the unit's squad order and gather task.
- `PointerRaycast` passes through walls seen from behind; use it for clicks into the world.
- `SetBounds` (called by `FogOfWar`) limits panning, `Show` glides to a place. While `CameraManager.IsTyping`, keys must be ignored.

## Round loop (`specs/rounds-and-generation.md`)

- `RoundManager`: states `Loading`, `AtBase`, `Building`, `Running`, `Returning`, `Lost`; difficulty formulas, enemies, boss reward, saving. Callers: `RoundWindow` (`StartRound`, `ReturnToBase`, `ContinueRound`), `AutoRounds` (`StartRound`, `ReturnToBase`), `RoundMessages` (`CloseLostRound`), `Desktop` (`SwitchSlot`, `RestartSlot`). Event: `Changed`.
- `RoundLayout.Generate`: plain C#, no Unity objects. Same seed, base, exit, length and `RoundPerks` give the same plan. Randomness only from the seed.
- Halls, wells and hidden rooms come with the perk `Buildings`; without it the plan of an older slot is the same to the cell. A hall (`Hangar`) lies on the main way: `Path` goes through it, but its cells belong to the room, not to `Corridor`. `Missing` are columns, `Posts` places of enemies, `Stock` places of nodes with the cache last. `Pits` have no floor: one sees over them, nobody may be put there. Go through `AllCells` of a room, not through `Cells`.
- `StagedDungeonGenerationManager`: `BuildRound` / `RebuildRound` / `RemoveRound` build geometry under `RoundRoot`, one section per frame, then update the NavMesh. It also hangs lamps and closes the exits. The base stays. State is polled by `RoundManager` (`GenerationState`).
- `RoundManager.BeginRound` order: cover with fog, spawn enemies, `RoundContents.Fill`, `OpenExit`. Each enemy, room and dead end reseeds `Random`, so a dead enemy or a taken find does not move the others; everything that is not the plan (strolls, lines of the dungeon master) has a `System.Random` of its own. Stored data refers to them by index: the dead ends are counted after the rooms, the finds of hidden rooms after the dead ends, four numbers for each.
- `RoundContents`: resource nodes, finds and the camp in the rooms, caches, altars and shops in the dead ends; puts them and the round lamps to sleep in the fog. It holds the list of enemy kinds too. `SpotOf` tells the kind and the cell of every find, of a taken one as well.
- `RoundFind`: blueprint, tape, captive, cache; taken by coming close (`TryTake`), a captive only after its guards are dead, a blueprint also by a click. Static event `Taken` feeds `RoundMessages`.
- `BaseDoor.Open`: crumbles a copy of the sprite texture (the asset stays whole), then removes the blocker.

## Conditions and places of a round (`specs/round-conditions.md`, `specs/dungeon-places.md`)

- `RoundConditions` and `AltarGifts` are flags in `RoundManager` (`Conditions`, `Gifts`): set by `Prepare` before the round is built, stored with it, gone with its end (`EndConditions`). Everybody else asks `RoundManager.Has(condition)` and `RoundManager.FactorOf(gift)`. Bit 1 of the conditions was the one without lamps, do not use it again.
- With `TwoBosses` there are two of them: ask `RoundManager.Bosses` (the living ones), `Boss` is only the first. The round is won with the last one.
- `RoundManager.Tapes`: `SaveWithTape` hears `Health.OnHit`, which comes before the engine looks whether the unit is dead. With tape there is no death at all.
- Distance, exit and conditions the player has left in `RoundWindow` are `RoundManager.Choice`, kept in the slot. `AutoRounds` starts the next round with them.
- `RoundPlace` is an altar or a shop. A click from any distance fires the static event `Clicked`, `Desktop` opens `PlaceWindow`. `TryTakeGift` and `TryTrade` take the price and save.
- `RoundCamp.Current` is null while the fog hides the camp. Like the base it heals and takes cargo, but only in the state `Running`: it does not close a round.

## Fragile walls and the journal (`specs/fragile-walls.md`, `specs/round-journal.md`)

- `FragileWall` stands in front of an ordinary wall of the corridor and shows nothing until it is found. A scientist with the order `Inspect` calls `Search`; `Found` holds the found and the broken ones, the slot keeps the numbers of their rooms. Nothing may give away a wall nobody has found: no window, hint, refused order or log. `Automation` only prefers the places it can be seen from (`CanFindFrom`).
- The order `Break` (`TryBreak`) is for fighters only, each has a place of its own. The wall counts real blows of the weapon (`HitWall`), so clicks and repeated orders make it no faster.
- When it falls, `RoundLayout.OpenHidden` links the room, the fog looks again (`LookAgain`) and `LampShadows` builds its walls anew. The NavMesh needs nothing: the floor is there, only the obstacle of the wall has cut it.
- `RoundJournal` keeps nothing in the slot: twice a second it reads the open cells, `RoundContents`, the nodes and `FragileWall.Found`. `JournalWindow` makes it, `RoundWindow` shows its line `Left`. A new thing to find needs its row there.

## Enemies (`specs/enemies.md`)

- `EnemyKind` on a prefab says from which distance and how often it comes. The kind is chosen after the place, from the seed of that enemy, and is not stored.
- `SquadOrderRunner` leads them like tribesmen; damage, `AttackRange` and `Pace` are set in the prefab. A weapon without `DamageOnTouch` (`EnemyGun`, `EnemyBomb`) asks it for the damage and is stopped by walls.
- `EnemyShield` is the damage processor of `Health`, it takes the first blows whole. `CombatFeedback` is silent about a blow without damage.
- `BossRage` works once in a fight: at half of the health in long rounds, after the first blow with `AngryBoss`. The runners it calls (`RoundManager.CallHelpers`) are not stored: a loaded boss is whole and calls the next ones.

## Fog (`specs/fog-and-exploration.md`)

- `FogOfWar` sits on the generator object. `ShowBase` and `CoverRound` are called by `RoundManager`.
- Opening: `FogOfWar` calls `Look` for every registered tribesman whose cell or sight has changed, `SightOf(role)` steps along linked cells of `RoundLayout`; the upgrade `OldMap` calls it too. Open cells stay open.
- Hiding: `Hide(thing, cell)` deactivates enemies, lamps, nodes, finds, places and the camp until the cell opens. A sleeping enemy runs no `Update` and `FindObjectsByType` does not see it.
- Scouting: `TryGetFrontier` / `ForgetGoal`, used by `SquadOrderRunner`. `OpenWalls` gives `Automation` the walls a scientist can look at, the edge of a well is none.
- The picture is one cloud triangle with `Assets/Art/Shaders/FogOfWar.shader`; it needs the camera depth texture.

## Tribe and orders (`specs/tribe-orders-combat.md`)

- `ManipulatorMode`: selection (`SelectionChanged`), right click → menu (`UnitMenuRequested`, `BuildingMenuRequested`, without a selection `EnemyMenuRequested`) or order (attack, gather, break, return, move). A resource without a selected worker and a fragile wall without a selected fighter call the nearest one (`SendNearest`), those without an order of the player first; the selection stays. Listeners: `HeroSelectionListView`, `UnitMenu`. `SquadWindow` polls it. Do not keep a second selection list.
- `SquadOrderRunner`: the only executor of orders, for tribesmen (layer 9) and enemies (layer 13). Suspends `AIBrain` for the length of an order. Movement is TopDown Engine `CharacterPathfinder3D`, not `NavMeshAgent`. Move and return orders ignore enemies (that is retreat). With an attack order the unit strikes when its own enemy is in reach; when others close the way, it strikes those beside it and goes on (`Victim`). The two seconds a blow holds the unit do not count as a closed way.
- A fight is a state: `Opponent`, `Rival` and `Edge` of `SquadOrderRunner` say with whom, and who of the two holds out longer. It lasts from blow to blow, damage and rate are those of the weapon, there is no knockback. `CombatFeedback` draws it and calls `FightCloud.Show` every frame; a cloud nobody calls goes away by itself.
- `Stroll` at the base is no order: `Current` stays `None` and everybody else sees a unit that waits. Whatever takes the unit over must call `EndStroll`, otherwise it keeps the slow pace.
- `KeepDistance` pushes aside only those who walk, by less than their own walk, so nobody gets stuck. Whoever stands at its place is not moved.
- `CharacterGatherer`: one gather cycle with a reserved `ResourceNode` slot, it walks there by its own path, without the pathfinder; unloads by itself near the dungeon master. `SquadOrderRunner` assigns it through `CharacterTaskManager.TryAssignGatherTask` (events `GatherTaskStarted` and others).
- `SquadOrderRunner` and `CharacterGatherer` both walk from corner to corner with `SquadOrderRunner.HasPassed`: on slow frames a unit steps over a corner and would circle around it.
- A scientist has two orders of its own, only `Automation` gives them: `Work` at a side of a table (`Table`, `Side`) and `Inspect` at a wall. At its place (`IsInPlace`) it stops at once: sliding on, it would take itself for pushed away and walk to and fro.
- A medic has the order `Heal`: it goes to a wounded one (`Patient`) and stays near it until it is whole. A scout the automation has sent to a find walks with `Move`, `Find` says to which one.
- Healing: `RoundManager` heals everybody at the base and at an open camp once a second, `TribeMedic` those near it on top of that. A fighter is `MustHeal` from a third of its health until it is whole.
- `CharacterTaskManager.RegisteredCharacters` is the list of the tribe. Role rules: `CharacterRoleProfile.CanAcceptTask`.
- `UnitMenu` keeps no state: orders (`TryAttackNearest`, `TryExplore`, `TryGoToFind`, `TryProspect`), direct control, rename, recycle, properties; for things at the base move, upgrade, remove; for an enemy who attacks it, and its properties.
- `CharacterSpawner`: creates units, adds missing components, `ApplyStats` from role, upgrades, machines, souls and gifts. After a change of any of them call it for the whole tribe.

## Economy and building (`specs/economy-and-building.md`)

- `CollectedResourcesManager`: amounts, event `ResourceAmountChanged`. `Price` pays all resources or nothing (`TryPay`).
- Souls (`ResourceType.Souls`) come from dead enemies (`RoundManager.CountKill`, conditions add some to the boss) and from shops. `Price` does not know them: `SoulUpgrades` and `RoundPlace` take them with `TrySpendResource`.
- `SoulUpgrades` (static, `specs/souls.md`): levels without a limit, `TryBuy`. `FactorOf` multiplies what machines and the tree give. The tab «Души» of `DungeonMasterWindow` shows them.
- `DungeonMaster`: `Feed`, machines (`TryBuildMachine`, `TryUpgradeMachine`, `Learn`), tribesmen (`TryMakeTribesman`, `TryRecycle`). Static event `Clicked` opens its window. No event tells about changes, `DungeonMasterWindow` calls it and asks again four times a second.
- `Decor` (same object): price list, standing things, `TryBuild`, `Remove`, stores cells as `DecorType` names.
- `ScholarTables` (same object): any number of tables, four in a square become one big table with a place at every side. `FreePlaces` says where a scientist can stand now. `DungeonMaster` keeps only the blueprint and the price (`MachineType.ScholarTable`), there are no levels.
- `BaseGrid`: 1 m cells, `Check` says why a place is not free. `BaseBuilding`: anything on the grid, list `All`, pushes units out after `MoveTo`.
- Neighbours (`specs/machine-neighbours.md`): `BaseBuilding.Neighbours` finds machines of other kinds that touch a place, `DungeonMaster.BonusOf` has their share in it already. When a machine or a table is placed or moved, call `DungeonMaster.ApplyMachines`: it changes the tribe and saves. `NeighbourTapes` only draws the tape.
- `BuilderMode`: ghost and grid for a `Plan`; payment happens in `Plan.Build` on the click, so cancelling costs nothing. Both bring `Manipulator` back; there is no event, ask `enabled`.
- Append only, their numbers are stored: `MachineType`, `ResourceType`, `CharacterRoleType`, `CorridorSide`, `TribeWork`, `SoulUpgradeType`, the bits of `RoundPerks`, `RoundConditions` and `AltarGifts` in the save file, `RoomKind` in the print of its plan, `DecorType` in `CardboardFactory.prefab`, `UpgradeType` in `CardboardUpgrades.asset`, `SoundId` in `SoundTable.asset`.

## Upgrades (`specs/upgrades.md`)

- `Upgrades` (on the dungeon master): scholarship, points, learnt nodes. The system that uses a node asks `Upgrades.Has(type)` or `Upgrades.Of(type)` (its number, 0 when not learnt); event `Changed`. Numbers live in `Assets/ScriptableObjects/CardboardUpgrades.asset`, not in code.
- Nodes of the dungeon branch act through `RoundPerks`: fixed when a round starts and stored with it, so a node learnt later or a loaded slot does not change a running round. During a round ask its perks, not `Upgrades`.
- Only scientists at work give scholarship: those in place at a table with time, at the base too, those who explore (`Inspect`) for what the tribe finds. `RoundManager` and `RoundFind` report rooms, finds and the boss with `StudyRooms`, `StudyFind`, `StudyBoss`. What the tables have given while the slot was closed (`SaveSlot.ClosedFor`) comes without a sound at the end of `RestoreTribe`, with `StudyWhileClosed`.
- `UpgradesWindow` only shows the tree and calls `TryLearn`.

## Automation and behaviour groups (`specs/automation.md`, `specs/behavior.md`)

- `Automation` (on the dungeon master): the switches live in the slot, `IsOn` is false while the node is not learnt. `AutomationWindow` calls `Set`, `Upgrades.TryLearn` calls `SwitchOnLearnt`: every switch but `AutoRound` turns on with its node.
- `TribeBehavior` (static): groups inside the roles, each with its work (`TribeWork`) and the checkbox «Убегать из боя» (`Flees`). The first group of a role is always there, new tribesmen come to it. `BehaviorWindow` changes them, `Automation.Restart` makes the units follow at once.
- `Think` gives orders once a second, only in the state `Running`; on the way home `RoundManager.CallHome` does it. It takes free units and those it leads itself, never a unit with an order of the player or under direct control. Fighters without an enemy break the walls the scientists have found.
- Two things need no switch: a scientist with the work `AtTable` goes to a free place at a table whenever there is one, without a round too, and a wounded fighter whose group runs away goes home until it is whole.
- It has no movement of its own: orders go through `SquadOrderRunner` and get the mark `IsAutomatic`, any other order removes it. The runner asks back between two thoughts: `SendHome` (nothing left to explore, to take or to heal), `TryRetreat` (a unit whose group runs away has seen an enemy), `Avoids` and `TryTurnBack` (the enemy, or the one that closes the way to it, stands at the boss its group must not fight; near is measured along the way, `WayTo`).
- `AutoRounds` (same object, `specs/auto-rounds.md`) gives no orders to units: it calls the tribe home when `Automation.IsTribeIdle`, starts the next round and switches itself off when the tribe or the income is gone. `AutomationWindow` and `RoundWindow` show its `SecondsLeft`, `Obstacle` and `Since`.
- A hidden scout (`SquadOrderRunner.IsHidden`) is neither noticed nor fights, and it walks through enemies: an ambush closes the whole corridor. `CombatFeedback` makes it see-through, the grid of holes in the shader walks with the sprite (`SpriteGrid`).

## Save slots (`specs/saves.md`)

- `SaveSlot`: three slots, one JSON file each in `Application.persistentDataPath`. Fields are only added; an empty value means the old behaviour, a work its role does not have is read as the first choice. `SaveSlot.StoredRound` keeps only what the tribe has changed, the rest repeats from the seed.
- Written by `RoundManager.SaveProgress`: every 20 s, at the base too, on quit, a lost tribesman, the dead boss, find, gift, deal, found or broken wall, purchase, learnt upgrade, soul level, switch of the automation, change of a group, move, rename, round start and close, slot switch. Frequent events (feeding, an ordinary kill, a used tape) call `SaveSoon`: one save within a second. Callers write their own fields first (`Machines`, `Decor`, `Tables`, `Blueprints`, `Groups`).
- The file is written in the background: `SaveSlot.Flush()` before reading or replacing it.
- Restore order: **base** (resources, `RestoreMachines`, `ScholarTables.Restore`, `Decor.Restore`) → **round** (`RebuildRound`, then `BeginRound` with the stored data) → **tribe** (`RestoreTribe`). Nothing is saved before the tribe is back, so a half-loaded scene cannot overwrite the slot.
- A round whose plan print differs or that fails to build is dropped with a warning; the tribe stays at the base. The print knows the corridor, ambushes, rooms, wells and `EnemiesPerRoom` only: other columns, posts or stock of a hall, another count or order of enemies in `BeginRound` or of nodes in `RoundContents.Fill` silently gives `Killed` and `Left` of stored rounds to others. Kinds of enemies, gifts and deals repeat from the seed too: a change of their lists changes them in the rounds of old slots.

## Interface (`specs/desktop-ui.md`)

- `Desktop`: opens, focuses, closes windows, taskbar, start menu, interface scale (`ScaleFor`).
- `DesktopItem`: draggable thing inside its parent rect, base of `DesktopWindow` and `DesktopIcon`. `ScreenPlace` = gaps to the nearest corner, always clamped on screen. Places are stored in `GameSettings` by object name.
- Reuse `DesktopWindow`, `ClassicButton`, `MessageBox` (queued, modal), `ShopRow`, `PopupMenu`.
- The stock is shown by `ResourcesViewHandler` in three places: its window, beside the clock and in `ResourceTip` over the dungeon master.
- `DungeonMasterTalk` hears what happens from `Sound.Played` and has the lines for it in one table; the balloon stays under the windows and lets clicks through.
- `GameSettings`: per computer (PlayerPrefs), not per slot; change `Current`, call `Save`; event `Changed`.
- `Loc.T` / `Loc.F`: the Russian text is the key, English in `Loc.English.cs`; event `Loc.Changed`. No player text inside `$"…"`.
- `RealtimeMinimapController` draws the map; layer 10 (`MinimapHidden`) is left out of it.

## Light and sprites (`specs/art-and-light.md`)

- `WorldLook`: ambient colours, post processing, brightness, and a directional light under `CameraManager.viewLight` that shines only on rendering layer `WorldLook.SpriteLayer`, named `Sprites` (`SpriteLightLayer` restores the name).
- `RotateTowardsCamera` turns sprites to the camera and puts them on that layer. A sprite without it gets no sprite light.
- Every world sprite: `CharacterLitMat` plus `_NormalMap` in Secondary Textures. Only shining parts (`GlowMat`) and shadows are exempt. Mirror with `flipX`, never a negative scale.
- With the SRP Batcher `flipX` and `color` of a `SpriteRenderer` are not in the vertices: `Character Lit Shader` takes them from `unity_SpriteProps` and `unity_SpriteColor`. Another shader for sprites needs the same.
- `LampShadows` (prefab from `Resources`, made by `WorldLook`): shadows of things and walls from the lamps URP already draws. One pass over a flat map of the floor, then the opaque picture is darkened. `RotateTowardsCamera` adds a `LampShadowCaster` to every standing sprite; walls come from `RoundLayout` through `LampShadowWalls`, once per round and again when a fragile wall has fallen. The glow a character carries gives no shadows.
- `Lamp`: light and picture flicker, picture hidden when its wall is seen from behind. `Garland`: the New Year tree.

## Sound (`specs/audio.md`)

- `Sound` makes itself with the first sound, there is nothing in the scene. Whoever changes a state calls it at that moment: `Play(id)`, `Play(id, place)` for a sound with a place in the level, `Background(id)` for the loop behind everything. The event `Played` tells about every `Play`, also one the table keeps silent; backgrounds are not among them.
- `Assets/ScriptableObjects/Resources/SoundTable.asset` says how every `SoundId` sounds. A row with `Yields` is silent when another sound without a place has started in the same frame: call the main event before what follows from it.
- `Tools/Audio/sounds.js` makes the files of `Assets/Audio` (not the base door), `SoundImport` keeps them as they were made.

## Generation and navigation

After floors or walls change at runtime the active `NavMeshSurface`s must be updated before orders into the new area. Machines and decor cut it themselves (`NavMeshObstacle`). `RandomDecal` picks tile decals from the base or round seed, so they need no saving.
