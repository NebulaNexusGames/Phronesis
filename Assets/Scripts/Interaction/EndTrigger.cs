using System.Collections;
using UnityEngine;

/// <summary>
/// The volume under the crystal bridge that ends the run. It catches the
/// falling player at the top edge (no fall-through, no death), keeps the fall
/// animation running while the body is held in place, marks the active save as
/// completed and fades slowly into the AlphaEnd scene.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Collider))]
public class EndTrigger : MonoBehaviour
{
    [Header("Transition")]
    [SerializeField] private string endSceneName = "AlphaEnd";
    [Tooltip("Slow black fade into the ending scene, in seconds.")]
    [SerializeField] private float fadeOutSeconds = 2.5f;
    [Tooltip("How long the caught body hangs in place before the fade starts.")]
    [SerializeField] private float catchHoldSeconds = 0.25f;

    private bool triggered;
    private CharacterBody caught;
    private PlayerAnimator caughtAnimator;

    private void Reset()
    {
        Collider trigger = GetComponent<Collider>();
        if (trigger != null) trigger.isTrigger = true;
    }

    private void OnTriggerEnter(Collider other)
    {
        if (triggered || other == null) return;

        // Only the player: the boss also carries a CharacterBody but no PlayerHealth.
        PlayerHealth health = other.GetComponentInParent<PlayerHealth>();
        if (health == null) return;

        CharacterBody body = other.GetComponentInParent<CharacterBody>();
        if (body == null) return;

        triggered = true;
        // The run is over at the touch itself, not after the ending fade.
        if (!ReplayManager.IsPlaying && !ACEReplayIntegration.IsPlaying)
            GameRunTimer.Stop();
        caught = body;
        caughtAnimator = body.GetComponent<PlayerAnimator>();
        StartCoroutine(EndRoutine());
    }

    private IEnumerator EndRoutine()
    {
        // The run is over: this save can never be launched again.
        SaveSystem.MarkCompleted();

        GameFlow.InputBlocked = true;
        if (caught != null)
        {
            caught.frozen = true;
            caught.groundedNow = false;

            Rigidbody rb = caught.Body;
            if (rb != null)
            {
                rb.useGravity = false;
                if (!rb.isKinematic)
                {
                    rb.linearVelocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }
            }
        }

        // Keep the authored fall pose; the body hangs in the air instead of
        // snapping to idle for the short time before the fade.
        if (caughtAnimator != null) caughtAnimator.PlayStateNow("Fall");

        yield return new WaitForSeconds(catchHoldSeconds);
        SceneFade.LoadScene(endSceneName, fadeOutSeconds);
    }

    private void LateUpdate()
    {
        if (!triggered || caught == null) return;

        // Hold the body exactly where it entered the trigger, but keep it
        // "airborne" for the animator so the fall clip is not cut.
        Rigidbody rb = caught.Body;
        if (rb != null)
        {
            rb.useGravity = false;
            if (!rb.isKinematic)
            {
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
        }

        caught.frozen = true;
        caught.groundedNow = false;
        if (caughtAnimator != null)
            caughtAnimator.SetCutsceneLocomotion(0f, false, -2f);
    }
}
