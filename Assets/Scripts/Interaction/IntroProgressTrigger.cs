using UnityEngine;

/// <summary>
/// Marks the end of the intro for the main menu progress. Put this on a trigger
/// volume just outside the starting stasis pool: the first time a party body
/// walks into it, <see cref="SaveSystem.MarkIntroCompleted"/> writes the flag
/// into the active save, and the main menu permanently switches to the chapter
/// background.
///
/// Occupancy is sampled from the three party bodies instead of trigger enter
/// events: split/merge deactivates one body and activates another, so a body
/// can appear inside the volume without ever raising OnTriggerEnter.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Collider))]
public sealed class IntroProgressTrigger : MonoBehaviour
{
    [Header("Триггер")]
    [Tooltip("Тег объекта игрока. Пустое значение = принимать любой CharacterBody.")]
    [SerializeField] private string playerTag = "Player";
    [Tooltip("Как часто проверять, находится ли игрок внутри объёма.")]
    [SerializeField, Min(0.02f)] private float checkInterval = 0.1f;

    private float nextCheck;
    private bool reported;

    private void Reset()
    {
        Collider trigger = GetComponent<Collider>();
        if (trigger != null) trigger.isTrigger = true;
    }

    private void Awake()
    {
        Collider trigger = GetComponent<Collider>();
        if (trigger != null) trigger.isTrigger = true;
    }

    private void Update()
    {
        if (reported) return;
        if (Time.time < nextCheck) return;
        nextCheck = Time.time + checkInterval;

        if (!IsPlayerInside()) return;

        // Stay enabled if there is no active save yet (for example when the
        // scene was started directly in the editor); the flag is written as
        // soon as a playthrough exists.
        if (SaveSystem.MarkIntroCompleted()) reported = true;
    }

    private bool IsPlayerInside()
    {
        Collider volume = GetComponent<Collider>();
        if (volume == null || !volume.enabled) return false;

        Bounds area = volume.bounds;

        MergeController merge = MergeController.Instance;
        if (merge == null) return false;

        return IsInside(area, merge.Love) || IsInside(area, merge.Blu) || IsInside(area, merge.Rose);
    }

    private bool IsInside(Bounds area, CharacterBody body)
    {
        if (body == null || !body.gameObject.activeInHierarchy) return false;
        if (!MatchesTag(body)) return false;

        Collider collider = body.ActiveCollider;
        if (collider != null && collider.enabled) return area.Intersects(collider.bounds);

        return area.Contains(body.Position);
    }

    private bool MatchesTag(CharacterBody body)
    {
        if (string.IsNullOrEmpty(playerTag)) return true;
        return body.gameObject.CompareTag(playerTag) || body.transform.root.CompareTag(playerTag);
    }

    private void OnDrawGizmosSelected()
    {
        Collider volume = GetComponent<Collider>();
        if (volume == null) return;

        Bounds bounds = volume.bounds;
        Gizmos.color = new Color(1f, 0.55f, 0.82f, 0.6f);
        Gizmos.DrawWireCube(bounds.center, bounds.size);
    }
}
