using System;
using UnityEngine;

/// <summary>
/// Кто может дёрнуть рычаг. All означает любого персонажа, которым сейчас
/// управляет игрок: Love в слитом виде, Blu или Rose в разделённом.
/// </summary>
public enum LeverInteractor
{
    Love,
    Blu,
    Rose,
    All
}

/// <summary>
/// Простой переключатель для головоломок.
/// Idle -> Activate -> IdleActive -> Disable -> Idle.
/// Activate и Disable — одноразовые анимации, Idle/IdleActive — статичные позы.
/// </summary>
public class LeverController : MonoBehaviour, IPuzzleActivator, IInteractionPromptSource
{
    [Header("Кто может взаимодействовать")]
    [SerializeField] private LeverInteractor allowedInteractor = LeverInteractor.All;

    [Header("Аниматор")]
    [SerializeField] private Animator animator;
    [SerializeField] private string idleState = "Idle";
    [SerializeField] private string activeState = "Activate";
    [SerializeField] private string idleActiveState = "IdleActive";
    [SerializeField] private string disableState = "Disable";

    [Header("Взаимодействие")]
    [Tooltip("Свой триггер рычага. Пока игрок внутри него — можно взаимодействовать.")]
    [SerializeField] private Collider interactionTrigger;
    [Tooltip("Радиус используется только если триггер не назначен.")]
    [SerializeField] private float interactRadius = 2.5f;
    [SerializeField] private bool startActive;
    [SerializeField] private ControlLayout loveLayout = ControlLayout.Player1Standard;
    [SerializeField] private ControlLayout bluLayout = ControlLayout.Player1Standard;
    [SerializeField] private ControlLayout roseLayout = ControlLayout.Player2Arrows;

    public bool IsActive { get; private set; }
    public bool IsBusy => transitionTimer > 0f;

    /// <summary>True while something (the castle painting) hides the lever.</summary>
    public bool IsInteractionBlocked { get; private set; }

    /// <summary>
    /// Gates interaction without changing the lever's state. The painting sets
    /// this on Awake and clears it after sliding aside.
    /// </summary>
    public void SetInteractionBlocked(bool blocked) => IsInteractionBlocked = blocked;

    // IPuzzleActivator
    public bool IsActivated => IsActive;
    public void SetActivated(bool activated, bool needAnimation) => SetActive(activated, needAnimation);

    /// <summary>Новое значение состояния рычага.</summary>
    public event Action<bool> StateChanged;

    private MergeController merge;
    private string currentState;
    private string idleAfterTransition;
    private float transitionTimer;

    private void Awake()
    {
        if (animator == null) animator = GetComponentInChildren<Animator>(true);
        if (interactionTrigger == null) interactionTrigger = GetComponent<Collider>();
        merge = MergeController.Instance;
    }

    private void Start()
    {
        IsActive = startActive;
        currentState = null;
        PlayState(IsActive ? idleActiveState : idleState);
    }

    private void OnEnable()
    {
        InteractionPromptManager.Register(this);
        if (animator == null) animator = GetComponentInChildren<Animator>(true);
        if (animator != null) AnimatorSafety.EnsureReady(animator);
        // Re-enabling after replay or a mid-transition disable resumes on the
        // static Idle/IdleActive pose instead of a stuck one-shot state.
        transitionTimer = 0f;
        idleAfterTransition = null;
        currentState = null;
        PlayState(IsActive ? idleActiveState : idleState);
    }

    private void OnDisable()
    {
        InteractionPromptManager.Unregister(this);
        transitionTimer = 0f;
        idleAfterTransition = null;
        currentState = null;
    }

    public bool IsPromptBodyInRange(CharacterBody body)
    {
        return body != null && IsInsideTrigger(body);
    }

    public bool TryGetPrompt(CharacterBody body, out string action, out Vector3 anchor)
    {
        action = null;
        anchor = transform.position;

        if (IsInteractionBlocked) return false;
        if (body == null || !body.gameObject.activeInHierarchy || body.scriptedMove) return false;
        if (transitionTimer > 0f || DialogueUI.IsDialogueBlockingInput) return false;
        if (merge == null) merge = MergeController.Instance;
        if (merge == null || !Allows(body)) return false;
        if (!IsInsideTrigger(body)) return false;

        action = "Нажать";
        return true;
    }

    private void Update()
    {
        if (transitionTimer > 0f)
        {
            transitionTimer -= Time.deltaTime;
            if (transitionTimer <= 0f)
            {
                transitionTimer = 0f;
                PlayState(idleAfterTransition);
            }
        }

        if (DialogueUI.IsDialogueBlockingInput) return;
        if (merge == null) merge = MergeController.Instance;
        if (merge == null) return;

        if (merge.IsMerged)
        {
            TryInteract(merge.Love, loveLayout);
            return;
        }

        if (TryInteract(merge.Blu, bluLayout)) return;
        TryInteract(merge.Rose, roseLayout);
    }

    private bool TryInteract(CharacterBody body, ControlLayout layout)
    {
        if (IsInteractionBlocked) return false;
        if (body == null || !body.gameObject.activeInHierarchy) return false;
        if (body.scriptedMove) return false;
        if (!PlayerInput.InteractPressed(layout)) return false;
        if (!Allows(body)) return false;
        if (!IsInsideTrigger(body)) return false;

        Interact();
        return true;
    }

    private bool IsInsideTrigger(CharacterBody body)
    {
        if (interactionTrigger == null)
            return Vector3.Distance(body.Position, transform.position) <= interactRadius;

        Collider bodyCollider = body.ActiveCollider;
        if (bodyCollider != null)
            return interactionTrigger.bounds.Intersects(bodyCollider.bounds);
        return interactionTrigger.bounds.Contains(body.Position);
    }

    private bool Allows(CharacterBody body)
    {
        if (merge == null) merge = MergeController.Instance;
        if (merge == null || body == null) return false;

        switch (allowedInteractor)
        {
            case LeverInteractor.All:
                return true;
            case LeverInteractor.Love:
                return merge.IsMerged && body == merge.Love;
            case LeverInteractor.Blu:
                return !merge.IsMerged && body == merge.Blu;
            case LeverInteractor.Rose:
                return !merge.IsMerged && body == merge.Rose;
            default:
                return false;
        }
    }

    /// <summary>Дёрнуть рычаг. Публичный для будущих механизмов и событий.</summary>
    public void Interact()
    {
        if (IsInteractionBlocked) return;
        if (transitionTimer > 0f) return;

        IsActive = !IsActive;
        string oneShot = IsActive ? activeState : disableState;
        idleAfterTransition = IsActive ? idleActiveState : idleState;
        transitionTimer = ClipLength(oneShot);
        PlayState(oneShot, true);
        // Lever sounds are played as a 2D cue. The main camera keeps a fixed Z
        // while castle props sit on a deeper plane, so a positional source was
        // beyond its max distance and the lever appeared silent.
        GameSfx.Play("Lever", 0.7f);

        StateChanged?.Invoke(IsActive);
    }

    /// <summary>Задать состояние извне. При needAnimation=false сразу статичная поза.</summary>
    public void SetActive(bool active, bool needAnimation = true)
    {
        if (active == IsActive) return;
        if (!needAnimation)
        {
            IsActive = active;
            transitionTimer = 0f;
            currentState = null;
            PlayState(active ? idleActiveState : idleState);
            StateChanged?.Invoke(active);
            return;
        }
        Interact();
    }

    private void PlayState(string state, bool force = false)
    {
        if (animator == null || string.IsNullOrEmpty(state)) return;
        if (!force && state == currentState) return;
        string resolved = ResolveState(state);
        if (string.IsNullOrEmpty(resolved))
        {
            // Unknown state would spam the console on every toggle; keep the
            // current pose instead.
            return;
        }
        if (!AnimatorSafety.Play(animator, resolved)) return;
        currentState = state;
    }

    private string ResolveState(string state)
    {
        if (animator == null || animator.runtimeAnimatorController == null) return state;
        if (!AnimatorSafety.EnsureReady(animator)) return null;

        // Ask the animator for a real state, not for a clip: several levers have
        // a clip called "ActiveIdle" but the state is named "IdleActive", and
        // Animator.Play only accepts state names.
        if (HasState(state)) return state;

        // Authored levers use either "IdleActive" or "ActiveIdle"; the castle
        // lever has the latter clip while the field default is the former state.
        if (state == "IdleActive" || state == "ActiveIdle")
        {
            string alternate = state == "IdleActive" ? "ActiveIdle" : "IdleActive";
            if (HasState(alternate)) return alternate;
        }
        return null;
    }

    private bool HasState(string state)
    {
        if (animator == null || string.IsNullOrEmpty(state)) return false;
        try { return animator.HasState(0, Animator.StringToHash(state)); }
        catch (UnityException) { return false; }
    }

    private float ClipLength(string state)
    {
        if (animator == null || animator.runtimeAnimatorController == null) return 0.1f;
        AnimationClip[] clips = animator.runtimeAnimatorController.animationClips;
        if (clips == null) return 0.1f;
        for (int i = 0; i < clips.Length; i++)
        {
            if (clips[i] != null && clips[i].name == state)
                return Mathf.Max(0.1f, clips[i].length);
        }
        return 0.1f;
    }
}
