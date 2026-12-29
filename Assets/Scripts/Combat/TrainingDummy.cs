using UnityEngine;

/// <summary>
/// Immortal practice target configured entirely in the Unity Editor.
/// It only reacts to real IDamageable hits (weapon overlap/projectile), never to attacks that miss.
/// Its mode is a serialized editor setting; nothing switches it during play.
/// </summary>
[DisallowMultipleComponent]
public class TrainingDummy : MonoBehaviour, IDamageable
{
    [Header("Wobble")]
    [SerializeField] private Transform visualRoot;
    [SerializeField] private float wobbleDuration = 0.45f;
    [SerializeField] private float wobbleFrequency = 28f;
    [SerializeField] private float wobbleDegreesPerDamage = 9f;
    [SerializeField] private float maxWobbleDegrees = 45f;
    [SerializeField] private float wobbleDecay = 3f;
    [SerializeField] private Vector3 wobbleAxis = Vector3.forward;
    [SerializeField] private bool wobbleAroundWorldAxis = true;

    [Header("Damage feedback")]
    [SerializeField] private AudioClip damageSfx;
    [SerializeField, Range(0f, 1f)] private float damageSfxVolume = 0.8f;

    [Header("Editor mode (fixed at runtime)")]
    [SerializeField] private bool redDummy;

    [Header("Red dummy retaliation")]
    [SerializeField] private GameObject projectilePrefab;
    [SerializeField] private Transform muzzle;
    [SerializeField] private float projectileSpeed = 9f;
    [SerializeField] private Vector3 muzzleOffset = new Vector3(0f, 1.8f, 0.6f);

    private Quaternion baseRotation;
    private Quaternion restRotation;
    private float wobbleTimeLeft;
    private float wobbleStrength;
    private float wobblePhase;
    private Transform player;
    private int facingSign;
    private AudioSource hitAudioSource;

    private void Awake()
    {
        if (visualRoot == null) visualRoot = transform;
        baseRotation = visualRoot.localRotation;
        restRotation = baseRotation;
        if (redDummy) FindPlayer();
        else EnsureHitAudioSource();
    }

    /// <summary>
    /// Ordinary dummies play their hit through a dedicated 2D source. PlayClipAtPoint
    /// is positional and can be inaudible at the normal dummy's place in the scene.
    /// The red dummy keeps its existing behaviour.
    /// </summary>
    private void EnsureHitAudioSource()
    {
        if (damageSfx == null) return;

        hitAudioSource = GetComponent<AudioSource>();
        if (hitAudioSource == null) hitAudioSource = gameObject.AddComponent<AudioSource>();
        hitAudioSource.playOnAwake = false;
        hitAudioSource.loop = false;
        hitAudioSource.spatialBlend = 0f;
    }

    private void PlayDamageSfx()
    {
        if (damageSfx == null) return;

        if (redDummy || hitAudioSource == null)
            AudioSource.PlayClipAtPoint(damageSfx, transform.position, damageSfxVolume);
        else
            hitAudioSource.PlayOneShot(damageSfx, damageSfxVolume);
    }

    private void Update()
    {
        if (EntityAnimationGroup.IsFrozen) return;
        if (redDummy) FacePlayer();
        UpdateWobble();
    }

    private void UpdateWobble()
    {
        if (wobbleTimeLeft <= 0f) return;

        wobbleTimeLeft -= Time.deltaTime;
        float t = Mathf.Clamp01(wobbleTimeLeft / Mathf.Max(0.01f, wobbleDuration));
        float envelope = Mathf.Pow(t, Mathf.Max(0.1f, wobbleDecay));
        float angle = Mathf.Sin(Time.time * wobbleFrequency + wobblePhase) * wobbleStrength * envelope;

        Vector3 axis = wobbleAxis.normalized;
        if (wobbleAroundWorldAxis && visualRoot.parent != null)
            axis = (Quaternion.Inverse(visualRoot.parent.rotation) * axis).normalized;
        visualRoot.localRotation = restRotation * Quaternion.AngleAxis(angle, axis);

        if (wobbleTimeLeft <= 0f)
        {
            visualRoot.localRotation = restRotation;
            wobbleStrength = 0f;
        }
    }

    private void FindPlayer()
    {
        if (player != null) return;
        CharacterBody body = FindAnyObjectByType<CharacterBody>();
        if (body != null) player = body.transform;
        else
        {
            PlayerHealth health = FindAnyObjectByType<PlayerHealth>();
            if (health != null) player = health.transform;
        }
    }

    /// <summary>The red dummy keeps its front pointed at Love in the side-view plane.</summary>
    private void FacePlayer()
    {
        FindPlayer();
        if (player == null || visualRoot == null) return;

        float dx = player.position.x - transform.position.x;
        int sign = dx >= 0f ? 1 : -1;
        if (sign == facingSign) return;

        facingSign = sign;
        // The authored front of this dummy points along local -X. A 180 degree yaw
        // flips it to +X, so the front follows the player along the side-view X axis.
        // Yawing 90 degrees instead turned the front toward the camera.
        restRotation = baseRotation * Quaternion.Euler(0f, sign > 0 ? 180f : 0f, 0f);
        if (wobbleTimeLeft <= 0f) visualRoot.localRotation = restRotation;
    }

    private void ShootAtPlayer()
    {
        FindPlayer();
        if (!redDummy || player == null || projectilePrefab == null) return;

        Vector3 direction = player.position - (transform.position + muzzleOffset);
        direction.z = 0f;
        if (direction.sqrMagnitude < 0.0001f) return;
        direction.Normalize();

        Vector3 spawnPoint = muzzle != null ? muzzle.position : transform.position + muzzleOffset;
        // The player body sits slightly behind the side-view plane; spawn and fly
        // the retaliation shot on the same Z so its collider can actually overlap.
        spawnPoint.z = player.position.z;

        GameObject shot = Instantiate(projectilePrefab, spawnPoint, Quaternion.LookRotation(direction, Vector3.up));
        shot.transform.position = spawnPoint;

        Collider shotCollider = shot.GetComponent<Collider>();
        if (shotCollider == null) shotCollider = shot.AddComponent<BoxCollider>();
        shotCollider.isTrigger = true;

        DummyProjectile projectile = shot.GetComponent<DummyProjectile>();
        if (projectile == null) projectile = shot.AddComponent<DummyProjectile>();
        // Each new red-dummy shot independently picks NoParry, Parry or PerfectParry.
        projectile.RandomizeParryType();
        projectile.Initialize(direction * projectileSpeed, gameObject, player.position.z,
            projectile.parryType, player.position);
    }

    public void TakeDamage(int amount) => TakeDamage(amount, Vector3.zero);

    public void TakeDamage(int amount, Vector3 hitDirection)
    {
        if (amount <= 0) return;

        int shown = Mathf.Max(1, amount);
        DamageNumber.Spawn(shown, transform.position + Vector3.up * 1.2f,
            new Color(1f, 0.95f, 0.45f, 1f));
        // Visual only. The ordinary dummy stays silent; the red dummy keeps its
        // own assigned damage clip through PlayDamageSfx().
        GameplayFx.SpawnHit(transform.position + Vector3.up * 0.9f, 0.9f);

        PlayDamageSfx();

        wobbleStrength = Mathf.Min(maxWobbleDegrees, wobbleStrength + Mathf.Abs(amount) * wobbleDegreesPerDamage);
        wobbleDuration = Mathf.Max(0.05f, wobbleDuration);
        wobbleTimeLeft = wobbleDuration;
        wobblePhase = Random.Range(0f, Mathf.PI * 2f);

        if (redDummy) ShootAtPlayer();
    }
}
