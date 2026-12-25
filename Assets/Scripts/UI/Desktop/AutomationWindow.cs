using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The switches of the tribe that works by itself (docs-roomhorror/specs/automation.md, AUT-2, AUT-3).
/// The window only shows Automation and asks it to switch.
/// </summary>
[AddComponentMenu("Room Horror/UI/Automation Window")]
public sealed class AutomationWindow : MonoBehaviour
{
    [Serializable]
    private struct Row
    {
        public Toggle Toggle;
        public TMP_Text Name;
        public TMP_Text Status;
    }

    private static readonly Color Disabled = new Color32(128, 128, 128, 255);

    // In the order of SquadOrderRunner.Order, then fighters who wait for their wounds to heal, the last one is for the units under direct control.
    private static readonly string[] States =
    {
        "ждут: {0}", "идут: {0}", "собирают: {0}", "дерутся: {0}", "возвращаются: {0}", "разведывают: {0}", "у стола: {0}", "осматривают стены: {0}",
        "ранены: {0}", "под управлением: {0}"
    };

    [SerializeField, Tooltip("In the order of Automation.Switches")] private Row[] _rows;

    private float _nextRefresh;

    private void Awake()
    {
        for (int i = 0; i < _rows.Length; i++)
        {
            UpgradeType type = Automation.Switches[i];
            _rows[i].Toggle.onValueChanged.AddListener(isOn => Automation.Set(type, isOn));
        }
    }

    private void OnEnable() => _nextRefresh = 0f;

    private void Update()
    {
        // The tribe appears together with the generated base.
        if (Time.unscaledTime < _nextRefresh || Upgrades.Current == null) return;
        _nextRefresh = Time.unscaledTime + 0.25f;
        for (int i = 0; i < _rows.Length; i++)
        {
            UpgradeType type = Automation.Switches[i];
            bool isLearnt = Upgrades.Has(type);
            Row row = _rows[i];
            row.Toggle.interactable = isLearnt;
            row.Toggle.SetIsOnWithoutNotify(Automation.IsOn(type));
            row.Name.color = row.Status.color = isLearnt ? Color.black : Disabled;
            row.Status.text = isLearnt ? Describe(Automation.UnitsOf(type).ToList()) : Loc.T("изучите в дереве улучшений");
        }
    }

    /// <summary>The caption of the switch in this window, in Russian, the key for Loc.</summary>
    public static string NameOf(UpgradeType type) => type == UpgradeType.AutoGather ? "Рабочие собирают сами"
        : type == UpgradeType.AutoFight ? "Воины бьют сами" : "Разведчики разведывают сами";

    /// <summary>What these units do now.</summary>
    /// <param name="waiting">Told instead of «ждут» when the reason is known, with {0} for their number.</param>
    public static string Describe(List<CharacterRoleProfile> units, string waiting = null)
    {
        if (units.Count == 0) return Loc.T("таких юнитов нет");

        // Those who wait are told last.
        return string.Join(", ", units.GroupBy(StateOf)
            .OrderBy(group => group.Key == 0).ThenBy(group => group.Key).Select(group => Loc.F(group.Key == 0 && waiting != null ? waiting : States[group.Key], group.Count())));
    }

    private static int StateOf(CharacterRoleProfile unit)
    {
        if (!unit.IsAiControlled) return States.Length - 1;
        var runner = unit.GetComponent<SquadOrderRunner>();
        return runner.Current == SquadOrderRunner.Order.None && runner.MustHeal ? States.Length - 2 : (int)runner.Current;
    }
}
