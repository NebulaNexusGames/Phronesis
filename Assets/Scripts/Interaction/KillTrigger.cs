using UnityEngine;

/// <summary>
/// Deadly volume: any player body that touches it is killed instantly. Used for
/// pits and hazards that must not be survived by a health buffer or shield.
/// The boss and other CharacterBody users are ignored (only PlayerHealth counts).
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Collider))]
public class KillTrigger : MonoBehaviour
{
    [Tooltip("Причина смерти для картины: Falling, Crash, CrystalRoller, CrystalFrog, CrystalFrogMother, MechaLove.")]
    [SerializeField] private string deathCause = "Falling";

    private void Reset()
    {
        Collider trigger = GetComponent<Collider>();
        if (trigger != null) trigger.isTrigger = true;
    }

    private void OnTriggerEnter(Collider other)
    {
        if (other == null) return;

        PlayerHealth health = other.GetComponentInParent<PlayerHealth>();
        if (health == null) return;

        health.KillInstant(string.IsNullOrEmpty(deathCause) ? "Falling" : deathCause);
    }
}
