using UnityEngine;

/// <summary>What kind of enemy this is (docs-roomhorror/specs/enemies.md). RoundContents holds the list of the kinds, the seed of the round chooses from it.</summary>
[AddComponentMenu("Room Horror/Enemies/Enemy Kind")]
public sealed class EnemyKind : MonoBehaviour
{
    [SerializeField, Tooltip("In Russian, the key for Loc")] private string _title;
    [SerializeField, Tooltip("What it is dangerous with, in Russian")] private string _habit;
    [SerializeField, Min(0), Tooltip("Shorter rounds do not have it")] private int _fromDistance;
    [SerializeField, Min(0), Tooltip("How often it comes among the others")] private int _weight;

    public string Title => _title;
    public string Habit => _habit;
    public int FromDistance => _fromDistance;
    public int Weight => _weight;
}
