using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

[DefaultExecutionOrder(-200)]
public class MergeController : MonoBehaviour
{
    [Header("Персонажи")]
    [SerializeField] private CharacterBody love;
    [SerializeField] private CharacterBody blu;
    [SerializeField] private CharacterBody rose;

    [Header("Здоровье")]
    [SerializeField] private PlayerHealth playerHealth;

    [Header("Настройки слияния")]
    [SerializeField] private KeyCode mergeKey = KeyCode.F;
    [SerializeField] private float splitSeparation = 0.35f;
    [SerializeField] private float touchTolerance = 0.05f;

    public bool IsMerged { get; private set; } = true;

    public static MergeController Instance { get; private set; }

    /// <summary>
    /// Merge and UnMerge are authored clips of about 2.5 s. While one of them
    /// plays it owns the party: input is ignored and the merged/split shape is
    /// only swapped on the exact frame the clip ends.
    /// </summary>
    private enum Transition { None, Merging, Splitting }

    private Transition transition;
    private float transitionTimer;
    private Vector3 splitOrigin;
    // The world position Love's root had on the frame it was last visible.
    // While merged, Blu and Rose are deactivated: their transforms stay parked
    // at the authored prefab spot (often outside the level geometry). Any code
    // that activates a half without teleporting it first - or that teleports it
    // to the stale transform instead of the tongue/capture spot - drops it
    // under the map where the kill-volume crushes it. Restoring this cached
    // position makes such activations safe.
    private Vector3 lastLovePosition;
    private bool lastLovePositionValid;

    /// <summary>True while the Merge or UnMerge clip owns the party.</summary>
    public bool IsTransitioning => transition != Transition.None;

    /// <summary>
    /// Where Love's root stood on the frame it was last active, or this
    /// transform's position before the first merge. Used to rescue a hidden
    /// half whose stale transform sits at an authored spot outside the level
    /// (the frog capture cleanup teleports survivors through here).
    /// </summary>
    public Vector3 LastLovePosition => lastLovePositionValid ? lastLovePosition
        : love != null ? love.Position
            : blu != null && blu.gameObject.activeInHierarchy ? blu.Position
                : rose != null && rose.gameObject.activeInHierarchy ? rose.Position
                    : transform.position;

    /// <summary>Слияние запрещено, если хоть одна половинка мертва (0 ХП).</summary>
    public bool CanMerge
    {
        get
        {
            if (playerHealth == null) return true;
            return playerHealth.BluHp > 0 && playerHealth.RoseHp > 0;
        }
    }

    public CharacterBody Love => love;
    public CharacterBody Blu => blu;
    public CharacterBody Rose => rose;

    private void Awake()
    {
        Instance = this;
        ResolveReferences();
    }

    private void OnEnable()
    {
        CancelPendingTransition();
    }

    private void OnDisable()
    {
        // Disabling mid-Merge/UnMerge (replay entry or scene teardown) must not
        // leave the party locked in transition or holding a direct merge pose.
        CancelPendingTransition();
    }

    private void CancelPendingTransition()
    {
        // ACE disables this component on replay entry and restores it before
        // clearing IsPlaying. Keep the transition and its timer intact in that
        // handoff; cancelling here would leave the party in the wrong merged
        // shape when gameplay resumes.
        if (ReplayManager.IsPlaying || transition == Transition.None) return;
        transition = Transition.None;
        transitionTimer = 0f;
        if (love != null)
        {
            EndMergeOn(love);
            love.attackMoveLock = 0f;
            love.attackFacingLock = 0f;
        }
    }

    private void Start()
    {
        Instance = this;
        if (playerHealth == null)
            playerHealth = FindAnyObjectByType<PlayerHealth>();
        ApplyState(true);
    }

    /// <summary>
    /// The character prefabs were swapped during the model update, which cleared
    /// the serialized Blu/Rose links. Re-bind them by hierarchy name so split,
    /// merge and the death fallback keep working even on an older scene.
    /// </summary>
    private void ResolveReferences()
    {
        if (love == null) love = FindBody("Love");
        if (blu == null) blu = FindBody("Blu");
        if (rose == null) rose = FindBody("Rose");
    }

    private CharacterBody FindBody(string childName)
    {
        Transform child = transform.Find(childName);
        if (child != null)
        {
            CharacterBody direct = child.GetComponent<CharacterBody>();
            if (direct != null) return direct;
        }

        CharacterBody[] bodies = GetComponentsInChildren<CharacterBody>(true);
        for (int i = 0; i < bodies.Length; i++)
            if (bodies[i] != null && bodies[i].gameObject.name == childName) return bodies[i];
        return null;
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    private static bool Pressed(KeyCode legacy
#if ENABLE_INPUT_SYSTEM
        , Key sys
#endif
    )
    {
        try { if (Input.GetKeyDown(legacy)) return true; } catch (System.InvalidOperationException) { }
#if ENABLE_INPUT_SYSTEM
        var kb = Keyboard.current;
        if (kb != null) { var c = kb[sys]; if (c != null && c.wasPressedThisFrame) return true; }
#endif
        return false;
    }

    private void Update()
    {
        // Merge/split transitions are entity motion too. Do not advance them
        // underneath pause, photo mode, replay or the common entity freeze.
        if (ReplayManager.IsPlaying || EntityAnimationGroup.IsFrozen ||
            GameFlow.Paused || GameFlow.PhotoModePaused) return;

        // Cache where Love stands while it is active. The moment it hides for a
        // split, the halves' own transforms are stale again, so anything that
        // activates a half without an explicit teleport (the frog's capture
        // cleanup paths) can be rescued back onto solid ground from here.
        if (love != null && love.gameObject.activeInHierarchy)
        {
            lastLovePosition = love.Position;
            lastLovePositionValid = true;
        }

        if (transition != Transition.None)
        {
            TickTransition();
            return;
        }


        if (DialogueUI.IsDialogueBlockingInput || GameFlow.InputBlocked ||
            GameFlow.Paused || GameFlow.PhotoModePaused) return;
        if (DeathRunMode.Active) return;

        if (!PlayerInput.MergePressed()) return;

        // A building transition owns the party. Splitting mid-walk would leave
        // one body outside the route (and could soft-lock the trigger).
        if (AnyScripted()) return;

        if (IsMerged)
        {
            // The boss arena needs the merged Love form: only it carries the
            // shield, and parrying is the sole way to damage the boss.
            if (!BossArena.BossFightActive) Split();
        }
        else if (CanMerge && blu != null && rose != null && blu.Touches(rose, touchTolerance))
        {
            Merge();
        }
    }

    public bool AnyScripted()
    {
        if (love != null && love.scriptedMove) return true;
        if (blu != null && blu.scriptedMove) return true;
        if (rose != null && rose.scriptedMove) return true;
        return false;
    }

    private bool HealOwnsParty => PlayerInput.HealingLocked ||
        (playerHealth != null && playerHealth.IsHealing);

    /// <summary>
    /// Animated split: Love plays the authored UnMerge clip, and the separate
    /// Blu and Rose only appear on the frame it ends. Selected with F.
    /// </summary>
    public void Split()
    {
        if (ReplayManager.IsPlaying || DeathRunMode.Active || HealOwnsParty) return;
        if (AnyScripted() || transition != Transition.None) return;
        // UnMerge directly plays a state on the same Animator as the shield.
        // Do not let a split cut off ShieldStart/Hold/End or a parry recovery.
        if (love != null && PlayerShield.IsAnimationActiveFor(love)) return;
        if (!IsMerged || love == null || blu == null || rose == null) return;

        ReplayManager.RecordEvent("PartySplit", "animated");
        splitOrigin = love.Position;
        float duration = PlayUnmergeOn(love);
        if (duration <= 0f)
        {
            // A zero length can mean that animation ownership refused the
            // request. Never complete a split underneath a shield or replay.
            if (ReplayManager.IsPlaying ||
                (love != null && PlayerShield.IsAnimationActiveFor(love))) return;
            CompleteSplit();
            return;
        }

        transition = Transition.Splitting;
        transitionTimer = duration;
        HoldBody(love, duration);
    }

    /// <summary>
    /// Immediate split used by forced deaths (TakeDamage, KillInstant, crush).
    /// Those paths kill a half on the same frame, so the party cannot spend the
    /// UnMerge clip merged while the body that must die is still hidden.
    /// </summary>
    public void ForceSplit()
    {
        if (ReplayManager.IsPlaying) return;
        // The heal freezes Love and owns the entire party until its restore
        // finishes; even emergency callers must not expose halves mid-heal.
        if (HealOwnsParty) return;

        transition = Transition.None;
        transitionTimer = 0f;

        if (AnyScripted() || !IsMerged || love == null) return;
        // A scene with only Love (death walk) cannot split: there are no halves
        // to hand the body to, and hiding Love would leave nothing on screen.
        if (blu == null || rose == null) return;

        ReplayManager.RecordEvent("PartySplit", "forced");
        splitOrigin = love.Position;
        CompleteSplit();
    }

    /// <summary>
    /// Animated merge: the two bodies vanish into Love, which plays the authored
    /// Merge clip. Selected only when Blu and Rose touch.
    /// </summary>
    private void Merge()
    {
        if (ReplayManager.IsPlaying || !CanMerge || AnyScripted() ||
            transition != Transition.None || IsMerged) return;
        if (love != null && PlayerShield.IsAnimationActiveFor(love)) return;
        if (love == null || blu == null || rose == null) return;

        ReplayManager.RecordEvent("PartyMerged");
        Vector3 middle = (blu.Position + rose.Position) * 0.5f;
        ApplyState(true);
        love.Teleport(middle);

        float duration = PlayMergeOn(love);
        if (duration <= 0f) return;

        transition = Transition.Merging;
        transitionTimer = duration;
        HoldBody(love, duration);
    }

    private void TickTransition()
    {
        transitionTimer -= Time.deltaTime;
        if (transitionTimer > 0f) return;

        if (transition == Transition.Splitting) CompleteSplit();
        else CompleteMerge();
    }

    private void CompleteSplit()
    {
        transition = Transition.None;
        transitionTimer = 0f;
        if (!IsMerged || love == null) return;

        // The UnMerge clip leaves the two halves inside Love's model. Put the
        // separate bodies exactly there, so the hand-off does not visibly pop.
        // The halves live under Model, so their world positions already respect
        // the character's facing.
        Vector3 bluPos = splitOrigin + new Vector3(-splitSeparation, 0f, 0f);
        Vector3 rosePos = splitOrigin + new Vector3(splitSeparation, 0f, 0f);
        Transform model = love.transform.Find("Model");
        Transform bluHalf = model != null ? model.Find("Blu") : null;
        Transform roseHalf = model != null ? model.Find("Rose") : null;
        if (bluHalf != null) bluPos = bluHalf.position;
        if (roseHalf != null) rosePos = roseHalf.position;

        float facing = love.FacingDirection;
        ApplyState(false);

        if (blu != null)
        {
            blu.Teleport(bluPos);
            blu.FaceTowards(new Vector3(facing, 0f, 0f));
        }
        if (rose != null)
        {
            rose.Teleport(rosePos);
            rose.FaceTowards(new Vector3(facing, 0f, 0f));
        }
    }

    private void CompleteMerge()
    {
        transition = Transition.None;
        transitionTimer = 0f;
        EndMergeOn(love);
    }

    /// <summary>
    /// Holds the body still for the whole clip: no walking, jumping, dashing or
    /// turning until the authored Merge/UnMerge motion is over. The clip length
    /// is used, not a hand-tuned value.
    /// </summary>
    private static void HoldBody(CharacterBody body, float duration)
    {
        if (body == null) return;
        body.StopForAttack(duration + 0.05f);
        body.LockFacingFor(duration + 0.05f);
    }

    private static float PlayUnmergeOn(CharacterBody body)
    {
        PlayerAnimator animator = body == null ? null : body.GetComponent<PlayerAnimator>();
        return animator != null ? animator.PlayUnmerge() : 0f;
    }

    private static float PlayMergeOn(CharacterBody body)
    {
        PlayerAnimator animator = body == null ? null : body.GetComponent<PlayerAnimator>();
        return animator != null ? animator.PlayMerge() : 0f;
    }

    private static void EndMergeOn(CharacterBody body)
    {
        PlayerAnimator animator = body == null ? null : body.GetComponent<PlayerAnimator>();
        if (animator != null) animator.EndMergePose();
    }

    private void ApplyState(bool merged)
    {
        IsMerged = merged;
        // Scenes that only contain Love (the death walk) have no halves to
        // activate. Applying the state must never throw there, or the death
        // scene would log a NullReferenceException on every entry.
        if (love != null) love.SetActiveState(merged);
        if (blu != null) blu.SetActiveState(!merged);
        if (rose != null) rose.SetActiveState(!merged);

        // A merged party hides its halves: their transforms then freeze at
        // whatever spot they were left on - for the frog's tongue victim that
        // can be inside the frog or even below the kill volume. Before the
        // next split hands control back to them, put both halves at Love's
        // current position so any activation path lands on solid ground.
        // CompleteSplit/PlaceHalvesAt still override this with the exact
        // authored hand-off spots when they run.
        if (merged && lastLovePositionValid && love != null)
        {
            Vector3 anchor = love.Position;
            if (blu != null && !blu.gameObject.activeInHierarchy)
                blu.Teleport(anchor);
            if (rose != null && !rose.gameObject.activeInHierarchy)
                rose.Teleport(anchor);
        }
    }

    /// <summary>
    /// Places the two halves exactly where the UnMerge clip would leave them at
    /// "origin" (the authored half-models when present, the flat separation as
    /// fallback). Used by the frog's tongue: when Love dies inside the mouth the
    /// survivor must stay captured at the spot ForceSplit hands it, while the
    /// corpse is spat out on its own rig. Without this, the freshly activated
    /// half keeps a stale prefab position far from the tongue tip and the mouth
    /// trigger never sees it, so the escape state breaks and the survivor dies.
    /// </summary>
    public void PlaceHalvesAt(Vector3 origin)
    {
        Vector3 bluPos = origin + new Vector3(-splitSeparation, 0f, 0f);
        Vector3 rosePos = origin + new Vector3(splitSeparation, 0f, 0f);

        // The real split reads the half models under Love's root; mirror that
        // hierarchy-relative placement so both paths agree on depth/Z too.
        Transform model = love != null ? love.transform.Find("Model") : null;
        Transform bluHalf = model != null ? model.Find("Blu") : null;
        Transform roseHalf = model != null ? model.Find("Rose") : null;
        Vector3 modelOrigin = model != null ? model.position : origin;
        if (bluHalf != null) bluPos = modelOrigin + (Vector3)(bluHalf.localPosition -
                                                              (model != null ? model.localPosition : Vector3.zero));
        if (roseHalf != null) rosePos = modelOrigin + (Vector3)(roseHalf.localPosition -
                                                                (model != null ? model.localPosition : Vector3.zero));

        float facing = love != null ? love.FacingDirection
                     : (blu != null && blu.gameObject.activeInHierarchy ? blu.FacingDirection
                        : rose != null && rose.gameObject.activeInHierarchy ? rose.FacingDirection : 1f);

        if (blu != null)
        {
            blu.Teleport(bluPos);
            blu.FaceTowards(new Vector3(facing, 0f, 0f));
        }
        if (rose != null)
        {
            rose.Teleport(rosePos);
            rose.FaceTowards(new Vector3(facing, 0f, 0f));
        }
    }

    /// <summary>
    /// Restores the merged/split shape from a save without playing the merge or
    /// split animation and without requiring a touch.
    /// </summary>
    public void RestoreMergedState(bool merged)
    {
        if (ReplayManager.IsPlaying) return;
        transition = Transition.None;
        transitionTimer = 0f;
        ApplyState(merged);
        if (love != null)
        {
            EndMergeOn(love);
            love.attackMoveLock = 0f;
            love.attackFacingLock = 0f;
        }
    }
}
