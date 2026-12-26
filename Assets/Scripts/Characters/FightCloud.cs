using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The cloud of dust between two who brawl. CombatFeedback of both calls it every frame, without a call it breaks up by itself.
/// The clouds are kept and used again.
/// </summary>
[DefaultExecutionOrder(50)] // after CombatFeedback has called it, before RotateTowardsCamera turns the picture
[AddComponentMenu("Room Horror/Characters/Fight Cloud")]
public sealed class FightCloud : MonoBehaviour
{
    private const float FrameTime = 0.1f;
    private const float FadeTime = 1f / 3f;
    private const float ScufflePeriod = 0.6f;
    private const float Neighbourhood = 3f;
    private const int MostTogether = 3;
    private const float FeetDrop = 5f / CameraManager.PixelsPerMetre * CameraManager.Squash; // on the screen the feet of a unit are a little lower than its place on the floor

    private static readonly List<FightCloud> All = new List<FightCloud>();

    [SerializeField] private SpriteRenderer _picture;
    [SerializeField] private Sprite[] _frames;

    private SquadOrderRunner _one, _other;
    private float _calledAt;
    private float _nextScuffle;
    private int _shift; // neighbours do not blink together

    private void Awake()
    {
        _shift = All.Count * 3;
        All.Add(this);
    }

    private void OnDestroy() => All.Remove(this);

    public static void Show(SquadOrderRunner one, SquadOrderRunner other)
    {
        Vector3 place = PlaceBetween(one.transform.position, other.transform.position, one.Edge, Camera.main.transform);
        FightCloud cloud = null, free = null;
        int near = 0;
        foreach (FightCloud each in All)
        {
            if (!each.gameObject.activeSelf) free = each;
            else if (each._one == one && each._other == other || each._one == other && each._other == one) cloud = each;
            else if ((each.transform.position - place).sqrMagnitude < Neighbourhood * Neighbourhood) near++;
        }

        if (!cloud)
        {
            if (near >= MostTogether) return;
            cloud = free ? free : Instantiate(Resources.Load<FightCloud>("FightCloud"));
            cloud._one = one;
            cloud._other = other;
            cloud.gameObject.SetActive(true);
        }
        cloud.transform.position = place;
        cloud._calledAt = Time.time;
        if (Time.time < cloud._nextScuffle) return;
        cloud._nextScuffle = Time.time + ScufflePeriod;
        Sound.Play(SoundId.Scuffle, place);
    }

    /// <summary>At the feet, up to a third of the way nearer to the weaker one. It is moved along the view, not across the screen, just in front of both.</summary>
    private static Vector3 PlaceBetween(Vector3 one, Vector3 other, float edge, Transform view)
    {
        // Half of the way between them, the height of a body over the floor and a step back.
        float depth = Mathf.Abs(Vector3.Dot(other - one, view.forward)) * 0.5f + Mathf.Max(one.y, other.y) * 0.7f + 0.3f;
        one.y = other.y = 0f;
        return Vector3.Lerp(one, other, 0.5f + edge / 3f) - view.forward * depth - view.up * FeetDrop;
    }

    private void LateUpdate()
    {
        float alone = Time.time - _calledAt;
        if (alone >= FadeTime)
        {
            gameObject.SetActive(false);
            return;
        }
        _picture.sprite = _frames[((int)(Time.time / FrameTime) + _shift) % _frames.Length];
        // Less than whole, the shader leaves out a part of the pixels: it breaks up in jerks too.
        Color color = _picture.color;
        color.a = 1f - 0.3f * Mathf.Floor(alone / FrameTime);
        _picture.color = color;
    }
}
