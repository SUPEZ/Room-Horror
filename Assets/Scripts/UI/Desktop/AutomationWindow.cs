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

    // In the order of SquadOrderRunner.Order, the last one is for the units under direct control.
    private static readonly string[] States = { "ждут: {0}", "идут: {0}", "собирают: {0}", "дерутся: {0}", "возвращаются: {0}", "разведывают: {0}", "под управлением: {0}" };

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
        for (int i = 0; i < _rows.Length; i++) Show(_rows[i], Automation.Switches[i]);
    }

    private static void Show(Row row, UpgradeType type)
    {
        bool learnt = Upgrades.Has(type);
        row.Toggle.interactable = learnt;
        row.Toggle.SetIsOnWithoutNotify(Automation.IsOn(type));
        row.Name.color = row.Status.color = learnt ? Color.black : Disabled;
        row.Status.text = learnt ? StatusOf(type) : Loc.T("изучите в дереве улучшений");
    }

    private static string StatusOf(UpgradeType type)
    {
        List<CharacterRoleProfile> units = Automation.UnitsOf(type).ToList();
        if (units.Count == 0) return Loc.T("таких юнитов нет");
        if (type == UpgradeType.AutoBoss)
        {
            var boss = RoundManager.Instance.Boss;
            return Loc.F("бьют босса: {0}", boss ? units.Count(unit => unit.GetComponent<SquadOrderRunner>().Target == boss) : 0);
        }

        // Those who wait are told last.
        return string.Join(", ", units.GroupBy(unit => unit.IsAiControlled ? (int)unit.GetComponent<SquadOrderRunner>().Current : States.Length - 1)
            .OrderBy(group => group.Key == 0).ThenBy(group => group.Key).Select(group => Loc.F(States[group.Key], group.Count())));
    }
}
