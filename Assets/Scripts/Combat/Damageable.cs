using UnityEngine;

public interface IDamageable
{
    void TakeDamage(int amount);
    void TakeDamage(int amount, Vector3 hitDirection);
}

/// <summary>
/// Marker for damage targets that poison cannot affect. Acid clouds skip a
/// carrier of this interface entirely, so the poison tick is never spent on it.
/// The boss implements it: its own acid throw must not melt its armour.
/// </summary>
public interface IPoisonImmune
{
}
