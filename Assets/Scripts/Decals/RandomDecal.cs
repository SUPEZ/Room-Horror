using System;
using System.Linq;
using FIMSpace.Generating;
using UnityEngine;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Leaves at most one decal on a floor or wall tile. The choice depends only on the seed of the level section and on the place of the tile:
/// the base looks the same in the whole save slot, a round keeps its decals until it is closed.
/// </summary>
public sealed class RandomDecal : MonoBehaviour
{
    [Serializable]
    private struct Look
    {
        public Material Material;
        [Min(0f)] public float Weight;
        [Tooltip("Metres")] public Vector2 Size;
        [Tooltip("Where the centre of the decal may be, metres from the pivot of the tile")] public Rect Place;
    }

    [SerializeField] private DecalProjector _projector;
    [SerializeField, Range(0f, 1f), Tooltip("Share of the tiles that get a decal")] private float _chance = 0.3f;
    [SerializeField, Min(0.01f), Tooltip("Decals move by whole steps: a floor slab or a pixel of the art")] private float _step = 1f;
    [SerializeField] private Look[] _looks;

    // Not in Awake: the generator puts a tile in its place after it has been created.
    private void Start()
    {
        var section = GetComponentInParent<GridPainter>();
        Vector3 position = transform.position;
        int seed = Mix(Mix(Mix(Mix(section ? section.Seed : 0, position.x), position.y), position.z), transform.eulerAngles.y);
        var random = new System.Random(seed);

        if (random.NextDouble() >= _chance)
        {
            Destroy(_projector.gameObject);
            return;
        }

        double roll = random.NextDouble() * _looks.Sum(look => look.Weight);
        int index = 0;
        while (index < _looks.Length - 1 && (roll -= _looks[index].Weight) >= 0) index++;

        Look chosen = _looks[index];
        _projector.material = chosen.Material;
        _projector.size = new Vector3(chosen.Size.x, chosen.Size.y, _projector.size.z);
        var place = new Vector3(Pick(random, chosen.Place.x, chosen.Place.width), Pick(random, chosen.Place.y, chosen.Place.height));
        _projector.transform.position = position + transform.rotation * place;
    }

    private float Pick(System.Random random, float from, float range) => from + _step * random.Next(Mathf.RoundToInt(range / _step) + 1);

    // Neighbouring tiles must get unrelated numbers, System.Random alone gives a visible pattern.
    private static int Mix(int seed, float coordinate)
    {
        unchecked
        {
            uint hash = (uint)(seed * 31 + Mathf.RoundToInt(coordinate * 10f));
            hash = (hash ^ hash >> 16) * 0x7feb352d;
            hash = (hash ^ hash >> 15) * 0x846ca68b;
            return (int)(hash ^ hash >> 16);
        }
    }
}
