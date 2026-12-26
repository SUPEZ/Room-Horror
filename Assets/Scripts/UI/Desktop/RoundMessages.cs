using GameModes;
using UnityEngine;

/// <summary>Tells the player what has happened in the round: finds, the end of the boss, the end of the tribe.</summary>
[RequireComponent(typeof(MessageBox))]
[AddComponentMenu("Room Horror/UI/Round Messages")]
public sealed class RoundMessages : MonoBehaviour
{
    private MessageBox _messages;
    private RoundManager _rounds;
    private bool _victoryReported;
    private bool _defeatReported;

    private void Start()
    {
        _messages = GetComponent<MessageBox>();
        _rounds = RoundManager.Instance;
        _rounds.Changed += ReportRound;
        RoundFind.Taken += ReportFind;
    }

    private void OnDestroy()
    {
        RoundFind.Taken -= ReportFind;
        if (_rounds) _rounds.Changed -= ReportRound;
    }

    private void ReportRound()
    {
        if (_rounds.BossIsDead && _rounds.Boss && !_victoryReported) // no boss: it was killed before the round was loaded
        {
            if (AutoRounds.IsOn) Tell(Loc.F("Босс повержен: {0}", _rounds.Reward));
            else
                _messages.Show(new MessageBox.Message
                {
                    Title = Loc.T("Босс повержен"),
                    Text = Loc.F("Награда: {0}. Верните племя на базу, чтобы закрыть кон.", _rounds.Reward)
                });
        }

        _victoryReported = _rounds.BossIsDead;

        bool lost = _rounds.State == RoundManager.RoundState.Lost;
        if (lost && !_defeatReported)
            _messages.Show(new MessageBox.Message
            {
                Kind = MessageBox.Kind.Error, Title = Loc.T("Племя.exe — Ошибка приложения"),
                Text = Loc.T("Программа «Племя» выполнила недопустимую операцию и закрыта: все соплеменники погибли. Данж-мастер ждёт на базе, первый рабочий бесплатный."),
                Accepted = _rounds.CloseLostRound
            });
        _defeatReported = lost;
    }

    // Nobody may be there to close a window while the rounds go on by themselves.
    private static void Tell(string text) => CameraManager.Instance.GetComponent<ManipulatorMode>().Tell(text, 5f);

    private void ReportFind(RoundFind find)
    {
        if (find.Type == RoundFind.Kind.Cache)
        {
            Tell(Loc.F("Тайник: {0}", find.Loot));
            return;
        }

        if (AutoRounds.IsOn)
        {
            Tell(find.Type switch
            {
                RoundFind.Kind.Blueprint => Loc.F("Найден чертёж: {0}", Loc.T(DungeonMaster.Current.Machines[(int)find.Machine].Title)),
                RoundFind.Kind.Captive => Loc.F("Пленник спасён: {0}", Loc.T(CharacterSpawner.Instance.GetRole(find.Role).Title).ToLower()),
                _ => Loc.T("Моток скотча: спасёт одного от смерти")
            });
            return;
        }

        switch (find.Type)
        {
            case RoundFind.Kind.Blueprint:
                ReportBlueprint(find.Machine);
                break;
            case RoundFind.Kind.Tape:
                _messages.Show(new MessageBox.Message { Title = Loc.T("Моток скотча"), Text = Loc.T("Вы нашли моток скотча. До конца кона он сам спасёт одного соплеменника от смертельного удара.") });
                break;
            case RoundFind.Kind.Captive:
                CharacterSpawner.RoleSpawnDefinition role = CharacterSpawner.Instance.GetRole(find.Role);
                _messages.Show(new MessageBox.Message { Title = Loc.T("Пленник спасён"), Text = Loc.F("Из клетки вышел {0}: теперь он в вашем племени.", Loc.T(role.Title).ToLower()) });
                break;
        }
    }

    private void ReportBlueprint(MachineType type)
    {
        DungeonMaster master = DungeonMaster.Current;
        DungeonMaster.Machine machine = master.Machines[(int)type];
        var price = master.MachinePrice(type);
        string text = Loc.F("Вы нашли чертёж станка «{0}»: {1}.", Loc.T(machine.Title), master.EffectOf(type)) + "\n";
        var message = new MessageBox.Message { Title = Loc.T("Чертёж станка"), Picture = machine.Sprite };
        if (price.IsAffordable)
        {
            message.Kind = MessageBox.Kind.Question;
            message.Text = text + Loc.F("Ресурсов хватает ({0}). Поставить станок на базе сейчас?", price);
            message.Accept = Loc.T("Поставить");
            message.Decline = Loc.T("Позже");
            message.Accepted = () => CameraManager.Instance.GetComponent<BuilderMode>().Begin(master.PlanOf(type));
        }
        else message.Text = text + Loc.F("Чтобы поставить его, нужно {0}. Чертёж ждёт в окне данж-мастера, вкладка «Станки».", price);
        _messages.Show(message);
    }
}
