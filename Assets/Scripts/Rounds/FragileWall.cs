using System.Collections.Generic;
using System.Linq;
using GameModes;
using LevelGeneration;
using UnityEngine;

/// <summary>
/// A wall in front of a hidden room: only a scientist finds it, only warriors break it (docs-roomhorror/specs/fragile-walls.md).
/// The wall itself is an ordinary one of the corridor, this object stands in front of it and shows nothing until it is found.
/// </summary>
[AddComponentMenu("Room Horror/Rounds/Fragile Wall")]
public sealed class FragileWall : MonoBehaviour
{
    /// <summary>From the wall to the pivot: the NavMesh begins there, the forward axis points into the wall.</summary>
    public const float StandOff = 1f;
    /// <summary>Of all fighters together.</summary>
    public const int Blows = 10;
    private const float SearchRadius = 5f;

    private static readonly List<FragileWall> Unknown = new List<FragileWall>();
    private static readonly Collider[] Seen = new Collider[4];

    /// <summary>Walls of the current round a scientist has found, the broken ones too.</summary>
    public static readonly List<FragileWall> Found = new List<FragileWall>();

    [SerializeField, Tooltip("Lies on the wall")] private SpriteRenderer _cracks;
    [SerializeField, Tooltip("Found, half broken, nearly broken")] private Sprite[] _looks;
    [SerializeField, Tooltip("On the floor: it is seen while the wall is hidden from the camera")] private GameObject _rubble;
    [SerializeField] private Collider _rubbleBody;
    [SerializeField] private ParticleSystem _dust;

    private RoundLayout _layout;
    private GameObject _wall;
    private GameObject _picture; // of the wall, once it is found
    private Renderer[] _inside;
    private int _blows;

    public bool IsBroken { get; private set; }
    /// <summary>The index of the hidden room behind it.</summary>
    public int Room { get; private set; }

    public void Setup(RoundLayout layout, int room, bool isFound, bool isBroken)
    {
        _layout = layout;
        Room = room;
        Physics.SyncTransforms(); // the wall may have been built in this very frame
        int count = Physics.OverlapSphereNonAlloc(transform.position + transform.forward * (StandOff + 0.15f) + Vector3.up, 0.1f, Seen, SquadOrderRunner.WallMask);
        for (int i = 0; i < count; i++)
        {
            var wall = Seen[i].GetComponentInParent<OrientationSwitcher>();
            if (wall) _wall = wall.gameObject;
        }

        _cracks.gameObject.SetActive(false);
        _rubble.SetActive(false);
        if (isFound || isBroken) Show();
        else Unknown.Add(this);

        // While the wall is hidden from the camera, the floor behind it would show through the thin edge of the fog.
        _inside = transform.parent.Find($"{RoundLayout.RoomKind.Hidden} room {room}").GetComponentsInChildren<Renderer>(true).Where(part => part.enabled).ToArray();
        foreach (Renderer part in _inside) part.enabled = false;
        if (isBroken) Open();
    }

    private void OnDestroy()
    {
        Unknown.Remove(this);
        Found.Remove(this);
    }

    /// <summary>A scientist has looked at the walls around it. It does not notice what is behind another wall.</summary>
    public static void Search(Vector3 place)
    {
        foreach (FragileWall wall in Unknown.FindAll(wall => wall.IsSeenFrom(place)))
        {
            Unknown.Remove(wall);
            wall.Show();
            Sound.Play(SoundId.WallFound, wall.transform.position);
            Tell(Loc.T("Учёный нашёл хрупкую стену: её сломает воин или броневой"));
            RoundManager.Instance.SaveProgress();
        }
    }

    /// <summary>A found wall that still stands so near to this place, null when there is none.</summary>
    public static FragileWall Beside(Vector3 place, float radius) =>
        Found.Find(wall => !wall.IsBroken && Vector3.ProjectOnPlane(wall.transform.position + wall.transform.forward * StandOff - place, Vector3.up).magnitude <= radius);

    /// <summary>From here a scientist would find a wall nobody knows about.</summary>
    public static bool CanFindFrom(Vector3 place) => Unknown.Exists(wall => wall.IsSeenFrom(place));

    private bool IsSeenFrom(Vector3 place)
    {
        Vector3 front = transform.position + Vector3.up * 0.5f;
        place.y = front.y;
        return Vector3.Distance(front, place) <= SearchRadius && !Physics.Linecast(place, front, SquadOrderRunner.WallMask);
    }

    private static void Tell(string text) => CameraManager.Instance.GetComponent<ManipulatorMode>().Tell(text, 6f);

    private void Show()
    {
        Found.Add(this);
        _rubble.SetActive(true);
        _cracks.gameObject.SetActive(true);
        if (_wall) _picture = _wall.transform.GetChild(0).gameObject;
    }

    /// <summary>The picture of the wall is hidden while one looks from behind, the cracks go with it. They are not its child: a click must find this wall.</summary>
    private void LateUpdate()
    {
        if (_picture) _cracks.gameObject.SetActive(_picture.activeInHierarchy);
    }

    /// <summary>One blow of a fighter.</summary>
    public void Hit()
    {
        if (IsBroken) return;
        if (++_blows < Blows)
        {
            _cracks.sprite = _looks[_blows * 2 >= Blows ? _blows * 4 >= Blows * 3 ? 2 : 1 : 0];
            Sound.Play(SoundId.WallHit, transform.position);
            _dust.Emit(10);
            return;
        }

        Open();
        Sound.Play(SoundId.WallBroken, transform.position);
        _dust.Emit(90);
        FogOfWar.Current.LookAgain();
        RoundManager.Instance.SaveProgress();
    }

    /// <summary>The NavMesh needs nothing: there is a floor under every wall, only the obstacle of the wall has cut it.</summary>
    private void Open()
    {
        IsBroken = true;
        _layout.OpenHidden(Room);
        foreach (Renderer part in _inside) part.enabled = true;
        _rubbleBody.enabled = false; // what is left of the wall is in nobody's way
        if (_wall) Destroy(_wall);
        _picture = null;
        _cracks.gameObject.SetActive(false);
    }
}
