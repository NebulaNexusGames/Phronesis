using UnityEngine;

/// <summary>
/// Physics settings shared by the authored walkable bridges. Characters use a
/// frictionless material to avoid sticking to walls; a bridge needs the opposite
/// behaviour on its top surface so a small authored slope does not make the
/// character slide when no movement input is held.
/// </summary>
public static class BridgePhysics
{
    private const string MaterialName = "BridgeWalkableFriction";
    private static PhysicsMaterial walkableMaterial;

    public static void MakeWalkable(Collider collider)
    {
        if (collider == null) return;

        PhysicsMaterial current = collider.sharedMaterial;
        if (current != null && current.name == MaterialName) return;

        if (walkableMaterial == null)
        {
            // Maximum lets this surface override the character's Minimum/no-stick
            // material instead of producing zero friction through that combination.
            walkableMaterial = new PhysicsMaterial(MaterialName)
            {
                dynamicFriction = 1f,
                staticFriction = 1f,
                bounciness = 0f,
                frictionCombine = PhysicsMaterialCombine.Maximum,
                bounceCombine = PhysicsMaterialCombine.Minimum
            };
        }
        collider.sharedMaterial = walkableMaterial;
    }
}
