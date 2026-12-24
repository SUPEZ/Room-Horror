using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>The minimap with the side the camera looks from.</summary>
[AddComponentMenu("Room Horror/UI/Map Window")]
public sealed class MapWindow : MonoBehaviour
{
    // In the order of CameraManager.ViewSide
    private static readonly string[] Sides = { "с юга на север", "с запада на восток", "с севера на юг", "с востока на запад" };

    [SerializeField] private TMP_Text _side;
    [SerializeField] private Button _turnLeft;
    [SerializeField] private Button _turnRight;

    private void Awake()
    {
        _turnLeft.onClick.AddListener(() => CameraManager.Instance.TurnView(-1));
        _turnRight.onClick.AddListener(() => CameraManager.Instance.TurnView(1));
    }

    private void Update() => _side.text = Loc.T(Sides[CameraManager.Instance.ViewSide]);
}
