---
name: room-horror-unity
description: Project-specific Unity workflow for Room Horror. Use when inspecting, debugging, implementing, or validating gameplay, camera modes, squad orders, resource gathering, economy and base building, upgrades and souls, automation, rounds without the player and behaviour groups, sound, enemies, fights, round conditions, places of the dungeon, fragile walls and the journal of a round, rounds and PGG generation, fog of war, save slots, the desktop interface, localisation, sprites and light, scenes, prefabs, or Unity asset metadata in C:\UnityProjs\Room-Horror.
---

# Room Horror Unity

## Start every task

1. Read `CLAUDE.md` and the spec of your system in `C:/UnityProjs/docs-roomhorror/specs` (index: `README.md` there). Change the spec before the behaviour.
2. Read [references/project-architecture.md](references/project-architecture.md) for owners, callers and contracts.
3. Check `git status`; the user may have uncommitted work. No `stash`, `checkout`, `reset`, `restore`.
4. All documents live in the repository `C:/UnityProjs/docs-roomhorror`, its `README.md` is the map. Write no documents into the game repository.

## Contracts

- One owner per state; windows never become a second source of truth.
- Player text only through `Loc.T` / `Loc.F`, English added at once.
- World sprites: normal map, lit material, `flipX`, one drawn pixel is 1/32 m (ART-24); check from four camera sides.
- Save fields are only added. Enum values that are stored as numbers too, the list is in the architecture reference.
- New assets need `.meta` files; keep GUIDs. Change scenes and prefabs with an editor script in the copy; the user edits the scene, do not save it without need.
- No search of the scene (`FindObjectsByType`) every frame.
- Do not edit vendor code (list in `CLAUDE.md`).
- `[SerializeField] private`, comments in English and only about why, `AddComponentMenu("Room Horror/...")`.

## Diagnose before fixing

Find the first step that fails. Do not widen distances, radii or masks without evidence.

### A unit does not walk

1. `FreeCameraStateMachine.CurrentState` is `Manipulator` and `ManipulatorMode` is enabled (keys 1-4 switch it).
2. Selection is not empty, the pointer is not over UI.
3. Console: `[SquadOrder]` says how the click was classified, `[SquadOrderRunner]` why a unit refused.
4. The ray hits floor and the destination samples onto the NavMesh with a complete path.
5. The unit is AI, alive, its `CharacterPathfinder3D` is active.
6. The pathfinder sets movement while `AIBrain` is suspended; on the way to a resource `CharacterGatherer` does.
7. It walks somewhere else or turns back: is `SquadOrderRunner.IsAutomatic` set? Then `Automation` leads it, repeat with its switches off; a scientist has no switch, give its group the work «Ждать». In the state `Returning` `RoundManager` sends everybody home, and `AutoRounds` closes and starts rounds while its switch is on.
8. It walks about the base without any order: that is its stroll, an order ends it.

### An object is black or light does not work on it

1. Is it only covered by fog (`FogOfWar.IsOpen`)?
2. Material is `CharacterLitMat` and the sprite has `_NormalMap` (run `ProjectRulesCheck`).
3. No negative scale in the object, its parents or its clips.
4. It has `RotateTowardsCamera`, and the rendering layer `Sprites` exists: otherwise the sprite light skips it.
5. `WorldLook` is in the scene and `CameraManager.viewLight` is set.
6. Switch `LampShadows` off: if it gets lighter, the place is in the shadow of a thing or of a wall.

### The fog does not open

1. A round is covered: `Look` does nothing without a layout (`CoverRound`).
2. The unit is in `CharacterTaskManager.RegisteredCharacters`.
3. The cells are linked (`RoundLayout.AreLinked`; a hidden room only after `OpenHidden`) and within `SightOf`; `CellOf` gives the expected cell.
4. Cells are open but the picture is dark: `FogOfWar` material and the camera depth texture.

### A slot is not restored

1. Console: `[SaveSlot]` (unreadable file, kept as `.broken`, or not written), `[RoundManager]` (stored round dropped, unknown records), `[Decor]` and `[Upgrades]` (unknown kind).
2. Read `slot1.json`…`slot3.json` in `Application.persistentDataPath`: was the value written at all?
3. Was `SaveProgress` called after the change? It does nothing until `RestoreTribe` has run.
4. Restore order is base → round → tribe; the failing step tells where to look.

### A window is in the wrong place

1. A stored place wins over the home place: `GameSettings.TryGetPlace`, keyed by object name. "Вернуть окна и значки на место" in the parameters resets it.
2. `ScreenPlace` keeps gaps to the nearest corner; the area is the parent rect of the item.
3. Check `Desktop.ScaleFor` for the screen and interface size, and the minimum size of the item.
4. `MessageBox` is not remembered, it is always centred.

## Validate

Follow [references/validation.md](references/validation.md). Never claim gameplay works from compilation alone.
