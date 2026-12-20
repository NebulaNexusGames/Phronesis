using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Small helpers that make every runtime panel usable from the keyboard.
/// The UI input module already handles navigation/submit/cancel; these helpers
/// only make sure something sensible is selected the moment a panel opens.
/// </summary>
public static class UiNavigation
{
    /// <summary>Selects <paramref name="target"/> if it is alive and visible.</summary>
    public static void Select(GameObject target)
    {
        if (target == null || !target.activeInHierarchy) return;

        EventSystem events = EventSystem.current;
        if (events == null) return;
        if (events.currentSelectedGameObject == target) return;

        // Clearing first makes the EventSystem update its navigation state when
        // the previous selection belonged to a panel that was just hidden.
        events.SetSelectedGameObject(null);
        events.SetSelectedGameObject(target);
    }

    /// <summary>Selects the first usable button (or control) under a panel.</summary>
    public static GameObject SelectFirstIn(GameObject root)
    {
        if (root == null) return null;

        Selectable[] selectables = root.GetComponentsInChildren<Selectable>(false);
        Selectable best = null;

        for (int i = 0; i < selectables.Length; i++)
        {
            Selectable selectable = selectables[i];
            if (selectable == null || !selectable.IsActive() || !selectable.IsInteractable()) continue;
            if (selectable.navigation.mode == Navigation.Mode.None) continue;

            // Buttons are the primary navigation targets; sliders and scrollbars
            // are only used when a panel has no button at all.
            if (selectable is Button)
            {
                best = selectable;
                break;
            }
            if (best == null) best = selectable;
        }

        if (best != null) Select(best.gameObject);
        return best != null ? best.gameObject : null;
    }
}
