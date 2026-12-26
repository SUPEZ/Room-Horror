using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Owner of everything that sounds. Whoever changes a state says what has happened, the table says how it sounds.
/// The sources stand apart from the level: a removed round does not cut off its last sounds.
/// </summary>
[AddComponentMenu("Room Horror/Sound")]
public sealed class Sound : MonoBehaviour
{
    private sealed class Track
    {
        public SoundTable.Row Row;
        public AudioSource[] Voices;
        public int Oldest, Variant;
        public float Started = float.NegativeInfinity;
    }

    private static Sound _current;

    private readonly Dictionary<SoundId, Track> _tracks = new Dictionary<SoundId, Track>();
    private readonly List<Track> _loops = new List<Track>();
    private readonly System.Random _chance = new System.Random(); // UnityEngine.Random belongs to the plan of a round
    private SoundTable _table;
    private SoundId? _background;
    private int _lastFrame = -1;

    private static Sound Current => _current ? _current : _current = new GameObject("Sound").AddComponent<Sound>();

    /// <summary>Every event, also one that the table or the interval keeps silent.</summary>
    public static event System.Action<SoundId> Played;

    /// <summary>An event of the whole game or of the desktop, without a direction.</summary>
    public static void Play(SoundId id)
    {
        Played?.Invoke(id);
        Current.Begin(id, null);
    }

    /// <summary>An event in the level: the farther from the place the camera looks at, the quieter.</summary>
    public static void Play(SoundId id, Vector3 place)
    {
        Played?.Invoke(id);
        Current.Begin(id, place);
    }

    /// <summary>The loop behind everything, null for silence. One flows into another.</summary>
    public static void Background(SoundId? id) => Current.Change(id);

    private void Awake()
    {
        _table = Resources.Load<SoundTable>("SoundTable");
        if (!_table)
        {
            Debug.LogWarning("[Sound] There is no SoundTable in Resources, the game is silent.");
            return;
        }

        foreach (SoundTable.Row row in _table.Rows)
        {
            if (row.Clips.Length == 0) continue;
            var track = new Track { Row = row, Voices = new AudioSource[Mathf.Max(1, row.Voices)] };
            for (int i = 0; i < track.Voices.Length; i++) track.Voices[i] = gameObject.AddComponent<AudioSource>();
            _tracks.Add(row.Id, track);
        }
    }

    private void Begin(SoundId id, Vector3? place)
    {
        if (!_tracks.TryGetValue(id, out Track track)) return;
        SoundTable.Row row = track.Row;
        if (Time.unscaledTime - track.Started < row.Interval) return;

        float volume = row.Volume, side = 0f;
        CameraManager cameras = CameraManager.Current;
        if (place.HasValue && row.Range > 0f && cameras)
        {
            // Counted once, at the start: sounds of the level are shorter than half a second.
            Vector3 offset = Vector3.ProjectOnPlane(place.Value - cameras.Target.position, Vector3.up);
            volume *= 1f - Mathf.InverseLerp(_table.Near, row.Range, offset.magnitude);
            if (volume <= 0f) return;
            Camera view = cameras.mainCamera;
            side = Mathf.Clamp(Vector3.Dot(offset, view.transform.right) / (view.orthographicSize * view.aspect), -1f, 1f);
        }
        else
        {
            if (row.Yields && _lastFrame == Time.frameCount) return;
            _lastFrame = Time.frameCount;
        }

        AudioSource voice = track.Voices[track.Oldest];
        track.Oldest = (track.Oldest + 1) % track.Voices.Length;
        track.Variant = (track.Variant + 1 + _chance.Next(Mathf.Max(1, row.Clips.Length - 1))) % row.Clips.Length; // not the same one twice
        track.Started = Time.unscaledTime;
        voice.clip = row.Clips[track.Variant];
        voice.volume = volume;
        voice.panStereo = side * _table.Pan;
        voice.pitch = 1f + row.PitchSpread * (2f * (float)_chance.NextDouble() - 1f);
        voice.Play();
    }

    private void Change(SoundId? id)
    {
        if (_background == id) return;
        _background = id;
        if (id == null || !_tracks.TryGetValue(id.Value, out Track track)) return;

        AudioSource loop = track.Voices[0];
        if (!_loops.Contains(track))
        {
            _loops.Add(track);
            loop.clip = track.Row.Clips[0];
            loop.loop = true;
            loop.volume = 0f;
        }
        if (loop.volume <= 0f) loop.Play(); // one that has not faded out yet goes on
    }

    private void Update()
    {
        foreach (Track track in _loops)
        {
            AudioSource loop = track.Voices[0];
            bool isOn = track.Row.Id == _background;
            loop.volume = Mathf.MoveTowards(loop.volume, isOn ? track.Row.Volume : 0f, track.Row.Volume * Time.unscaledDeltaTime / _table.Fade);
            if (!isOn && loop.volume <= 0f) loop.Stop();
        }
    }
}
