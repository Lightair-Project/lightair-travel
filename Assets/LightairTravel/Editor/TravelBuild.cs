using System;
using System.IO;
using LightairTravel;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace LightairTravel.EditorTools
{
    /// <summary>
    /// Project setup and builds, for batch mode:
    /// Unity -batchmode -quit -projectPath . -executeMethod LightairTravel.EditorTools.TravelBuild.Build -travelTarget mac|windows|all
    /// </summary>
    public static class TravelBuild
    {
        public const string ScenePath = "Assets/Scenes/Travel.unity";

        [MenuItem("Lightair Travel/Set Up Project")]
        public static void Setup()
        {
            EnsureScene();
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };

            PlayerSettings.companyName = "Lightair";
            PlayerSettings.productName = "Lightair Travel";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Standalone, "app.lightair.travel");
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultScreenWidth = 1280;
            PlayerSettings.defaultScreenHeight = 720;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.runInBackground = true;
            PlayerSettings.visibleInBackground = true;
            PlayerSettings.usePlayerLog = true;
            PlayerSettings.SplashScreen.show = false;

            // Ship every Windows graphics backend, so `-force-d3d11`, `-force-d3d12`, `-force-vulkan`
            // and `-force-glcore` can each be tested with one build.
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[]
            {
                GraphicsDeviceType.Direct3D11, GraphicsDeviceType.Direct3D12,
                GraphicsDeviceType.Vulkan, GraphicsDeviceType.OpenGLCore,
            });

            // Everything is drawn with materials made at runtime, so the build can't see which
            // shader variants instancing needs: keep them all (the asteroid belt is instanced).
            var graphics = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset")[0]);
            graphics.FindProperty("m_InstancingStripping").intValue = 2;   // keep all
            graphics.ApplyModifiedPropertiesWithoutUndo();

            // One app for Apple silicon and Intel Macs.
            EditorUserBuildSettings.SetPlatformSettings("Standalone", "OSXUniversal", "Architecture", "x64ARM64");

            AssetDatabase.SaveAssets();
        }

        static void EnsureScene()
        {
            if (File.Exists(ScenePath))
                return;
            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            new GameObject("Lightair Travel").AddComponent<TravelBootstrap>();
            EditorSceneManager.SaveScene(scene, ScenePath);
        }

        [MenuItem("Lightair Travel/Build macOS")]
        public static void BuildMacMenu() => BuildOne("mac");

        /// <summary>Batch-mode entry point. Exits with 1 when a build fails.</summary>
        public static void Build()
        {
            string target = Arg("-travelTarget") ?? "mac";
            bool ok = true;
            try
            {
                if (target == "mac" || target == "all") ok &= BuildOne("mac");
                if (target == "windows" || target == "all") ok &= BuildOne("windows");
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                ok = false;
            }
            if (Application.isBatchMode)
                EditorApplication.Exit(ok ? 0 : 1);
        }

        static bool BuildOne(string target)
        {
            Setup();
            BuildTarget buildTarget = target == "windows" ? BuildTarget.StandaloneWindows64 : BuildTarget.StandaloneOSX;
            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, buildTarget))
            {
                Debug.LogError($"Lightair Travel: the {target} build module isn't installed (Unity Hub → Installs → Add modules)");
                return false;
            }

            string location = target == "windows"
                ? "Builds/Windows/Lightair Travel.exe"
                : "Builds/macOS/Lightair Travel.app";
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = location,
                target = buildTarget,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.None,
            });
            var summary = report.summary;
            Debug.Log($"Lightair Travel: {target} build {summary.result}, {summary.totalErrors} errors, {summary.totalSize / (1024 * 1024)} MB, {summary.totalTime.TotalSeconds:0}s → {location}");
            return summary.result == BuildResult.Succeeded;
        }

        static string Arg(string name)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == name)
                    return args[i + 1];
            return null;
        }
    }
}
