using System;
using GameResources;
using UnityEngine;

/// <summary>What the tribe finds in a round: a blueprint, a roll of tape, a captive, a cache. Somebody has to come close, a blueprint can also be clicked.</summary>
[AddComponentMenu("Room Horror/Rounds/Round Find")]
public class RoundFind : MonoBehaviour
{
    public enum Kind
    {
        /// <summary>The dungeon master learns to build one more machine.</summary>
        Blueprint,
        /// <summary>Saves one tribesman from a deadly blow until the end of the round.</summary>
        Tape,
        /// <summary>Joins the tribe for free when the guards are dead.</summary>
        Captive,
        /// <summary>Resources in a dead end.</summary>
        Cache
    }

    private const float Reach = 1.6f;

    [SerializeField] private Kind _kind;
    [SerializeField, Tooltip("Shows the drawing of the machine or the captive")] private SpriteRenderer _picture;
    [SerializeField, Tooltip("Drawings in the order of MachineType")] private Sprite[] _blueprints;

    /// <summary>The tribe has got it.</summary>
    public static event Action<RoundFind> Taken;

    public bool IsTaken { get; private set; }

    public Kind Type => _kind;
    public CharacterRoleType Role { get; set; }
    public MachineType Machine { get; set; }
    /// <summary>What lies in a cache. After taking: what the tribe has got, with the gift.</summary>
    public Price Loot { get; set; }
    /// <summary>Guards of a captive are still alive.</summary>
    public Func<bool> IsGuarded { get; set; }

    private void Start()
    {
        if (_kind == Kind.Blueprint) _picture.sprite = _blueprints[(int)Machine];
        if (_kind == Kind.Captive) _picture.color = Color.Lerp(Color.white, CharacterSpawner.Instance.GetRole(Role).LightColor, 0.35f);
    }

    private void Update()
    {
        foreach (CharacterRoleProfile unit in CharacterTaskManager.Instance.RegisteredCharacters)
        {
            if (Vector3.ProjectOnPlane(unit.transform.position - transform.position, Vector3.up).magnitude > Reach) continue;
            TryTake();
            return;
        }
    }

    /// <summary>A click from any distance: a blueprint is taken, the others need somebody to come.</summary>
    /// <returns>What to do, null when there is nothing to say.</returns>
    public string Click()
    {
        if (_kind == Kind.Blueprint)
        {
            TryTake();
            return null;
        }
        if (_kind == Kind.Tape) return Loc.T("Скотч спасает от смерти: пошлите сюда юнита");

        return IsGuarded != null && IsGuarded()
            ? Loc.T("Клетку стерегут враги")
            : Loc.T("Выберите юнита и щёлкните сюда правой кнопкой");
    }

    /// <summary>False while the guards are alive.</summary>
    public bool TryTake()
    {
        if (IsTaken) return true;
        if (IsGuarded != null && IsGuarded()) return false;

        IsTaken = true; // before everything else: learning a blueprint already saves the round
        Sound.Play(SoundId.FindTaken); // before the scholarship and the message: they must yield to it
        if (_kind != Kind.Cache) Upgrades.Current.StudyFind(); // there is nothing to learn from it
        switch (_kind)
        {
            case Kind.Blueprint:
                DungeonMaster.Current.Learn(Machine);
                break;
            case Kind.Tape:
                RoundManager.Instance.AddTape();
                break;
            case Kind.Captive:
                CharacterSpawner.Instance.SpawnCharacter(Role, transform.position);
                break;
            case Kind.Cache:
                Loot *= RoundManager.FactorOf(AltarGifts.Bounty);
                Loot.Give();
                break;
        }

        RoundManager.Instance.SaveProgress();
        Destroy(gameObject);
        Taken?.Invoke(this);
        return true;
    }
}
