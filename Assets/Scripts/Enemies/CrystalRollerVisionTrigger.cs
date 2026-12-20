using UnityEngine;

/// <summary>
/// Vision sensor kept outside the roller hierarchy. If the trigger stayed on the
/// roller root, sword/shockwave overlap queries would find its MobHealth through
/// the parent chain and damage the roller from many metres away.
/// </summary>
public sealed class CrystalRollerVisionTrigger : MonoBehaviour
{
    public CrystalRoller Owner { get; set; }

    private void OnTriggerEnter(Collider other)
    {
        if (Owner != null) Owner.HandleVisionEnter(other);
    }

    private void OnTriggerExit(Collider other)
    {
        if (Owner != null) Owner.HandleVisionExit(other);
    }
}
