using System;
using UnityEngine;

/// <summary>
/// Кто может нажать кнопку. All — любой физический объект с Rigidbody и
/// коллайдером любого типа, а не только игрок или NPC.
/// </summary>
public enum ButtonInteractor
{
    Love,
    Blu,
    Rose,
    All
}

/// <summary>
/// Кнопка-пластина: нажимается, пока подходящий объект находится в её триггере.
/// Unpressed -> Press -> Pressed -> Unpress -> Unpressed.
/// Не может быть нажатой на старте.
/// </summary>
public class PressureButton : MonoBehaviour, IPuzzleActivator
{
    [Header("Кто может нажать")]
    [SerializeField] private ButtonInteractor allowedInteractor = ButtonInteractor.All;

    [Header("Аниматор")]
    [SerializeField] private Animator animator;
    [SerializeField] private string unpressedState = "Unpressed";
    [SerializeField] private string pressState = "Press";
    [SerializeField] private string pressedState = "Pressed";
    [SerializeField] private string unpressState = "Unpress";

    [Header("Триггер")]
    [Tooltip("Свой триггер кнопки. Пока в нём есть подходящий объект — кнопка нажата.")]
    [SerializeField] private Collider triggerCollider;

    public bool IsPressed { get; private set; }
    public bool IsBusy => transitionTimer > 0f;

    // IPuzzleActivator
    public bool IsActivated => IsPressed;
    public void SetActivated(bool activated, bool needAnimation) => SetPressed(activated, needAnimation);

    public event Action<bool> StateChanged;

    private readonly Collider[] overlaps = new Collider[32];
    private MergeController merge;
    private string currentState;
    private string idleAfterTransition;
    private float transitionTimer;

    private void Awake()
    {
        if (animator == null) animator = GetComponentInChildren<Animator>(true);
        if (triggerCollider == null) triggerCollider = GetComponent<Collider>();
        merge = MergeController.Instance;
        IsPressed = false;
    }

    private void Start()
    {
        currentState = null;
        PlayState(unpressedState);
    }

    private void OnEnable()
    {
        if (animator == null) animator = GetComponentInChildren<Animator>(true);
        if (animator != null) AnimatorSafety.EnsureReady(animator);
        // A disabled mid-transition button resumes on its real static pose,
        // never on a half-played Press/Unpress clip or a stale pose.
        transitionTimer = 0f;
        idleAfterTransition = null;
        currentState = null;
        PlayState(IsPressed ? pressedState : unpressedState);
    }

    private void OnDisable()
    {
        transitionTimer = 0f;
        idleAfterTransition = null;
        currentState = null;
    }

    private void Update()
    {
        if (transitionTimer > 0f)
        {
            transitionTimer -= Time.deltaTime;
            if (transitionTimer > 0f) return;

            transitionTimer = 0f;
            PlayState(idleAfterTransition);
        }

        bool wantPressed = HasEligibleObjectInside();
        if (wantPressed == IsPressed) return;
        SetPressed(wantPressed);
    }

    private bool HasEligibleObjectInside()
    {
        if (triggerCollider == null || !triggerCollider.enabled) return false;

        Bounds b = triggerCollider.bounds;
        int count = Physics.OverlapBoxNonAlloc(b.center, b.extents, overlaps,
            Quaternion.identity, ~0, QueryTriggerInteraction.Collide);
        for (int i = 0; i < count; i++)
        {
            if (IsEligible(overlaps[i])) return true;
        }
        return false;
    }

    private bool IsEligible(Collider other)
    {
        if (other == null || other == triggerCollider) return false;
        if (other.transform == transform || other.transform.IsChildOf(transform)) return false;

        if (allowedInteractor == ButtonInteractor.All)
            return other.attachedRigidbody != null;

        CharacterBody body = other.GetComponentInParent<CharacterBody>();
        if (body == null) return false;
        if (merge == null) merge = MergeController.Instance;
        if (merge == null) return false;

        switch (allowedInteractor)
        {
            case ButtonInteractor.Love:
                return merge.IsMerged && body == merge.Love;
            case ButtonInteractor.Blu:
                return !merge.IsMerged && body == merge.Blu;
            case ButtonInteractor.Rose:
                return !merge.IsMerged && body == merge.Rose;
            default:
                return false;
        }
    }

    /// <summary>Задать состояние кнопки извне. Без анимации — сразу статичная поза.</summary>
    public void SetPressed(bool pressed, bool needAnimation = true)
    {
        if (pressed == IsPressed) return;

        IsPressed = pressed;
        GameSfx.PlayAt(transform.position, "Button", 0.65f);
        if (!needAnimation)
        {
            transitionTimer = 0f;
            currentState = null;
            PlayState(pressed ? pressedState : unpressedState);
            StateChanged?.Invoke(pressed);
            return;
        }

        string oneShot = pressed ? pressState : unpressState;
        idleAfterTransition = pressed ? pressedState : unpressedState;
        transitionTimer = ClipLength(oneShot);
        PlayState(oneShot, true);
        StateChanged?.Invoke(pressed);
    }

    public void Press() => SetPressed(true);
    public void Unpress() => SetPressed(false);

    private void PlayState(string state, bool force = false)
    {
        if (animator == null || string.IsNullOrEmpty(state)) return;
        if (!force && state == currentState) return;
        if (!AnimatorSafety.Play(animator, state)) return;
        currentState = state;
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
