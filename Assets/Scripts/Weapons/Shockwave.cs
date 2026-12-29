using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Sword shockwave. It travels in the direction of the swing, damages what it
/// overlaps, and is stopped only by solid scenery. The player's sword waves are
/// harmless to the player and cannot be parried by the player shield; Mecha Love
/// can still parry them as melee attacks. The boss's sword waves are hostile and
/// parryable, so the same visual is reused for both.
/// </summary>
[DisallowMultipleComponent]
public class Shockwave : ParryableProjectile
{
    [SerializeField] private float speed = 9f;
    [SerializeField] private float lifetime = 1.8f;
    [Tooltip("Horizontal half-width of the damage hitbox.")]
    [SerializeField, Min(0.1f)] private float radius = 0.4f;
    [Tooltip("Vertical half-height of the damage hitbox; kept taller so low, small enemies can be hit.")]
    [SerializeField, Min(0.1f)] private float verticalRadius = 1.6f;

    private GameObject owner;
    private Vector3 direction;
    private int damage = 1;
    private float age;
    private float startDelay;
    private bool travelling;
    private float planeZ;
    private ShockwaveVisual visual;
    private Collider[] overlapBuffer;
    private readonly HashSet<GameObject> damaged = new HashSet<GameObject>();
    private readonly List<MonoBehaviour> behaviours = new List<MonoBehaviour>(16);

    // Hostile waves hurt the player and can be parried back at their owner.
    private bool hostileToPlayer;
    private bool parryPending;
    private bool contactConsumed;

    public void Initialize(GameObject ownerObject, Vector3 travelDirection, int hitDamage,
        float delayBeforeTravel = 0f, bool hostile = false, ParryType parry = ParryType.NoParry)
    {
        owner = ownerObject;
        direction = travelDirection;
        direction.z = 0f;
        if (direction.sqrMagnitude < 0.001f) direction = Vector3.right;
        direction.Normalize();
        damage = Mathf.Max(1, hitDamage);
        age = 0f;
        startDelay = Mathf.Max(0f, delayBeforeTravel);
        travelling = startDelay <= 0f;
        hostileToPlayer = hostile;
        parryPending = false;
        contactConsumed = false;
        parryType = parry;
        damaged.Clear();
        planeZ = transform.position.z;

        // The authored prefab is a square cyan quad. Remove its mesh at runtime and
        // hide the renderer, then use the CC0 slash sprite instead. Clearing the mesh
        // guarantees the blue square can never come back, even if a camera-culling
        // component tries to re-enable the renderer.
        MeshRenderer[] meshes = GetComponentsInChildren<MeshRenderer>(true);
        MeshFilter[] filters = GetComponentsInChildren<MeshFilter>(true);
        for (int i = 0; i < filters.Length; i++) filters[i].sharedMesh = null;
        for (int i = 0; i < meshes.Length; i++)
            meshes[i].enabled = false;

        visual = GetComponentInChildren<ShockwaveVisual>(true);
        if (visual == null)
        {
            GameObject visualObject = new GameObject("SlashVisual");
            visualObject.transform.SetParent(transform, false);
            visualObject.AddComponent<SpriteRenderer>();
            visual = visualObject.AddComponent<ShockwaveVisual>();
        }
        visual.Initialize(direction, Color.white, startDelay);

        // Keep the thrower even for a NoParry player wave. The player shield
        // still rejects NoParry, but Mecha Love needs the source to recognise
        // his own wave and to counter a player's melee wave correctly.
        Vector3 memorized = transform.position + direction * 6f;
        BeginParry(ownerObject != null ? ownerObject.transform : null, memorized);
    }

    private void Update()
    {
        // While the player's parry freeze is running, wait for ApplyParry to
        // reverse the wave instead of touching the player again or ticking its
        // perfect-window timer.
        if (parryPending || GameplaySuspended) return;

        float dt = Time.deltaTime;
        TickParry(dt);

        if (!travelling)
        {
            startDelay -= dt;
            if (startDelay > 0f) return;
            travelling = true;
            age = 0f;
            if (visual != null) visual.BeginTravel();
            // A crisp swing whoosh marks the moment the wave starts travelling.
            // The old swelling "Shockwave" clip sounded like a slow boom instead.
            GameplayFx.Play("HammerSwing", 0.6f);
        }

        age += dt;

        if (IsParried)
        {
            // The boss can move during the parry recovery. Keep the reflected
            // wave homing to its actual source instead of using a stale vector.
            Vector3 home = DirectionToSource(-direction);
            home.z = 0f;
            if (home.sqrMagnitude > 0.0001f)
                direction = Vector3.Lerp(direction, home, dt * 8f).normalized;
            direction.z = 0f;
        }

        Vector3 pos = transform.position + direction * speed * dt;
        pos.z = planeZ;
        transform.position = pos;

        // A consumed overlap list is frame-local. In particular, a reflected
        // wave must be able to process its source on a later frame.
        if (GameplaySuspended) return;
        contactConsumed = false;
        int hitCount = DamageQueryFilter.OverlapSideView(pos,
            new Vector3(radius, verticalRadius, 0f), ref overlapBuffer);
        for (int i = 0; i < hitCount; i++)
        {
            if (contactConsumed) return;
            Collider hit = overlapBuffer[i];
            if (DamageQueryFilter.IsIgnored(hit)) continue;
            if (owner != null && (hit.gameObject == owner || hit.transform.IsChildOf(owner.transform))) continue;

            // A player's sword wave is a melee attack too. Love catches it
            // before BossHealth can take damage; the counter is exactly one HP.
            if (!IsParried && !hostileToPlayer)
            {
                BossController incomingBoss = hit.GetComponentInParent<BossController>();
                if (incomingBoss != null && incomingBoss.transform != Source)
                {
                    // A player sword wave is a melee attack too. Love parries it
                    // before BossHealth can take ordinary weapon damage; if he is
                    // unable to parry right now, the wave is still consumed.
                    incomingBoss.TryParryMelee();
                    contactConsumed = true;
                    ReleaseVisual();
                    Destroy(gameObject);
                    return;
                }
            }

            DamageQueryFilter.GetBehaviours(hit, behaviours);

            // A reflected wave damages its original thrower only on contact.
            if (IsParried)
            {
                if (IsSourceCollider(hit))
                {
                    contactConsumed = true;
                    BossController sourceBoss = !ParriedByBoss
                        ? hit.GetComponentInParent<BossController>()
                        : null;
                    if (sourceBoss != null && sourceBoss.transform == Source)
                        sourceBoss.OnReflectedProjectileHit(this);
                    else
                        ApplyDamage(behaviours);
                    ReleaseVisual();
                    Destroy(gameObject);
                    return;
                }

                if (ParriedByBoss && hit.GetComponentInParent<BossController>() != null) continue;
                if (IsPlayer(behaviours)) continue;
                if (IsMob(behaviours))
                {
                    contactConsumed = true;
                    if (damaged.Add(hit.gameObject)) ApplyDamage(behaviours);
                    ReleaseVisual();
                    Destroy(gameObject);
                    return;
                }
                if (hit.isTrigger) continue;
                ReleaseVisual();
                Destroy(gameObject);
                return;
            }

            // Boss waves are the hostile variant: they only hurt the player.
            if (hostileToPlayer)
            {
                PlayerHealth player = FindPlayer(behaviours);
                if (player != null)
                {
                    Vector3 source = owner != null ? owner.transform.position : transform.position - direction;

                    // A fresh shield press within reach parries the wave instead
                    // of taking the hit. The freeze happens now; ApplyParry sends
                    // the wave back once the parry animation finishes.
                    if (PlayerShield.Instance != null &&
                        PlayerShield.Instance.TryParry(this, transform.position, source))
                    {
                        parryPending = true;
                        return;
                    }

                    if (PlayerShield.Instance != null && PlayerShield.Instance.BlocksFrontal(source))
                    {
                        ReleaseVisual();
                        Destroy(gameObject);
                        return;
                    }

                    if (damaged.Add(hit.gameObject)) player.TakeDamage(damage, source);
                    continue;
                }
            }

            if (IsPlayer(behaviours)) continue;

            if (IsMob(behaviours))
            {
                if (damaged.Add(hit.gameObject)) ApplyDamage(behaviours);
                // Enemies never stop the wave.
                continue;
            }

            // Interaction/vision/dialogue zones are triggers. A projectile must
            // fly straight through them instead of bursting on an empty volume.
            if (hit.isTrigger) continue;

            ReleaseVisual();
            Destroy(gameObject);
            return;
        }

        if (age >= lifetime)
        {
            ReleaseVisual();
            Destroy(gameObject);
        }
    }

    private void ReleaseVisual()
    {
        if (visual == null) return;
        visual.Release();
        visual = null;
    }

    private void ApplyDamage(List<MonoBehaviour> behaviours)
    {
        for (int i = 0; i < behaviours.Count; i++)
        {
            if (behaviours[i] is MobHealth mob)
            {
                mob.TakeDamage(damage);
                return;
            }
        }
        for (int i = 0; i < behaviours.Count; i++)
        {
            if (behaviours[i] is IDamageable damageable)
            {
                damageable.TakeDamage(damage, direction);
                return;
            }
        }
        for (int i = 0; i < behaviours.Count; i++)
        {
            if (behaviours[i] is PlayerHealth player)
            {
                Vector3 source = owner != null ? owner.transform.position : transform.position - direction;
                player.TakeDamage(damage, source);
                return;
            }
        }
    }

    private bool IsSourceCollider(Collider other)
    {
        Transform shooter = Source;
        if (shooter == null || other == null) return false;
        return other.gameObject == shooter.gameObject || other.transform.IsChildOf(shooter) ||
               shooter.IsChildOf(other.transform);
    }

    private static bool IsMob(List<MonoBehaviour> behaviours)
    {
        for (int i = 0; i < behaviours.Count; i++)
            if (behaviours[i] is MobHealth || behaviours[i] is IDamageable) return true;
        return false;
    }

    private static PlayerHealth FindPlayer(List<MonoBehaviour> behaviours)
    {
        for (int i = 0; i < behaviours.Count; i++)
            if (behaviours[i] is PlayerHealth player) return player;
        return null;
    }

    /// <summary>
    /// A parried boss wave belongs to the player now: it reverses and flies back
    /// to the boss. Boss damage/stun is applied only by the contact callback.
    /// </summary>
    protected override void OnParryCancelled()
    {
        parryPending = false;
        contactConsumed = false;
    }

    protected override void OnParry(bool perfect)
    {
        parryPending = false;
        contactConsumed = false;
        age = 0f;
        hostileToPlayer = false;
        owner = null;
        direction = DirectionToSource(-direction);
        direction.z = 0f;
        damaged.Clear();
    }

    private static bool IsPlayer(List<MonoBehaviour> behaviours)
    {
        for (int i = 0; i < behaviours.Count; i++)
            if (behaviours[i] is BossHealth) return false;
        for (int i = 0; i < behaviours.Count; i++)
            if (behaviours[i] is PlayerHealth || behaviours[i] is CharacterBody) return true;
        return false;
    }
}
