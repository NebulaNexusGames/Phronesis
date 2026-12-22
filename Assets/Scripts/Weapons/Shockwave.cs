using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Sword shockwave. It travels in the direction of the swing, damages what it
/// overlaps, and is stopped only by solid scenery. The player's sword waves are
/// harmless to the player and cannot be parried; the boss's sword waves are
/// hostile and parryable, so the same visual is reused for both.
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
    private readonly HashSet<GameObject> damaged = new HashSet<GameObject>();

    // Hostile waves hurt the player and can be parried back at their owner.
    private bool hostileToPlayer;
    private bool parryPending;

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

        if (parryType != ParryType.NoParry)
        {
            Vector3 memorized = transform.position + direction * 6f;
            BeginParry(ownerObject != null ? ownerObject.transform : null, memorized);
        }
    }

    private void Update()
    {
        float dt = Time.deltaTime;
        TickParry(dt);

        // While the player's parry freeze is running, wait for ApplyParry to
        // reverse the wave instead of touching the player again.
        if (parryPending) return;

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

        Vector3 pos = transform.position + direction * speed * dt;
        pos.z = planeZ;
        transform.position = pos;

        Collider[] hits = DamageQueryFilter.OverlapSideView(pos,
            new Vector3(radius, verticalRadius, 0f));
        for (int i = 0; i < hits.Length; i++)
        {
            Collider hit = hits[i];
            if (DamageQueryFilter.IsIgnored(hit)) continue;
            if (owner != null && (hit.gameObject == owner || hit.transform.IsChildOf(owner.transform))) continue;

            // The player parried this wave: it now flies back at its owner and
            // bursts on the first damageable it meets there.
            if (IsParried)
            {
                if (IsPlayer(hit)) continue;
                if (IsMob(hit))
                {
                    if (damaged.Add(hit.gameObject)) ApplyDamage(hit);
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
                PlayerHealth player = FindPlayer(hit);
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

            if (IsPlayer(hit)) continue;

            if (IsMob(hit))
            {
                if (damaged.Add(hit.gameObject)) ApplyDamage(hit);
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

    private void ApplyDamage(Collider hit)
    {
        MonoBehaviour[] behaviours = hit.GetComponentsInParent<MonoBehaviour>();
        for (int i = 0; i < behaviours.Length; i++)
        {
            if (behaviours[i] is MobHealth mob)
            {
                mob.TakeDamage(damage);
                return;
            }
        }
        for (int i = 0; i < behaviours.Length; i++)
        {
            if (behaviours[i] is IDamageable damageable)
            {
                damageable.TakeDamage(damage, direction);
                return;
            }
        }
    }

    private static bool IsMob(Collider hit)
    {
        MonoBehaviour[] behaviours = hit.GetComponentsInParent<MonoBehaviour>();
        for (int i = 0; i < behaviours.Length; i++)
            if (behaviours[i] is MobHealth || behaviours[i] is IDamageable) return true;
        return false;
    }

    private static PlayerHealth FindPlayer(Collider hit)
    {
        MonoBehaviour[] behaviours = hit.GetComponentsInParent<MonoBehaviour>();
        for (int i = 0; i < behaviours.Length; i++)
            if (behaviours[i] is PlayerHealth player) return player;
        return null;
    }

    /// <summary>
    /// A parried boss wave belongs to the player now: it reverses and flies back
    /// to the boss. The actual boss damage/stun is counted by the Parried event.
    /// </summary>
    protected override void OnParry(bool perfect)
    {
        parryPending = false;
        hostileToPlayer = false;
        owner = null;
        direction = DirectionToSource(-direction);
        direction.z = 0f;
        damaged.Clear();
    }

    private static bool IsPlayer(Collider hit)
    {
        MonoBehaviour[] behaviours = hit.GetComponentsInParent<MonoBehaviour>();
        for (int i = 0; i < behaviours.Length; i++)
            if (behaviours[i] is BossHealth) return false;
        for (int i = 0; i < behaviours.Length; i++)
            if (behaviours[i] is PlayerHealth || behaviours[i] is CharacterBody) return true;
        return false;
    }
}
