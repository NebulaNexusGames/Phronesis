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

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");

    private float age;
    private float nextTick;
    private float planeZ;
    private Vector3 driftVelocity;
    private Vector3 initialScale;
    private MeshRenderer[] cloudRenderers;
    private Material[] cloudMaterials;
    private Color[] baseColors;
    private bool[] hasBaseColor;
    private bool[] hasColor;
    private float appliedAlpha = -1f;
    private Collider[] overlapBuffer;
    private AudioSource ambientSource;
    private static bool GameplaySuspended =>
        ReplayManager.IsPlaying || EntityAnimationGroup.IsFrozen ||
        GameFlow.Paused || GameFlow.PhotoModePaused || PlayerShield.WorldFrozen ||
        Time.timeScale <= 0f;
    private readonly HashSet<GameObject> damagedThisTick = new HashSet<GameObject>();
    private readonly List<MonoBehaviour> behaviours = new List<MonoBehaviour>(16);

    private void Awake()
    {
        ReplayManager.RegisterCommandReplayActor(transform);
        nextTick = tickInterval;
        planeZ = transform.position.z;
        initialScale = transform.localScale;

        // Runtime-only material instances: the prefab and its shared materials stay untouched.
        cloudRenderers = GetComponentsInChildren<MeshRenderer>(true);
        cloudMaterials = new Material[cloudRenderers.Length];
        baseColors = new Color[cloudRenderers.Length];
        hasBaseColor = new bool[cloudRenderers.Length];
        hasColor = new bool[cloudRenderers.Length];
        for (int i = 0; i < cloudRenderers.Length; i++)
        {
            Material material = cloudRenderers[i].material;
            cloudMaterials[i] = material;
            bool baseFlag = material.HasProperty(BaseColorId);
            bool colorFlag = material.HasProperty(ColorId);
            hasBaseColor[i] = baseFlag;
            hasColor[i] = colorFlag;
            Color color = baseFlag ? material.GetColor(BaseColorId)
                : (colorFlag ? material.GetColor(ColorId) : material.color);
            color.a *= opacityScale;
            baseColors[i] = color;
            SetMaterialColor(i, color);
        }

        Vector2 direction = Random.insideUnitCircle;
        if (direction.sqrMagnitude < 0.001f) direction = Vector2.up;
        driftVelocity = new Vector3(direction.x, Mathf.Abs(direction.y) * 0.6f + upwardDrift, 0f).normalized;
        driftVelocity *= Random.Range(driftSpeed * 0.65f, driftSpeed * 1.15f);

        if (playAmbientSound)
        {
            ambientSource = GameplayFx.AttachLoop(gameObject, "AcidCloud", 0.25f);
            if (ambientSource != null) GameAudio.SetSourcePitch(ambientSource, Random.Range(0.85f, 1.1f));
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
                if (ambientSource != null) GameAudio.SetSourcePitch(ambientSource, Random.Range(0.85f, 1.1f));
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
        // Clouds are gameplay actors too: a zero clock alone does not stop
        // Unity from calling Update or physics callbacks during a menu/replay.
        if (GameplaySuspended) return;
        float dt = Time.deltaTime;
        age += dt;

        float fade = Mathf.Clamp01(age / Mathf.Max(0.01f, lifetime));

        Vector3 position = transform.position;
        position += driftVelocity * Mathf.Lerp(1.25f, 0.7f, fade) * dt;
        position.z = planeZ;
        transform.position = position;
        transform.localScale = initialScale * (1f + expansion * fade);

        float alpha = Mathf.Pow(1f - fade, 1.6f);
        if (alpha != appliedAlpha)
        {
            appliedAlpha = alpha;
            for (int i = 0; i < cloudRenderers.Length; i++)
            {
                Color color = baseColors[i];
                color.a *= alpha;
                SetMaterialColor(i, color);
            }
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
        if (GameplaySuspended) return;
        damagedThisTick.Clear();
        int hitCount = DamageQueryFilter.OverlapSideView(transform.position, radius, ref overlapBuffer);
        for (int i = 0; i < hitCount; i++)
        {
            Collider hit = overlapBuffer[i];
            if (hit == null || DamageQueryFilter.IsIgnored(hit) || damagedThisTick.Contains(hit.gameObject)) continue;

            DamageQueryFilter.GetBehaviours(hit, behaviours);

            // Poison-immune actors (the boss) ignore the cloud completely: no tick
            // is spent on them, so the cloud can sit on its own thrower harmlessly.
            bool poisonImmune = false;
            for (int j = 0; j < behaviours.Count; j++)
            {
                if (behaviours[j] is IPoisonImmune)
                {
                    poisonImmune = true;
                    break;
                }
            }
            if (poisonImmune) continue;

            bool dealt = false;

            for (int j = 0; j < behaviours.Count && !dealt; j++)
            {
                if (behaviours[j] is MobHealth mob)
                {
                    mob.TakeDamage(damagePerTick);
                    dealt = true;
                }
            }
            for (int j = 0; j < behaviours.Count && !dealt; j++)
            {
                if (behaviours[j] is IDamageable damageable)
                {
                    damageable.TakeDamage(damagePerTick, Vector3.up);
                    dealt = true;
                }
            }
            for (int j = 0; j < behaviours.Count && !dealt; j++)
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

    private void SetMaterialColor(int index, Color color)
    {
        Material material = cloudMaterials[index];
        if (material == null) return;
        if (hasBaseColor[index]) material.SetColor(BaseColorId, color);
        if (hasColor[index]) material.SetColor(ColorId, color);
    }
}
