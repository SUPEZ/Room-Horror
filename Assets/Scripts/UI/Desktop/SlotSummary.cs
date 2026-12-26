using System;
using System.Collections.Generic;
using System.Linq;
using GameResources;

/// <summary>What the start menu tells about a save slot. Lines with nothing to say are left out.</summary>
public static class SlotSummary
{
    // A message box does not scroll, a big or damaged slot must still fit into it.
    private const int NamesShown = 8;
    private const int NameLength = 16;

    public static string Row(SaveSlot slot, int index, bool open)
    {
        if (slot == null) return Loc.F("Слот {0}: новая игра", index + 1);
        return Loc.F(open ? "Слот {0} (открыт): племя {1}, пройдено {2}" : "Слот {0}: племя {1}, пройдено {2}", index + 1, slot.Squad.Count, slot.RoundsWon);
    }

    public static string Text(SaveSlot slot, DateTime? savedAt)
    {
        var lines = new List<string>();

        string roles = string.Join(", ", slot.Squad.GroupBy(role => role)
            .Select(group => $"{Loc.T(CharacterSpawner.Instance.GetRole(group.Key).Title)} {group.Count()}"));
        if (slot.Squad.Count > 0) lines.Add(Loc.F("Племя: {0} ({1})", slot.Squad.Count, roles));

        List<string> names = slot.Names.Where(name => !string.IsNullOrEmpty(name))
            .Select(name => name.Length > NameLength ? name.Substring(0, NameLength) : name).ToList();
        if (names.Count > 0)
            lines.Add(Loc.F("Имена: {0}", string.Join(", ", names.Take(NamesShown))) +
                      (names.Count > NamesShown ? " " + Loc.F("и ещё {0}", names.Count - NamesShown) : ""));

        if (DungeonMaster.Current)
        {
            DungeonMaster.Machine[] machines = DungeonMaster.Current.Machines;
            var built = new List<string>();
            int found = 0;
            for (int i = 0; i < machines.Length; i++)
            {
                int level = i < slot.Machines.Count ? slot.Machines[i] : 0;
                if (level > 0) built.Add(Loc.F("{0} (ур. {1})", Loc.T(machines[i].Title), level));
                if (DungeonMaster.HasBlueprint((MachineType)i) && (level > 0 || slot.Blueprints.Contains((MachineType)i))) found++;
            }

            foreach (var tables in slot.Tables.GroupBy(table => table.IsBig).OrderBy(group => group.Key)) built.Add($"{Loc.T(ScholarTables.TitleOf(tables.Key))} {tables.Count()}");
            if (built.Count > 0) lines.Add(Loc.F("Станки: {0}", string.Join(", ", built)));
            if (found > 0) lines.Add(Loc.F("Чертежи: найдено {0} из {1}", found, DungeonMaster.BlueprintCount));
        }

        int scholarship = Upgrades.Current ? Upgrades.Current.ProgressOf(slot.Scholarship).level : 0;
        if (scholarship > 0) lines.Add(Loc.F("Учёность: уровень {0}", scholarship));

        int soulLevels = slot.SoulLevels.Sum();
        if (soulLevels > 0) lines.Add(Loc.F("Усилений за души: {0}", soulLevels));

        if (Decor.Current)
        {
            string decor = string.Join(", ", Decor.Current.Items
                .Select(item => (item.Title, count: slot.Decor.Count(stored => stored.Type == item.Type.ToString())))
                .Where(item => item.count > 0).Select(item => $"{Loc.T(item.Title)} {item.count}"));
            if (decor != "") lines.Add(Loc.F("Декор: {0}", decor));
        }

        string stores = string.Join(", ", new[] { "Картон", "Железо", "Электросхемы", "Души" }
            .Zip(Price.Types.Append(ResourceType.Souls), (title, type) => (title, amount: slot.Resources.Where(stored => stored.Type == type).Sum(stored => stored.Amount)))
            .Where(store => store.amount > 0).Select(store => $"{Loc.T(store.title)} {store.amount}"));
        if (stores != "") lines.Add(Loc.F("Запасы: {0}", stores));

        // Slots of older versions have wins but no count of started rounds.
        if (slot.RoundsWon > 0 || slot.RoundsStarted > 0)
            lines.Add(slot.RoundsStarted >= slot.RoundsWon
                ? Loc.F("Локаций пройдено: {0} из {1} начатых", slot.RoundsWon, slot.RoundsStarted)
                : Loc.F("Локаций пройдено: {0}", slot.RoundsWon));
        if (slot.LongestWin > 0) lines.Add(Loc.F("Самая дальняя, клеток: {0}", slot.LongestWin));
        var deeds = new List<string>();
        if (slot.RoomsExplored > 0) deeds.Add(Loc.F("Комнат открыто: {0}", slot.RoomsExplored));
        if (slot.EnemiesKilled > 0) deeds.Add(Loc.F("Врагов убито: {0}", slot.EnemiesKilled));
        if (deeds.Count > 0) lines.Add(string.Join(". ", deeds));
        if (slot.UnitsLost > 0) lines.Add(Loc.F("Потеряно соплеменников: {0}", slot.UnitsLost));

        int minutes = (int)(slot.PlayTime / 60f);
        if (minutes >= 60) lines.Add(Loc.F("Время в игре: {0} ч {1} мин", minutes / 60, minutes % 60));
        else if (minutes > 0) lines.Add(Loc.F("Время в игре: {0} мин", minutes));

        if (slot.Round.Distance > 0) lines.Add(Loc.F("Начатый кон, клеток: {0}", slot.Round.Distance));
        if (savedAt.HasValue) lines.Add(Loc.F("Сохранено: {0}", savedAt.Value.ToString("dd.MM.yyyy HH:mm")));
        // A vertical tab breaks the line without the paragraph gap of the message box, the box stays low enough.
        return string.Join("\v", lines);
    }
}
