#!/usr/bin/env bash
set -euo pipefail

PROJECT_ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
UNITY_EDITOR="${UNITY_EDITOR:-}"

if [[ -z "$UNITY_EDITOR" ]]; then
  echo "Set UNITY_EDITOR to the Unity 6000.6.9f1 executable, for example:" >&2
  echo "  UNITY_EDITOR=/path/to/Unity Tools/build-linux.sh" >&2
  exit 2
fi

if [[ ! -x "$UNITY_EDITOR" ]]; then
  echo "UNITY_EDITOR is not executable: $UNITY_EDITOR" >&2
  exit 2
fi

exec "$UNITY_EDITOR" \
  -batchmode \
  -quit \
  -nographics \
  -projectPath "$PROJECT_ROOT" \
  -buildTarget StandaloneLinux64 \
  -executeMethod Phronesis.Editor.LinuxBuild.BuildLinux64 \
  -logFile -
