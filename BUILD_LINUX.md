# Linux Standalone build

This project targets **Linux desktop x86_64** (`StandaloneLinux64`), not Embedded Linux, Linux Server, or ARM64.

## Important: restore Unity metadata first

The repository currently contains no tracked `*.meta` files, while Unity scenes and assets reference each other by GUID. `.gitignore` previously ignored all `.meta` files; that blanket ignore has been removed, but the original metadata still needs to be restored from the authoritative Unity project/backup before opening the project or building. Do **not** treat freshly regenerated `.meta` files as a replacement: new GUIDs can break references between scenes, prefabs, scripts, and other assets.

## Requirements

- Unity **6000.6.9f1**, matching `ProjectSettings/ProjectVersion.txt`.
- Unity Hub module **Linux Build Support (Mono)**. Install Linux IL2CPP support too if the project is later configured to use IL2CPP.
- All project packages resolved, with no Unity compilation errors.

The enabled scenes are read from `ProjectSettings/EditorBuildSettings.asset`; the build entry point checks that every scene path exists with exact case before starting.

## Build in the Editor

1. Open the project in the required Unity version and select **Phronesis → Build → Linux x86_64**.
2. The build is written to `Builds/Linux/Phronesis.x86_64` with the adjacent `Phronesis_Data` directory. `Builds/` is ignored by Git.

## Build from a Linux shell

```bash
UNITY_EDITOR=/path/to/Unity Tools/build-linux.sh
```

The script runs Unity in batch mode, explicitly selects `StandaloneLinux64`, and invokes the same checked build method as the Editor menu. It returns a non-zero result if the Linux module is missing, a scene is missing, or the build fails.

To launch the result:

```bash
cd Builds/Linux
chmod +x Phronesis.x86_64
./Phronesis.x86_64
```

Distribute the executable and the complete `Phronesis_Data` folder together. Linux graphics drivers and Unity's runtime system libraries must be available on the target machine.

## Portability audit notes

- No native `.so` plugins were found. The project does contain managed DLLs under `Assets/Plugins/NuGet`; their Unity plugin import settings should be checked in the Editor after the original `.meta` files are restored.
- Runtime save/photo paths use `Application.persistentDataPath`; the inspected `UnityEditor` calls in runtime scripts are guarded by `UNITY_EDITOR`.
- A Linux build was not run in this environment because the Unity Editor/CLI is unavailable. The missing original `.meta` files are a blocker to a reproducible clean-checkout build.
