# ACE Replay integration

Vendored from [JosepLleal/Replay-System-Tool](https://github.com/JosepLleal/Replay-System-Tool), upstream commit `ec17dcfc23efe68d9c939e06ad021bde11d7f64` (2022-06-29), under the included MIT license.

The upstream capture/playback core and manager prefab are kept here as a third-party dependency. Phronesis owns the archive, browser, replay controls and camera input in `Assets/Scripts/Replay/`.

## In-game use

- In `Prototype`, `PrototypeTestLvl`, and `GameTestScene`, press **F5** to start recording. Press **F5** again to stop and save the clip. Leaving a scene while recording also saves it; the pause menu has the same start/stop action.
- On the main menu, press **F5** to open the Phronesis replay browser. Select a clip to load its scene and play it through ACE Replay; the browser also lets you delete clips.
- The replay overlay has its own timeline, pause/step/speed controls, scene-camera selection, and free camera. **Esc** returns to the menu; **F5** hides or shows the controls. In free-camera mode use **WASD/arrows**, **Q/E** for height, **Shift** to move faster, **right mouse** to look, and the **scroll wheel** to zoom.
- Clips are compressed and stored under `Application.persistentDataPath/ACEReplays`. Capture samples every 0.05 seconds (20 Hz) and retains up to 2400 logical samples (about 120 seconds).

## Scope and limitations

ACE captures actor transforms, Animator state/parameters, Rigidbody velocities, audio and particle state; its manager applies the archived visual tracks during playback. This is not a deterministic restoration of HP, inventory, switches, quests or all other gameplay state. Saved tracks are rebound to actors by their scene-relative hierarchy path; actors that existed only as transient runtime spawns and are absent when the scene is loaded may not be available to an archived clip. The imported ACE package was authored for Unity 2020.3; this integration targets the project's Unity 6 / URP setup but has not been validated in Unity Play Mode in this environment.

Local compatibility changes: imported classes use the `ACEReplay` namespace; record samples include portable Animator state/parameter snapshots because Unity's native Animator recorder buffer cannot be serialized; buffer, UI, camera and destroyed-object paths are null-safe; scene cameras and Rigidbody/script states are restored on exit; and the project-owned camera controller uses unscaled time.
