using System.Collections.Generic;
using UnityEngine;

/// <summary>Tracks the captured actor while it overlaps the authored mouth trigger.</summary>
public class MouthDamageTrigger : MonoBehaviour
{
    [SerializeField] private Collider mouthColliderOverride;
    [SerializeField] private CrystalFrog frog;
    [SerializeField] private float damageInterval = 3f;
    [SerializeField] private int damagePerTick = 1;
    [SerializeField] private float releaseDuration = 1.5f;

    private Collider mouthCollider;
    private float damageTimer;
    private float releaseTimer;
    private readonly Dictionary<GameObject, bool> modelActiveStates = new Dictionary<GameObject, bool>();
    private readonly HashSet<GameObject> overlappingModels = new HashSet<GameObject>();
    private Collider[] overlapBuffer = new Collider[64];

    private void Reset()
    {
        Collider c = GetComponent<Collider>();
        if (c != null) c.isTrigger = true;
    }

    public void Configure(CrystalFrog owner, Collider mouth)
    {
        frog = owner;
        mouthColliderOverride = mouth;
        mouthCollider = mouth;
        damageTimer = Mathf.Max(0.01f, damageInterval);
    }

    public void SetFrog(CrystalFrog owner) => frog = owner;

    private void Awake()
    {
        mouthCollider = mouthColliderOverride != null ? mouthColliderOverride : GetComponent<Collider>();
        if (mouthCollider == null) mouthCollider = GetComponentInChildren<Collider>();
        damageTimer = Mathf.Max(0.01f, damageInterval);
    }

    private void Update()
    {
        if (EntityAnimationGroup.IsFrozen) return;
        overlappingModels.Clear();
        bool targetPresent = false;
        bool victimInside = false;
        // With no captured actor no hit can satisfy either branch below. Skip
        // the overlap entirely while the frog is idle instead of querying every
        // frame for every mouth trigger in the scene.
        if (frog != null && mouthCollider != null &&
            (frog.GrabbedCharacter != null || frog.GrabbedRoller != null))
        {
            Bounds bounds = mouthCollider.bounds;
            Vector3 half = bounds.extents + new Vector3(0.02f, 0.02f, 0.02f);
            int hitCount = DamageQueryFilter.OverlapBoxNonAlloc(bounds.center, half,
                mouthCollider.transform.rotation, ~0, QueryTriggerInteraction.Ignore, ref overlapBuffer);
            for (int i = 0; i < hitCount; i++)
            {
                Collider hit = overlapBuffer[i];
                if (hit == null || hit == mouthCollider || hit.transform == transform || hit.transform.IsChildOf(transform)) continue;
                CharacterBody capturedBody = frog.GrabbedCharacter;
                if (capturedBody != null && hit.GetComponentInParent<CharacterBody>() == capturedBody)
                {
                    PlayerHealth hp = capturedBody.GetComponentInParent<PlayerHealth>();
                    TrackModel(capturedBody.transform);
                    targetPresent = true;
                    victimInside = true;
                    if (!frog.VictimInsideMouth) frog.SetMouthVictimInside(true);
                    if (hp != null && !CheatState.MobsIgnorePlayer && frog.VictimInsideMouth)
                        TickPlayer(hp, capturedBody);
                    break;
                }

                CrystalRoller capturedRoller = frog.GrabbedRoller;
                if (capturedRoller != null && hit.GetComponentInParent<CrystalRoller>() == capturedRoller)
                {
                    MobHealth hp = capturedRoller.GetComponentInParent<MobHealth>();
                    TrackModel(capturedRoller.transform);
                    targetPresent = true;
                    victimInside = true;
                    if (!frog.VictimInsideMouth) frog.SetMouthVictimInside(true);
                    if (hp != null && !hp.IsDead && MobScreenVisibility.CanDamageMob(frog, hp) && frog.VictimInsideMouth)
                        TickMob(hp);
                    break;
                }
            }
        }

        frog?.SetMouthVictimInside(victimInside);
        RestoreModelsOutsideMouth();
        if (!targetPresent || !victimInside)
            damageTimer = Mathf.Max(0.01f, damageInterval);
        if (releaseTimer > 0f) releaseTimer -= Time.deltaTime;
    }

    private void TrackModel(Transform actor)
    {
        if (actor == null) return;
        Transform model = actor.name == "Model" ? actor : FindNamedChild(actor, "Model");
        if (model == null) return;
        GameObject modelObject = model.gameObject;
        overlappingModels.Add(modelObject);
        if (!modelActiveStates.ContainsKey(modelObject))
        {
            bool wasActive = modelObject.activeSelf;
            if (frog != null && frog.TryGetGrabbedModelInitialState(modelObject, out bool capturedWasActive))
                wasActive = capturedWasActive;
            modelActiveStates.Add(modelObject, wasActive);
        }
        if (modelObject.activeSelf) modelObject.SetActive(false);
    }

    private static Transform FindNamedChild(Transform root, string exactName)
    {
        if (root == null) return null;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform child = root.GetChild(i);
            if (child.name == exactName) return child;
            Transform nested = FindNamedChild(child, exactName);
            if (nested != null) return nested;
        }
        return null;
    }

    private void TickPlayer(PlayerHealth hp, CharacterBody body)
    {
        if (releaseTimer > 0f) return;
        damageTimer -= Time.deltaTime;
        if (damageTimer > 0f) return;
        damageTimer = Mathf.Max(0.01f, damageInterval);
        CharacterBody damageBody = body;
        MergeController merge = MergeController.Instance;
        if (merge != null && merge.IsMerged && body == merge.Love)
        {
            bool bluAlive = merge.Blu != null && hp.BluHp > 0;
            bool roseAlive = merge.Rose != null && hp.RoseHp > 0;
            if (bluAlive && roseAlive) damageBody = Random.value < 0.5f ? merge.Blu : merge.Rose;
            else if (bluAlive) damageBody = merge.Blu;
            else if (roseAlive) damageBody = merge.Rose;
        }
        hp.TakeDamageCharacter(damageBody, damagePerTick, transform.position);
        if (damageBody != null && hp.IsCharacterDead(damageBody) && frog.IsPlayerVictim(hp))
            frog.OnCapturedCharacterDied(damageBody);
    }

    private void TickMob(MobHealth hp)
    {
        if (releaseTimer > 0f) return;
        damageTimer -= Time.deltaTime;
        if (damageTimer > 0f) return;
        damageTimer = Mathf.Max(0.01f, damageInterval);
        hp.TakeDamage(damagePerTick);
        if (hp.IsDead && frog.IsRollerVictim(hp)) frog.ReleaseFromMouth();
    }

    private void RestoreModelsOutsideMouth()
    {
        List<GameObject> remove = null;
        foreach (KeyValuePair<GameObject, bool> item in modelActiveStates)
        {
            if (item.Key == null || overlappingModels.Contains(item.Key)) continue;
            item.Key.SetActive(item.Value);
            if (remove == null) remove = new List<GameObject>();
            remove.Add(item.Key);
        }
        if (remove == null) return;
        for (int i = 0; i < remove.Count; i++) modelActiveStates.Remove(remove[i]);
    }

    private void OnDisable()
    {
        frog?.SetMouthVictimInside(false);
        foreach (KeyValuePair<GameObject, bool> item in modelActiveStates)
            if (item.Key != null) item.Key.SetActive(item.Value);
        modelActiveStates.Clear();
        overlappingModels.Clear();
    }
}
