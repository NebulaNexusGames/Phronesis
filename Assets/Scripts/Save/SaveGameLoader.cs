using UnityEngine;

/// <summary>
/// Applies the save loaded from the main menu to the freshly opened gameplay
/// scene: wallet, inventory and respawn position. Runs after the player and the
/// inventory have finished their own Awake/Start.
/// </summary>
[DefaultExecutionOrder(1000)]
public sealed class SaveGameLoader : MonoBehaviour
{
    private void Start()
    {
        // The death walk is not gameplay: applying the save there would teleport
        // the party back to a level respawn point and rebuild dead mobs.
        UnityEngine.SceneManagement.Scene activeScene =
            UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (activeScene.name == DeathFlow.DeathScene) return;

        // A replay must begin from the authored scene, not the player's current
        // save slot (which may hide mobs, merge party members, or move the party).
        if (ACEReplayArchive.HasPendingReplayFor(activeScene.name)) return;

        if (!SaveSystem.HasActiveSave) return;
        SaveSystem.ApplyToScene();
    }
}
