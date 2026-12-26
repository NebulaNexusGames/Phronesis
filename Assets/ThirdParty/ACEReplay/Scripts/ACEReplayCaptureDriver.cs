using UnityEngine;

namespace ACEReplay
{
    /// <summary>
    /// Runs ACE capture after gameplay and CharacterBody.LateUpdate have written
    /// the final state. This is deliberately separate from ReplayManager so its
    /// existing Update/LateUpdate playback ordering remains unchanged.
    /// All Unity API access stays on the main thread.
    /// </summary>
    [DefaultExecutionOrder(20000)]
    [DisallowMultipleComponent]
    public sealed class ACEReplayCaptureDriver : MonoBehaviour
    {
        private ReplayManager manager;

        public void Initialize(ReplayManager owner)
        {
            manager = owner;
        }

        private void LateUpdate()
        {
            if (manager == null || !manager.isActiveAndEnabled ||
                !manager.IsCaptureEnabled || manager.ReplayMode())
                return;
            manager.TickCapture();
        }
    }
}
