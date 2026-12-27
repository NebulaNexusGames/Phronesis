# Stationary lighting bake

Unity **6000.6.9f1** is required. The bake is an Editor operation; it cannot be performed by the runtime scripts or by the Linux build script.

1. Save all scenes. Add `LightProbeGroup` coverage for players and mobs if the scene does not already have probes. Baked lights do not illuminate dynamic objects directly.
2. Open a scene and select **Phronesis → Lighting → Audit Current Scene**. Review the light, receiver, and probe counts in the Console.
3. Select **Phronesis → Lighting → Prepare Baked Lighting (Current Scene)** to inspect the prepared flags without baking, or select **Phronesis → Lighting → Bake Baked Lighting (Current Scene)** to prepare and bake asynchronously. The Editor remains responsive. Use **Phronesis → Lighting → Cancel Bake** or the progress-bar Cancel button to stop a job.
4. To process every top-level scene in `Assets/Scenes`, select **Phronesis → Lighting → Bake All Scenes**. Scenes are processed sequentially. The command refuses to run with unsaved scene changes, stops the queue on cancellation or failure, and restores the original scene.

Bakes are asynchronous and request cancellation automatically after 30 minutes. A cancelled or unsuccessful bake rolls back the prepared light/receiver flags, but partial lightmap assets are **not** deleted automatically; inspect `git status` before committing or cleaning generated files.

The editor preparation only considers active point, spot, and directional lights outside known dynamic hierarchies. Receivers must be mesh renderers with lightmap UVs and a lightmap-compatible shader. Dynamic characters, moving platforms, UI, cameras, and effects are excluded.

Unity generates the `LightingDataAsset`, lightmaps, and baked probes. A completion event is not visual or performance validation. Inspect the Console and Game view in every baked scene before playing. Test **High** graphics settings, check that players and mobs remain lit, and verify that off-camera mobs continue running. Generated lighting assets are required by the baked scenes and must be included in the build.
