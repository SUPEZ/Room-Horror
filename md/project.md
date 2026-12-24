# Room-Horror: что есть в проекте

## Коротко

Room-Horror — игра про картонное племя в подземелье. В центре базы сидит данж-мастер: племя носит ему ресурсы, он делает станки и новых соплеменников. Каждый кон — коридор до босса, длину выбирает игрок.

Игра на Unity 6 (6000.3.14f1), рендер URP. Используются TopDown Engine и FImpossible PGG. Главная сцена — `Assets/Scenes/MainHideoutScene3D.unity`.

Правила, инварианты и поведение систем — в [CLAUDE.md](../CLAUDE.md), [orchestration.md](orchestration.md) и [спеках](specs/README.md). Здесь только что где лежит.

## Где что лежит

| Путь | Что там |
|---|---|
| `Assets/Scripts` | Свой код игры, 21 папка (см. ниже) |
| `Assets/Editor` | Редакторский код: проверки игры и инструменты художника |
| `Assets/Scenes` | Сцены; главная — `MainHideoutScene3D.unity` |
| `Assets/Art` | Рисунки художника: анимации, спрайты, материалы, шейдеры |
| `Assets/Prefabs` | Префабы: персонажи, враги, уровни, UI |
| `Assets/ScriptableObjects` | ScriptableObject-ассеты (наборы спрайтов и UI ресурсов) |
| `Assets/LevelGeneration` | Ассеты генерации уровня: план сборки, склад |
| `Assets/Settings` | Настройки URP и шаблон сцены |
| `Assets/MMData` | Данные MoreMountains (достижения) |
| `Assets/TextMesh Pro` | Шрифты и шейдеры TextMesh Pro |
| `Assets/Plugins`, `TopDownEngine`, `TBSFramework`, `FunkyCode`, `FImpossible Creations`, `Cainos`, `MPUIKit`, `Nytrock` | Чужой код и ассеты; не правим (список в CLAUDE.md) |
| `Packages` | `manifest.json` — версии пакетов Unity |
| `ProjectSettings` | Настройки проекта Unity |
| `md` | Документы; `md/specs` — спеки систем |
| `Tools/Agents` | `compile-check.sh` (проверка компиляции) и `project-copy.sh` (копия проекта для проверок) |
| `.claude`, `.agents/skills` | Роли агентов и навык `room-horror-unity` |

## Код по папкам

| Папка | Что там |
|---|---|
| `AI` | ИИ соплеменников: действие «собрать ресурс» и решения по его итогу |
| `Building` | Станки и декор на сетке базы (`BaseBuilding`, `BaseGrid`, `Decor`) |
| `Camera` | Камера: одна установка для двух режимов, свободная камера, переключение режимов |
| `Characters` | Племя: приказы отряду, сбор ресурсов, координатор персонажей, отклик на бой |
| `Decals` | Декали (трещины, пятна) на полу и стенах, подгонка к пиксельной сетке |
| `DungeonMasters` | Данж-мастер: виды станков и их порядок в сохранении |
| `Environment` | Отслеживание угла камеры |
| `Fog` | Туман войны: что племя ещё не видело |
| `GameModes` | Режимы мыши: выделение (`ManipulatorMode`), стройка, снос |
| `General` | Поворот объектов к камере |
| `LevelGeneration` | Генерация уровня: план кона, двери базы, поэтапная сборка |
| `Light` | Фонари, гирлянда, общий вид мира и постобработка (`WorldLook`) |
| `Managers` | Цикл кона (`RoundManager`), слот сохранения (`SaveSlot`), менеджер задач |
| `NPC` | Решения НПС (например, работа) как ScriptableObject |
| `NavigationContext` | Контекст навигации |
| `Resources` | Ресурсы: узлы, сбор, цены, вид на экране |
| `Rounds` | Что лежит в комнатах кона: ресурсы, чертежи, карты, пленники |
| `Settings` | Параметры окна «Параметры» (`GameSettings`) и переводы (`Loc`) |
| `Spawners` | Появление племени: каждый получает своё место |
| `Tasks` | Задача «собрать» и её состояния |
| `UI` | Рабочий стол в стиле Windows 2000: окна, иконки, миникарта, список племени |
| `Upgrades` | Дерево улучшений и учёность: что изучено (`Upgrades`), узлы и цены (`UpgradeTree`) |
| `Assets/Editor` | Проверки: кон (`RoundPlayCheck`), приказы и управление (`SquadOrderPlayCheck`), окна (`WindowPlayCheck`), правила проекта (`ProjectRulesCheck`); общая основа игровых проверок — `PlayCheck`. Инструменты для декалей и пиксельных картинок |

## На чём сделано

Пакеты Unity (`Packages/manifest.json`):

| Пакет | Версия |
|---|---|
| URP (`com.unity.render-pipelines.universal`) | 17.3.0 |
| Input System | 1.19.0 |
| AI Navigation | 2.0.12 |
| Cinemachine | 3.1.2 |
| uGUI | 2.0.0 |
| ProBuilder | 6.0.9 |
| 2D Pixel Perfect | 5.1.1 |
| Timeline | 1.8.12 |
| Visual Scripting | 1.9.11 |
| Post Processing | 3.5.4 (старый, в URP не действует) |
| Test Framework | 1.6.0 |
| `com.unity.pipeline` | 1.0.1 |

Чужие ассеты и свои папки, размер в `Assets` проекта (МиБ, замерено 24.12.2026):

| Папка | Размер, МиБ |
|---|---|
| `TopDownEngine` | 409.0 |
| `TBSFramework` | 220.3 |
| `FunkyCode` | 21.2 |
| `Plugins` | 21.0 |
| `FImpossible Creations` | 16.4 |
| `Cainos` | 2.9 |
| `Art` (свой) | 1.5 |
| `Scripts` (свой) | 0.4 |

## История

53 коммита в `main`, последний — 2026-08-09. Авторы: Nikita (37), Mamoruhik (15, художник), SUPEZ (1). Есть ветка `origin/art`, её последний коммит — 2026-07-18.
