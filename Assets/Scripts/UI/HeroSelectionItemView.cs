using GameModes;
using MoreMountains.Tools;
using MoreMountains.TopDownEngine;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

[DisallowMultipleComponent]
[AddComponentMenu("Room Horror/UI/Hero Selection Item View")]
public sealed class HeroSelectionItemView : MonoBehaviour, IPointerClickHandler, MMEventListener<HealthChangeEvent>
{
    [SerializeField] private Color _primaryColor = new Color(1f, 0.82f, 0.2f, 1f);
    [SerializeField, Tooltip("Optional, shows the role")] private TMP_Text _title;

    private ManipulatorMode _selection;
    private GameObject _unit;
    private CharacterRoleProfile _profile;
    private Health _health;
    private MMProgressBar _healthBar;
    private Image _avatar;
    private Image _background;
    private Sprite _defaultPortrait;
    private Color _defaultBackgroundColor = Color.white;

    public GameObject Unit => _unit;
    public bool IsPrimary { get; private set; }

    public void Bind(GameObject unit, ManipulatorMode selection, bool isPrimary)
    {
        if (_unit != unit) UnsubscribeFromHealth();

        _unit = unit;
        _selection = selection;
        CacheVisuals();

        var character = unit != null ? unit.GetComponent<Character>() : null;
        _health = character != null ? character.CharacterHealth : unit != null ? unit.GetComponent<Health>() : null;
        SubscribeToHealth();

        var profile = unit != null ? unit.GetComponent<CharacterRoleProfile>() : null;
        if (_avatar != null) _avatar.sprite = profile != null && profile.Portrait != null ? profile.Portrait : _defaultPortrait;
        _profile = profile;

        SetPrimary(isPrimary);
        RefreshHealth();
    }

    public void OnPointerClick(PointerEventData eventData)
    {
        if (_selection == null || _unit == null) return;
        if (eventData.button == PointerEventData.InputButton.Right && _profile != null) _selection.RequestMenu(_profile);
        if (eventData.button != PointerEventData.InputButton.Left) return;
        if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
            _selection.RemoveFromSelection(_unit);
        else
            _selection.SetPrimarySelection(_unit);
    }

    // The player can rename the unit or change the language at any moment.
    private void Update()
    {
        if (_title != null && _profile != null) _title.text = _profile.DisplayName;
    }

    private void CacheVisuals()
    {
        if (_healthBar == null) _healthBar = GetComponentInChildren<MMProgressBar>(true);
        if (_avatar == null)
        {
            _avatar = FindImage("AvatarFront");
            if (_avatar != null) _defaultPortrait = _avatar.sprite;
        }
        if (_background == null)
        {
            _background = FindImage("HeroBackSide");
            if (_background != null) _defaultBackgroundColor = _background.color;
        }
    }

    private Image FindImage(string objectName)
    {
        foreach (var image in GetComponentsInChildren<Image>(true))
            if (image.name == objectName) return image;
        return null;
    }

    private void SetPrimary(bool isPrimary)
    {
        IsPrimary = isPrimary;
        if (_background != null) _background.color = isPrimary ? _primaryColor : _defaultBackgroundColor;
    }

    private void SubscribeToHealth()
    {
        if (_health == null) return;
        _health.OnDeath -= HandleDeath;
        _health.OnDeath += HandleDeath;
    }

    private void UnsubscribeFromHealth()
    {
        if (_health == null) return;
        _health.OnDeath -= HandleDeath;
        _health = null;
    }

    private void RefreshHealth()
    {
        if (_healthBar != null && _health != null)
            _healthBar.UpdateBar(_health.CurrentHealth, 0f, _health.MaximumHealth);
    }

    private void HandleDeath()
    {
        RefreshHealth();
        if (_selection != null && _unit != null) _selection.RemoveFromSelection(_unit);
    }

    public void OnMMEvent(HealthChangeEvent healthChange)
    {
        if (healthChange.AffectedHealth == _health) RefreshHealth();
    }

    private void OnEnable() => this.MMEventStartListening<HealthChangeEvent>();

    private void OnDisable()
    {
        this.MMEventStopListening<HealthChangeEvent>();
        UnsubscribeFromHealth();
    }
}
