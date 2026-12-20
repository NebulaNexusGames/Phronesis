#if UNITY_EDITOR
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Phronesis.Editor
{
    /// <summary>
    /// Reproducible Linux Standalone x86_64 build entry point. Uses the enabled
    /// scenes from EditorBuildSettings, so the GUI and batch-mode builds match.
    /// </summary>
    public static class LinuxBuild
    {
        private const BuildTarget Target = BuildTarget.StandaloneLinux64;
        private const string OutputDirectory = "Builds/Linux";
        private const string PlayerFileName = "Phronesis.x86_64";

        [MenuItem("Phronesis/Build/Linux x86_64")]
        public static void BuildLinux64()
        {
            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, Target))
            {
                throw new BuildFailedException(
                    "Linux Build Support is not installed for this Unity Editor. " +
                    "Install the Standalone Linux Build Support module for Unity 6000.6.9f1.");
            }

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string[] scenes = EditorBuildSettings.scenes
                .Where(scene => scene.enabled && !string.IsNullOrWhiteSpace(scene.path))
                .Select(scene => scene.path)
                .ToArray();

            if (scenes.Length == 0)
                throw new BuildFailedException("No enabled scenes are listed in EditorBuildSettings.");

            string[] missingScenes = scenes
                .Where(scene => !HasExactCasePath(projectRoot, scene))
                .ToArray();
            if (missingScenes.Length > 0)
            {
                throw new BuildFailedException(
                    "Build scenes are missing (paths are checked case-sensitively):\n" +
                    string.Join("\n", missingScenes));
            }

            string outputDirectory = Path.Combine(projectRoot, OutputDirectory);
            Directory.CreateDirectory(outputDirectory);

            BuildPlayerOptions options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = Path.Combine(outputDirectory, PlayerFileName),
                target = Target,
                options = BuildOptions.None
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            BuildSummary summary = report.summary;
            if (summary.result != BuildResult.Succeeded)
            {
                throw new BuildFailedException(
                    $"Linux build failed: {summary.result}. See the Editor log for details.");
            }

            double sizeMiB = summary.totalSize / (1024.0 * 1024.0);
            Debug.Log(
                $"Linux x86_64 build succeeded: {options.locationPathName} " +
                $"({sizeMiB:F1} MiB, {summary.totalTime}). " +
                "Distribute the executable together with the adjacent Phronesis_Data directory.");
        }

        private static bool HasExactCasePath(string projectRoot, string relativePath)
        {
            string[] segments = relativePath.Replace('\\', '/').Split('/');
            string current = projectRoot;

            foreach (string segment in segments)
            {
                if (string.IsNullOrEmpty(segment)) continue;
                if (!Directory.Exists(current)) return false;

                string exactName = Directory.EnumerateFileSystemEntries(current)
                    .Select(Path.GetFileName)
                    .FirstOrDefault(name => string.Equals(name, segment, System.StringComparison.Ordinal));
                if (exactName == null) return false;

                current = Path.Combine(current, exactName);
            }

            return File.Exists(current);
        }
    }
}
#endif
