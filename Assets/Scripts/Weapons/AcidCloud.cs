using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// One poison cloud from the acid throw. Deals one damage per second to mobs and
/// to the player, including Love, then scatters and fades out completely. The
/// cloud never settles: every cloud drifts outward/upward from the break point.
/// Poison-immune targets (the boss) are skipped, so his own acid cannot hurt him.
/// </summary>
[DisallowMultipleComponent]
public class AcidCloud : MonoBehaviour
{
    // Hazards inherit the three authored parry modes but are always NoParry.
    public ParryType parryType = ParryType.NoParry;

    [SerializeField] private float lifetime = 5f;
    [SerializeField] private float tickInterval = 1f;
    [SerializeField] private float radius = 1.1f;
    [SerializeField] private int damagePerTick = 1;

    [Header("Рассеивание облака")]
    [SerializeField] private float driftSpeed = 0.75f;
    [SerializeField] private float upwardDrift = 0.28f;
    [SerializeField] private float expansion = 0.35f;
    [SerializeField] [Range(0.2f, 1f)] private float opacityScale = 1f;
    [SerializeField] private bool playAmbientSound;

    private float age;
    private float nextTick;
    private float planeZ;
    private Vector3 driftVelocity;
    private Vector3 initialScale;
    private MeshRenderer[] cloudRenderers;
    private Color[] baseColors;
    private AudioSource ambientSource;
    private readonly HashSet<GameObject> damagedThisTick = new HashSet<GameObject>();

    private void Awake()
    {
        ReplayManager.RegisterCommandReplayActor(transform);
        nextTick = tickInterval;
        planeZ = transform.position.z;
        initialScale = transform.localScale;

        // Runtime-only material instances: the prefab and its shared materials stay untouched.
        cloudRenderers = GetComponentsInChildren<MeshRenderer>(true);
        baseColors = new Color[cloudRenderers.Length];
        for (int i = 0; i < cloudRenderers.Length; i++)
        {
            Material material = cloudRenderers[i].material;
            Color color = MaterialColor(material);
            color.a *= opacityScale;
            baseColors[i] = color;
            SetMaterialColor(material, color);
        }

        Vector2 direction = Random.insideUnitCircle;
        if (direction.sqrMagnitude < 0.001f) direction = Vector2.up;
        driftVelocity = new Vector3(direction.x, Mathf.Abs(direction.y) * 0.6f + upwardDrift, 0f).normalized;
        driftVelocity *= Random.Range(driftSpeed * 0.65f, driftSpeed * 1.15f);

        if (playAmbientSound)
        {
            ambientSource = GameplayFx.AttachLoop(gameObject, "AcidCloud", 0.25f);
            if (ambientSource != null) ambientSource.pitch = Random.Range(0.85f, 1.1f);
        }
    }

    /// <summary>Only one cloud per throw plays the poison sound.</summary>
    public void SetAmbientSound(bool enabled)
    {
        playAmbientSound = enabled;

        // Instantiate has already called Awake, so a late enable must start the
        // world-space poison loop here instead of waiting for a second Awake.
        if (enabled)
        {
            if (ambientSource == null)
            {
                ambientSource = GameplayFx.AttachLoop(gameObject, "AcidCloud", 0.25f);
                if (ambientSource != null) ambientSource.pitch = Random.Range(0.85f, 1.1f);
            }
            else if (!ambientSource.isPlaying)
            {
                ambientSource.Play();
            }
        }
        else if (ambientSource != null)
        {
            ambientSource.Stop();
        }
    }

    private void Update()
    {
        float dt = Time.deltaTime;
        age += dt;

        float fade = Mathf.Clamp01(age / Mathf.Max(0.01f, lifetime));

        Vector3 position = transform.position;
        position += driftVelocity * Mathf.Lerp(1.25f, 0.7f, fade) * dt;
        position.z = planeZ;
        transform.position = position;
        transform.localScale = initialScale * (1f + expansion * fade);

        float alpha = Mathf.Pow(1f - fade, 1.6f);
        for (int i = 0; i < cloudRenderers.Length; i++)
        {
            Color color = baseColors[i];
            color.a *= alpha;
            SetMaterialColor(cloudRenderers[i].material, color);
        }

        if (Time.time >= nextTick)
        {
            nextTick = Time.time + Mathf.Max(0.1f, tickInterval);
            DamageOverlaps();
        }
        if (age >= lifetime) Destroy(gameObject);
    }

    private void OnDestroy()
    {
        if (ambientSource != null) ambientSource.Stop();
    }

    private void DamageOverlaps()
    {
        damagedThisTick.Clear();
        Collider[] hits = DamageQueryFilter.OverlapSideView(transform.position, radius);
        for (int i = 0; i < hits.Length; i++)
        {
            Collider hit = hits[i];
            if (DamageQueryFilter.IsIgnored(hit) || damagedThisTick.Contains(hit.gameObject)) continue;

            MonoBehaviour[] behaviours = hit.GetComponentsInParent<MonoBehaviour>();

            // Poison-immune actors (the boss) ignore the cloud completely: no tick
            // is spent on them, so the cloud can sit on its own thrower harmlessly.
            bool poisonImmune = false;
            for (int j = 0; j < behaviours.Length; j++)
            {
                if (behaviours[j] is IPoisonImmune)
                {
                    poisonImmune = true;
                    break;
                }
            }
            if (poisonImmune) continue;

            bool dealt = false;

            for (int j = 0; j < behaviours.Length && !dealt; j++)
            {
                if (behaviours[j] is MobHealth mob)
                {
                    mob.TakeDamage(damagePerTick);
                    dealt = true;
                }
            }
            for (int j = 0; j < behaviours.Length && !dealt; j++)
            {
                if (behaviours[j] is IDamageable damageable)
                {
                    damageable.TakeDamage(damagePerTick, Vector3.up);
                    dealt = true;
                }
            }
            for (int j = 0; j < behaviours.Length && !dealt; j++)
            {
                if (behaviours[j] is PlayerHealth player)
                {
                    player.TakeDamage(damagePerTick, transform.position);
                    dealt = true;
                }
            }

            if (dealt) damagedThisTick.Add(hit.gameObject);
        }
    }

    private static Color MaterialColor(Material material)
    {
        if (material.HasProperty("_BaseColor")) return material.GetColor("_BaseColor");
        if (material.HasProperty("_Color")) return material.GetColor("_Color");
        return material.color;
    }

    private static void SetMaterialColor(Material material, Color color)
    {
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
        if (material.HasProperty("_Color")) material.SetColor("_Color", color);
    }
}
