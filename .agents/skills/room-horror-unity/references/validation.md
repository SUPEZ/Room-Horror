# Validation

Run commands from the project root.

## Compile

`bash Tools/Agents/compile-check.sh [project folder]` compiles game and editor scripts in seconds, without Unity (needs a `Library` made by Unity). Prints errors and our warnings, or `compiled`. It does not check serialization, shaders or prefabs.

## Checks, menu `Tools → Room Horror`

| Menu item | Method | Run after changes to |
|---|---|---|
| Check the Round Loop (Play Mode) | `RoundPlayCheck.Run` | generation, economy, upgrades, fog, saves, combat, automation |
| Check Squad Orders in Play Mode | `SquadOrderPlayCheck.Run` | controls, units |
| Check the Desktop Windows (Play Mode) | `WindowPlayCheck.Run` | windows, parameters, sizes |
| Check Behaviour, Tables and Sound (Play Mode) | `BehaviorPlayCheck.Run` | behaviour groups, scholar tables, scholarship, healing, wounded fighters, sound |
| Check Halls, Walls and Journal (Play Mode) | `DungeonPlayCheck.Run` | halls, wells, fragile walls, hidden rooms, the journal |
| Check Enemies and Fights (Play Mode) | `EnemyPlayCheck.Run` | enemies, the boss, conditions of a round, fights |
| Check Places and Souls (Play Mode) | `PlacesPlayCheck.Run` | the camp, caches, altars, shops, tape, upgrades for souls |
| Check Rounds in a Row (Play Mode) | `AutoRoundsPlayCheck.Run` | automation, rounds without the player |
| Check Project Rules | `ProjectRulesCheck.Run` | new sprites, clips, sounds, texts, world prefabs, windows, materials of the dungeon, the sprite shader, the upgrade tree, the sound table |

The eight Play Mode checks use their own save slots and leave the player's alone. `ProjectRulesCheck` only reads assets.

## Running Unity

The user's Editor usually holds the project open, and **a batch run on an open project is impossible**. Work and run in a copy:

```
bash Tools/Agents/project-copy.sh make
bash Tools/Agents/project-copy.sh run RoundPlayCheck.Run
bash Tools/Agents/project-copy.sh drop
```

- The copy has its own product name, so the player's saves are safe. Never bring its `ProjectSettings.asset` back.
- `run` prints the exit code, the log path and the lines with `error CS`, `Exception` or `passed`. Exit 1 without them: open the log, the problems `ProjectRulesCheck` has found are only there.
- One run at a time; it does not start with less than 2.5 GB of free memory.
- In batch mode `WaitForEndOfFrame` never comes, a check that waits for it hangs until the timeout: use `yield return null`.
- A step that waits for the base or a round to be built uses `PlayCheck.Built`, it counts real seconds. `Until` and `Wait` count seconds of the game, which a check may speed up.
- `drop` deletes the copy with everything changed in it: move your changes out first, and compare with the project in case the user edited the same files.
- Never print the command line of a Unity process: it holds a token.

## What checks do not see

- World changes (sprites, light, fog, walls): pictures from all four sides (`CameraManager.TurnView`, keys Q/E) at several zooms. A script in the copy can render `CameraManager.mainCamera` into a `RenderTexture`.
- Windows: 1280×720 and 1920×1080, both languages, interface size 10 and 80 %.

## Evidence

Report the command, result, error count and what was not checked. Compilation is not proof that the game works.
