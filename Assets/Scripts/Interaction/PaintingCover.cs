using System.Collections;
using UnityEngine;

/// <summary>
/// A painting hung over the castle lever. It must be pushed aside before the
/// lever can be used: while the painting is in place the lever's interaction is
/// blocked, and its own prompt offers "Отодвинуть" / "Move aside". Once the slide
/// finishes the lever is unblocked and the painting stops offering a prompt.
/// </summary>
[DisallowMultipleComponent]
public class PaintingCover : MonoBehaviour, IInteractionPromptSource
{
    [Header("Механизм")]
    [Tooltip("Рычаг, который картина закрывает.")]
    [SerializeField] private LeverController lever;
    [Tooltip("Смещение картины при отодвигании, в локальных единицах.")]
    [SerializeField] private Vector3 slideOffset = new Vector3(2.4f, 0f, 0f);
    [SerializeField] private float slideDuration = 1.1f;

    [Header("Взаимодействие")]
    [Tooltip("Свой триггер картины. Пока игрок внутри него — можно взаимодействовать.")]
    [SerializeField] private Collider interactionTrigger;
    [Tooltip("Радиус используется только если триггер не назначен.")]
    [SerializeField] private float interactRadius = 3f;
    [SerializeField] private ControlLayout loveLayout = ControlLayout.Player1Standard;
    [SerializeField] private ControlLayout bluLayout = ControlLayout.Player1Standard;
    [SerializeField] private ControlLayout roseLayout = ControlLayout.Player2Arrows;

    /// <summary>True once the painting has been pushed aside.</summary>
    public bool Moved { get; private set; }

    /// <summary>True while the slide animation owns the painting.</summary>
    public bool IsSliding { get; private set; }

    private MergeController merge;
    private Vector3 closedPosition;
    private Coroutine slideRoutine;

    private void Awake()
    {
        if (interactionTrigger == null) interactionTrigger = GetComponent<Collider>();
        closedPosition = transform.localPosition;

        // Block the lever as soon as the painting exists. This runs before the
        // prompt manager can show "Нажать" on the lever for the first frame.
        if (lever != null) lever.SetInteractionBlocked(true);
    }

    private void OnEnable()
    {
        InteractionPromptManager.Register(this);
    }

    private void OnDisable()
    {
        InteractionPromptManager.Unregister(this);
    }

    public bool IsPromptBodyInRange(CharacterBody body)
    {
        if (Moved || IsSliding) return false;
        return body != null && IsInsideTrigger(body);
    }

    public bool TryGetPrompt(CharacterBody body, out string action, out Vector3 anchor)
    {
        action = null;
        anchor = transform.position;

        if (Moved || IsSliding) return false;
        if (body == null || !body.gameObject.activeInHierarchy || body.scriptedMove) return false;
        if (DialogueUI.IsDialogueBlockingInput) return false;
        if (!IsInsideTrigger(body)) return false;

        action = "Отодвинуть";
        return true;
    }

    private void Update()
    {
        if (Moved || IsSliding) return;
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
        if (body == null || !body.gameObject.activeInHierarchy) return false;
        if (body.scriptedMove) return false;
        if (!PlayerInput.InteractPressed(layout)) return false;
        if (!IsInsideTrigger(body)) return false;

        PushAside();
        return true;
    }

    /// <summary>Starts (or restarts) the slide that reveals the lever.</summary>
    public void PushAside()
    {
        if (Moved || IsSliding) return;
        if (slideRoutine != null) StopCoroutine(slideRoutine);
        slideRoutine = StartCoroutine(SlideRoutine(slideOffset));
    }

    private IEnumerator SlideRoutine(Vector3 offset)
    {
        IsSliding = true;
        Vector3 start = transform.localPosition;
        Vector3 end = closedPosition + offset;
        float duration = Mathf.Max(0.01f, slideDuration);
        float elapsed = 0f;

        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            // Ease-out so the painting settles instead of stopping dead.
            float eased = 1f - (1f - t) * (1f - t);
            transform.localPosition = Vector3.LerpUnclamped(start, end, eased);
            yield return null;
        }

        transform.localPosition = end;
        IsSliding = false;
        Moved = true;
        slideRoutine = null;

        if (lever != null) lever.SetInteractionBlocked(false);
        GameSfx.Play("Lever", 0.5f);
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
}
