using System.Collections;
using UnityEngine;

/// <summary>
/// The crystal bridge next to the boss arena. It is solid and walkable for the
/// whole fight. Once MechaLove has been defeated and his escape run touches the
/// bridge trigger, the bridge collapses: the walk collider is switched off so
/// nobody can cross it, and the authored crystal chunks fall away.
/// </summary>
[DisallowMultipleComponent]
public class CrystalBridge : MonoBehaviour
{
    [Header("Bridge parts (auto-resolved by child name)")]
    [SerializeField] private Collider walkCollider;
    [SerializeField] private Collider triggerCollider;
    [SerializeField] private Transform visualRoot;

    [Header("Fight gate (auto-resolved)")]
    [SerializeField] private BossArena arena;
    [SerializeField] private BossController boss;
    [SerializeField] private BossHealth bossHealth;

    [Header("Collapse feel")]
    [SerializeField] private float shakeDuration = 0.3f;
    [SerializeField] private float shakeMagnitude = 0.09f;
    [SerializeField] private float shardLifetime = 4f;
    [SerializeField] private string breakSound = "AcidGlass";

    private bool collapsed;
    private Coroutine collapseRoutine;
    private Vector3 visualHome;

    public bool Collapsed => collapsed;

    private static bool GameplaySuspended =>
        ReplayManager.IsPlaying || EntityAnimationGroup.IsFrozen ||
        GameFlow.Paused || GameFlow.PhotoModePaused || PlayerShield.WorldFrozen ||
        Time.timeScale <= 0f;

    private void Awake()
    {
        AutoBind();
        if (visualRoot != null) visualHome = visualRoot.localPosition;
        FreezeChunks();
    }

    /// <summary>
    /// The authored crystal chunks carry Rigidbodies. Left to themselves they
    /// fall at scene start, which looked like the bridge collapsing on its own.
    /// Pin them in place so the bridge stands still until Collapse() releases
    /// them.
    /// </summary>
    private void FreezeChunks()
    {
        if (visualRoot == null) return;

        Rigidbody[] bodies = visualRoot.GetComponentsInChildren<Rigidbody>(true);
        for (int i = 0; i < bodies.Length; i++)
        {
            Rigidbody body = bodies[i];
            if (body == null) continue;

            // Unity warns when velocity is written to an already kinematic
            // body. Clear a dynamic body's velocity before changing its mode;
            // a kinematic body needs no velocity writes at all.
            if (!body.isKinematic)
            {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }
            body.useGravity = false;
            body.isKinematic = true;
            body.constraints = RigidbodyConstraints.FreezeAll;
        }
    }

    /// <summary>
    /// Resolves the authored children: "Colider" is the solid walk surface,
    /// "Trigger" is the boss-only collapse volume, "Crystals" is the visual.
    /// Public so the editor setup can bind and save the references.
    /// </summary>
    public void AutoBind()
    {
        if (walkCollider == null)
        {
            Transform t = transform.Find("Colider");
            if (t != null) walkCollider = t.GetComponent<Collider>();
        }

        if (triggerCollider == null)
        {
            Transform t = transform.Find("Trigger");
            if (t != null) triggerCollider = t.GetComponent<Collider>();
        }

        if (visualRoot == null) visualRoot = transform.Find("Crystals");

        if (arena == null) arena = FindAnyObjectByType<BossArena>();
        if (boss == null)
            boss = FindAnyObjectByType<BossController>(FindObjectsInactive.Include);
        if (bossHealth == null)
        {
            bossHealth = boss != null ? boss.GetComponent<BossHealth>() : null;
            if (bossHealth == null)
                bossHealth = FindAnyObjectByType<BossHealth>(FindObjectsInactive.Include);
        }

        BridgePhysics.MakeWalkable(walkCollider);
    }

    private void Update()
    {
        if (collapsed || GameplaySuspended) return;

        // The bridge must stay intact for the whole fight. Only the defeated
        // boss, already running to the pit, is allowed to break it.
        if (!FightFinished()) return;
        if (triggerCollider == null || boss == null) return;
        if (!boss.gameObject.activeInHierarchy) return;

        Collider bossCollider = boss.Body != null
            ? boss.Body.ActiveCollider
            : boss.GetComponent<Collider>();
        if (bossCollider == null || !bossCollider.enabled) return;

        // The authored "Trigger" collider lives on a child object, so a physics
        // OnTriggerEnter would be delivered to that child, not here. The escape
        // is kinematic and moved per frame, so a bounds test catches every frame
        // he is inside the volume (and cannot miss it between physics steps).
        if (triggerCollider.bounds.Intersects(bossCollider.bounds))
            Collapse();
    }

    private bool FightFinished()
    {
        if (bossHealth != null && bossHealth.Defeated) return true;
        if (arena != null && arena.IsEscaping) return true;
        if (boss != null && boss.IsEscaping) return true;
        return false;
    }

    /// <summary>Breaks the bridge. Safe to call more than once.</summary>
    public void Collapse()
    {
        if (collapsed) return;
        if (visualRoot != null) visualHome = visualRoot.localPosition;
        collapsed = true;

        // The walk surface goes away immediately: the player falls if they are
        // standing on it, and nobody can follow the boss across it.
        if (walkCollider != null) walkCollider.enabled = false;
        if (triggerCollider != null) triggerCollider.enabled = false;

        GameSfx.PlayAt(transform.position, breakSound, 0.85f);

        if (visualRoot == null)
        {
            collapseRoutine = null;
            return;
        }

        if (visualRoot.childCount > 0)
            collapseRoutine = StartCoroutine(CollapseRoutine());
        else
        {
            collapseRoutine = null;
            visualRoot.gameObject.SetActive(false);
        }
    }

    /// <summary>
    /// Restores the final collapsed/intact state from a save without running the
    /// collapse coroutine, spawning debris, or playing the break sound.
    /// </summary>
    public void RestoreCollapsed(bool value)
    {
        AutoBind();
        if (collapseRoutine != null)
        {
            StopCoroutine(collapseRoutine);
            collapseRoutine = null;
        }
        collapsed = value;

        if (walkCollider != null) walkCollider.enabled = !collapsed;
        if (triggerCollider != null) triggerCollider.enabled = !collapsed;
        if (visualRoot != null)
        {
            visualRoot.localPosition = visualHome;
            visualRoot.gameObject.SetActive(!collapsed);
        }

        if (!collapsed) FreezeChunks();
    }

    private void OnDisable()
    {
        if (collapseRoutine == null) return;
        StopCoroutine(collapseRoutine);
        collapseRoutine = null;

        // Do not leave the root between two animation frames when ACE or a
        // scene transition disables this component. Collapsed is already true,
        // so the consistent final presentation is an inactive visual root.
        if (visualRoot != null)
        {
            visualRoot.localPosition = visualHome;
            visualRoot.gameObject.SetActive(!collapsed);
        }
    }

    private IEnumerator CollapseRoutine()
    {
        Vector3 home = visualHome;
        float t = 0f;
        while (t < shakeDuration)
        {
            t += Time.deltaTime;
            float falloff = 1f - Mathf.Clamp01(t / Mathf.Max(0.01f, shakeDuration));
            Vector2 jitter = Random.insideUnitCircle * (shakeMagnitude * falloff);
            visualRoot.localPosition = home + new Vector3(jitter.x, jitter.y, 0f);
            yield return null;
        }
        visualRoot.localPosition = home;

        // Detach the authored crystal chunks and let them fall away. They carry
        // no colliders, so this is purely visual and cannot hurt the player.
        Transform[] pieces = new Transform[visualRoot.childCount];
        for (int i = 0; i < pieces.Length; i++) pieces[i] = visualRoot.GetChild(i);

        for (int i = 0; i < pieces.Length; i++)
        {
            Transform piece = pieces[i];
            if (piece == null) continue;

            piece.SetParent(null, true);

            Rigidbody body = piece.GetComponent<Rigidbody>();
            if (body == null) body = piece.gameObject.AddComponent<Rigidbody>();
            body.constraints = RigidbodyConstraints.None;
            body.isKinematic = false;
            body.useGravity = true;
            body.linearVelocity = new Vector3(
                Random.Range(-1.6f, 1.6f),
                Random.Range(-0.4f, 1.0f),
                Random.Range(-1.6f, 1.6f));
            body.angularVelocity = Random.insideUnitSphere * 3.5f;

            Destroy(piece.gameObject, Mathf.Max(0.5f, shardLifetime));
        }

        visualRoot.gameObject.SetActive(false);
        collapseRoutine = null;
    }
}
