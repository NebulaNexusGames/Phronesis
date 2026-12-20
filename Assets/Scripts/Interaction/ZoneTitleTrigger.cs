using UnityEngine;

/// <summary>
/// A zone volume. While a player character is inside, the zone name and its
/// region are shown at the top of the screen with a smooth fade (see
/// <see cref="ZoneTitleUI"/>).
///
/// Put this component on any GameObject with a Collider; the collider is forced
/// to be a trigger. Occupancy is sampled from the party itself instead of
/// trigger enter/exit events: split/merge deactivates one body and activates
/// another, so exit events are unreliable and a stale banner could stay on
/// screen forever. A whole-district zone can contain hundreds of colliders, so
/// no physics overlap buffer is used either — only the three player bodies are
/// tested against the zone bounds.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Collider))]
public sealed class ZoneTitleTrigger : MonoBehaviour
{
    [Header("Текст")]
    [Tooltip("Название зоны — крупная строка вверху экрана.")]
    [SerializeField] private string zoneName = "Новая зона";
    [Tooltip("Необязательный перевод названия зоны для английского языка.")]
    [SerializeField] private string zoneNameEnglish = "";
    [Tooltip("Общее название региона — строка под названием зоны. Можно оставить пустой.")]
    [SerializeField] private string regionName = "";
    [Tooltip("Необязательный перевод названия региона для английского языка.")]
    [SerializeField] private string regionNameEnglish = "";

    [Header("Появление")]
    [Tooltip("Длительность плавного появления в секундах.")]
    [SerializeField, Min(0.05f)] private float fadeInDuration = 0.8f;
    [Tooltip("Длительность плавного исчезновения в секундах.")]
    [SerializeField, Min(0.05f)] private float fadeOutDuration = 0.6f;
    [Tooltip("Сколько секунд держать заголовок. 0 = держать, пока игрок находится в зоне.")]
    [SerializeField, Min(0f)] private float holdDuration = 4f;

    [Header("Триггер")]
    [Tooltip("Тег объекта игрока. Пустое значение = принимать любой CharacterBody.")]
    [SerializeField] private string playerTag = "Player";

    private const float CheckInterval = 0.1f;

    private bool inside;
    private float nextCheck;

    public string ZoneName => zoneName;
    public string ZoneNameEnglish => zoneNameEnglish;
    public string RegionName => regionName;
    public string RegionNameEnglish => regionNameEnglish;
    public float FadeInDuration => fadeInDuration;
    public float FadeOutDuration => fadeOutDuration;
    public float HoldDuration => holdDuration;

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

    private void OnDisable()
    {
        inside = false;
        ZoneTitleUI.Exit(this);
    }

    private void OnDestroy()
    {
        ZoneTitleUI.Exit(this);
    }

    private void Update()
    {
        if (Time.time < nextCheck) return;
        nextCheck = Time.time + CheckInterval;

        bool occupied = IsPlayerInside();
        if (occupied == inside) return;

        inside = occupied;
        if (inside) ZoneTitleUI.Enter(this);
        else ZoneTitleUI.Exit(this);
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
        Gizmos.color = new Color(0.55f, 0.80f, 1f, 0.55f);
        Gizmos.DrawWireCube(bounds.center, bounds.size);
    }
}
