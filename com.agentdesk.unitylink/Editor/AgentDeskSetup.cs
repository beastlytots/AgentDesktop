using System;
using System.IO;
using System.Linq;
using AgentDesk.UI;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace AgentDesk.EditorTools
{
    /// <summary>Menu: Tools > K-Link. Creates the app scene, applies desktop player settings, builds the .exe.</summary>
    public static class AgentDeskSetup
    {
        public const string SceneFolder = "Assets/AgentDesk";
        public const string ScenePath = SceneFolder + "/AgentDesk.unity";

        [MenuItem("Tools/K-Link/1. Create App Scene", priority = 1)]
        public static void CreateScene()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            CreateSceneSilently();
            EditorUtility.DisplayDialog(AppInfo.Name,
                $"Scene created at {ScenePath} and added to Build Settings.\n\nPress Play to try the app in the Editor, or use Tools > K-Link > 3. Build Windows exe.",
                "OK");
        }

        static void CreateSceneSilently()
        {
            Directory.CreateDirectory(SceneFolder);
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var cam = new GameObject("Camera").AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color32(0x1B, 0x1C, 0x20, 0xFF);
            cam.cullingMask = 0;
            cam.tag = "MainCamera";

            new GameObject(AppInfo.Name).AddComponent<AgentDeskApp>();

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.Refresh();

            var scenes = EditorBuildSettings.scenes.Where(s => s.path != ScenePath).ToList();
            scenes.Insert(0, new EditorBuildSettingsScene(ScenePath, true));
            EditorBuildSettings.scenes = scenes.ToArray();
        }

        [MenuItem("Tools/K-Link/2. Apply Desktop Player Settings", priority = 2)]
        public static void ApplyPlayerSettings()
        {
            PlayerSettings.productName = AppInfo.Name;
            // Fixed company name => fixed data folder (%USERPROFILE%\AppData\LocalLow\K-Link\K-Link),
            // which the MCP for Unity connector uses as its default location.
            PlayerSettings.companyName = AppInfo.Name;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultScreenWidth = 1400;
            PlayerSettings.defaultScreenHeight = 900;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.runInBackground = true;
            PlayerSettings.visibleInBackground = true;
            PlayerSettings.allowFullscreenSwitch = true;
            PlayerSettings.usePlayerLog = true;
            PlayerSettings.SplashScreen.show = false;

            var standalone = NamedBuildTarget.Standalone;
            // Mono: System.Diagnostics.Process (stdio MCP servers) and HttpClient streaming work reliably.
            PlayerSettings.SetScriptingBackend(standalone, ScriptingImplementation.Mono2x);
            PlayerSettings.SetApiCompatibilityLevel(standalone, ApiCompatibilityLevel.NET_Standard);
            // Newtonsoft uses reflection on our settings/conversation classes: don't strip them.
            PlayerSettings.SetManagedStrippingLevel(standalone, ManagedStrippingLevel.Disabled);

            Debug.Log("[AgentDesk] Desktop player settings applied (windowed 1400x900, resizable, run in background, Mono, no stripping).");
        }

        [MenuItem("Tools/K-Link/3. Build Windows exe", priority = 3)]
        public static void BuildInteractive()
        {
            var folder = EditorUtility.SaveFolderPanel("Choose a folder for the " + AppInfo.Name + " build", Path.GetFullPath("Builds"), AppInfo.ExeName);
            if (string.IsNullOrEmpty(folder)) return;
            var exe = Build(folder);
            if (exe != null) EditorUtility.RevealInFinder(exe);
        }

        [MenuItem("Tools/K-Link/Open Settings Folder", priority = 20)]
        public static void OpenSettingsFolder()
        {
            Directory.CreateDirectory(AppSettings.DataFolder);
            EditorUtility.RevealInFinder(AppSettings.FilePath);
        }

        /// <summary>
        /// Command line:
        /// Unity.exe -batchmode -quit -projectPath &lt;path&gt; -executeMethod AgentDesk.EditorTools.AgentDeskSetup.BuildFromCommandLine -agentdeskOut &lt;folder&gt;
        /// </summary>
        public static void BuildFromCommandLine()
        {
            var args = Environment.GetCommandLineArgs();
            var i = Array.IndexOf(args, "-agentdeskOut");
            var folder = i >= 0 && i + 1 < args.Length ? args[i + 1] : Path.GetFullPath("Builds/" + AppInfo.ExeName);
            var exe = Build(folder);
            if (Application.isBatchMode) EditorApplication.Exit(exe != null ? 0 : 1);
        }

        public static string Build(string folder)
        {
            if (!File.Exists(ScenePath)) CreateSceneSilently();
            ApplyPlayerSettings();

            Directory.CreateDirectory(folder);
            var exe = Path.Combine(folder, AppInfo.ExeName + ".exe");
            var options = new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = exe,
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.None
            };

            var report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result == BuildResult.Succeeded)
            {
                Debug.Log($"[AgentDesk] Build succeeded: {exe} ({report.summary.totalSize / (1024 * 1024)} MB)");
                return exe;
            }
            Debug.LogError($"[AgentDesk] Build failed: {report.summary.result}, {report.summary.totalErrors} error(s). See the Console.");
            return null;
        }
    }
}
