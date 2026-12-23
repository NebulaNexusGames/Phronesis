# ACE Replay integration

Vendored from [JosepLleal/Replay-System-Tool](https://github.com/JosepLleal/Replay-System-Tool), upstream commit `ec17dcfc23efe68d9c939e06ad021bde11d7f64` (2022-06-29), under the included MIT license.

The upstream code and UI prefab are kept here as a third-party dependency. The runtime integration for Phronesis lives in `Assets/Scripts/Replay/ACEReplayIntegration.cs`.

## In-game use

- In `Prototype`, `PrototypeTestLvl`, and `GameTestScene`, ACE continuously keeps a rolling in-memory transform/animation/audio/particle buffer.
- Press **F5** during gameplay to enter/exit ACE's replay viewer, or use **Pause → ACE Replay (F5)** once the buffer has at least two frames. The viewer provides pause/play, speed, frame stepping, timeline scrubbing and camera selection.
- ACE replaces the former project-specific F5 recording/browser. Its replay is an in-memory visual buffer, not a saved replay file; the buffer is cleared when leaving a supported gameplay scene.

## Scope and limitations

ACE records selected persistent gameplay actors, their child animators and audio/particle objects. It does not capture game-specific values such as HP, inventory, switches, quest state or all projectile/pickup lifetimes, so it should be treated as a visual replay rather than a deterministic restoration of the full world. The upstream package was authored for Unity 2020.3; this integration targets the project's Unity 6 / URP setup but has not been validated in Unity Play Mode in this environment.

Local compatibility changes: the imported classes are namespaced as `ACEReplay` to avoid colliding with Phronesis's existing `ReplayManager`; buffer, UI, camera, and destroyed-object paths are null-safe; scene cameras, recorded GameObject activity, script enabled states, and Rigidbody kinematic states are restored on exit; the global FPS cap is not forced; and the free camera uses unscaled delta time.
