using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace LightairTravel
{
    /// <summary>
    /// Sets up the camera, sun, sky and post-processing, builds the journey from the seed, then
    /// plays it and handles the command line: stills, looping, and quitting at the end.
    /// </summary>
    public sealed class TravelBootstrap : MonoBehaviour
    {
        TravelArgs args;
        Journey journey;
        Camera cam;
        PainterlyPass painterly;
        double startTime = -1.0;
        int nextStill;
        int quitInFrames = -1;
        GameObject warmup;
        TestOverlay overlay;
        Hud hud;
        SyncScene sync;
        long frame;
        int smooth;
        float settleTime;
        double startOffset;
        System.Text.StringBuilder framesLog;
        readonly List<float> frameMs = new List<float>();
        int warmupFrames = 3;
        StreamWriter trace;

        void Awake()
        {
            args = TravelArgs.Parse(Environment.GetCommandLineArgs());
            Debug.Log($"Lightair Travel: {args}");

            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = args.Fps;
            Application.runInBackground = true;
            if (args.Lockstep)
                Time.captureDeltaTime = 1f / args.Fps;

            float shadowDistance = args.Quality switch { "low" => 80f, "high" => 220f, _ => 150f };
            float brushRadius = args.Quality switch { "low" => 3f, "high" => 5f, _ => 4f };

            RenderSettings.skybox = new Material(Kit.Load("TravelSky")) { name = "Sky" };
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.fog = false;

            var sun = BuildSun();
            BuildCamera(shadowDistance);
            if (args.Overlay)
                overlay = new TestOverlay(args.Seed, args.BeepEvery, args.Audio && !args.Lockstep, cam.gameObject);
            if (args.SyncScene)
            {
                // Just the test pattern: no journey, no painting.
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.black;
                sync = new SyncScene(overlay);
                warmupFrames = 0;
                return;
            }

            if (args.Audio && !args.Lockstep)
                new AudioDirector(cam.gameObject, args.Seed, args.ExportSounds);
            else if (args.ExportSounds != null)
                Sounds.Export(Sounds.Render(args.Seed), args.ExportSounds);
            var profile = BuildVolume();
            journey = new Journey(transform, args, cam, sun, profile);
            startOffset = args.Start;
            if (args.StartLeg != null && Enum.TryParse<LegKind>(args.StartLeg, true, out var kind))
                startOffset += journey.StartOf(kind);
            if (args.HudOn)
                hud = new Hud(cam);
            overlay?.BringToFront();
            warmup = Warmup();
            journey.Apply(startOffset);   // builds the starting place now, before the clock runs

            if (args.Painterly > 0f)
            {
                var mat = new Material(Kit.Load("TravelPainterly"));
                mat.SetFloat("_Strength", args.Painterly);
                mat.SetFloat("_Sharpness", 6f);
                mat.SetFloat("_InkStrength", 0.5f * args.Painterly);
                mat.SetColor("_InkColor", new Color(0.23f, 0.16f, 0.32f));
                mat.SetFloat("_Grain", 0.06f * args.Painterly);
                painterly = new PainterlyPass(mat, brushRadius);
            }
        }

        void OnEnable() => RenderPipelineManager.beginCameraRendering += OnBeginCamera;
        void OnDisable() => RenderPipelineManager.beginCameraRendering -= OnBeginCamera;

        void OnBeginCamera(ScriptableRenderContext context, Camera camera)
        {
            if (camera == cam && painterly != null)
                camera.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(painterly);
        }

        void LateUpdate()
        {
            if (quitInFrames >= 0)
            {
                if (quitInFrames-- == 0)
                    Quit();
                return;
            }

            // First, draw a few frames with every shader in view, so none of them is compiled
            // in the middle of the journey (a stall the first time the black hole appears).
            if (warmupFrames > 0)
            {
                warmup.transform.SetPositionAndRotation(cam.transform.position + cam.transform.forward * 12f, cam.transform.rotation);
                if (--warmupFrames == 0) Destroy(warmup);
                return;
            }

            // Then wait for the game to settle (window shown, first frames drawn): the run starts
            // after 20 smooth frames in a row, or 5 s at most, so start-up isn't measured.
            if (startTime < 0.0)
            {
                settleTime += Time.unscaledDeltaTime;
                smooth = Time.unscaledDeltaTime < 1.5f / args.Fps || args.Lockstep ? smooth + 1 : 0;
                if (smooth < 20 && settleTime < 5f)
                {
                    journey?.Apply(startOffset);
                    sync?.Apply(0.0);
                    return;
                }
            }

            // Double-precision time: the journey runs for hours without losing smoothness.
            if (startTime < 0.0)
                startTime = Time.timeAsDouble;
            double elapsed = Time.timeAsDouble - startTime;
            double t = elapsed + startOffset;

            if (args.Duration > 0f && elapsed >= args.Duration)
            {
                WriteRunFiles();
                quitInFrames = 2;
                return;
            }

            var scriptWatch = System.Diagnostics.Stopwatch.StartNew();
            journey?.Apply(t);
            if (hud != null) hud.Apply(journey.Hud);
            AudioDirector.Instance?.Update(Time.unscaledDeltaTime);
            sync?.Apply(t);
            long wallMs = WallClockMs();
            overlay?.Apply(frame, t, wallMs);
            // The game's own record of what it showed, to tell its drops from the capture's.
            if (frame > 0) frameMs.Add(Time.unscaledDeltaTime * 1000f);
            if (args.FramesLog != null)
            {
                framesLog ??= new System.Text.StringBuilder("frame,game_time_s,wall_ms_of_day,frame_ms\n");
                framesLog.Append(frame).Append(',')
                    .Append(t.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture)).Append(',')
                    .Append(wallMs).Append(',')
                    .Append((Time.unscaledDeltaTime * 1000f).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)).Append('\n');
            }
            frame++;
            float scriptMs = (float)scriptWatch.Elapsed.TotalMilliseconds;

            if (args.TracePath != null)
            {
                trace ??= new StreamWriter(args.TracePath) { AutoFlush = false };
                var c = cam.transform;
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                var sp = journey != null ? journey.ShipPosition : Vector3.zero;
                trace.WriteLine(string.Format(ci, "{0:F4},{1:F3},{2:F3},{3:F3},{4:F5},{5:F5},{6:F5},{7:F5},{8:F5},{9:F5},{10:F2},{11:F3},{12:F3},{13:F3},{14:F2},{15:F2}",
                    t, c.position.x, c.position.y, c.position.z, c.forward.x, c.forward.y, c.forward.z, c.up.x, c.up.y, c.up.z, cam.fieldOfView,
                    sp.x, sp.y, sp.z, Time.unscaledDeltaTime * 1000f, scriptMs));
            }

            if (args.StillsDir != null && nextStill < args.StillsAt.Length && t >= args.StillsAt[nextStill])
            {
                Directory.CreateDirectory(args.StillsDir);
                string file = Path.Combine(args.StillsDir, $"travel-seed{args.Seed}-{args.StillsAt[nextStill]:0000.000}s.png");
                ScreenCapture.CaptureScreenshot(file);
                Debug.Log($"Lightair Travel: still {file}");
                nextStill++;
                if (nextStill == args.StillsAt.Length && args.Duration <= 0f)
                {
                    WriteRunFiles();
                    quitInFrames = 3;
                }
            }
        }

        void OnDestroy() => trace?.Dispose();

        void OnApplicationQuit() => WriteRunFiles();

        /// <summary>Milliseconds since midnight UTC (the clock in the barcode's second row).</summary>
        static long WallClockMs() => (long)DateTime.UtcNow.TimeOfDay.TotalMilliseconds;

        bool written;

        /// <summary>
        /// Writes the frame log and a summary of the game's own frame pacing. A run is only
        /// valid as a test of capture if the game itself kept up: at most 0.5% of frames late
        /// (over 1.5 frame times) and the 99th percentile within 1.25 frame times.
        /// </summary>
        void WriteRunFiles()
        {
            if (written) return;
            written = true;
            if (args.FramesLog != null && framesLog != null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args.FramesLog)));
                File.WriteAllText(args.FramesLog, framesLog.ToString());
            }
            if (args.SummaryPath == null) return;
            var sorted = new List<float>(frameMs);
            sorted.Sort();
            float target = 1000f / args.Fps;
            float P(float q) => sorted.Count == 0 ? 0f : sorted[Mathf.Clamp((int)(q * sorted.Count), 0, sorted.Count - 1)];
            int late = 0;
            foreach (float ms in frameMs) if (ms > target * 1.5f) late++;
            float lateShare = frameMs.Count == 0 ? 0f : late / (float)frameMs.Count;
            bool valid = args.Lockstep || (lateShare <= 0.005f && P(0.99f) <= target * 1.25f);
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            string json = string.Format(ci,
                "{{\n  \"frames\": {0},\n  \"target_fps\": {1},\n  \"target_ms\": {2:0.000},\n  \"median_ms\": {3:0.000},\n  \"p95_ms\": {4:0.000},\n  \"p99_ms\": {5:0.000},\n  \"max_ms\": {6:0.000},\n  \"late_frames\": {7},\n  \"late_share\": {8:0.00000},\n  \"lockstep\": {9},\n  \"valid\": {10},\n  \"seed\": {11},\n  \"quality\": \"{12}\",\n  \"resolution\": \"{13}x{14}\",\n  \"graphics\": \"{15}\",\n  \"gpu\": \"{16}\",\n  \"os\": \"{17}\"\n}}\n",
                frame, args.Fps, target, P(0.5f), P(0.95f), P(0.99f), sorted.Count == 0 ? 0f : sorted[sorted.Count - 1], late, lateShare,
                args.Lockstep ? "true" : "false", valid ? "true" : "false", args.Seed, args.Quality, Screen.width, Screen.height,
                SystemInfo.graphicsDeviceType, SystemInfo.graphicsDeviceName.Replace("\"", "'"), SystemInfo.operatingSystem.Replace("\"", "'"));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args.SummaryPath)));
            File.WriteAllText(args.SummaryPath, json);
        }

        static void Quit()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        static GameObject Warmup()
        {
            var root = new GameObject("Shader warm-up");
            var look = TravelLook.FromSeed(1);
            var mats = new List<Material>
            {
                Materials.Terrain(look), Kit.Solid(look), Materials.Ocean(look),
                new Material(Kit.Load("TravelAtmosphere")), new Material(Kit.Load("TravelBlackHole")),
                new Material(Kit.Load("TravelWarp")), new Material(Kit.Load("TravelBeam")), new Material(Kit.Load("TravelShield")),
                new Material(Kit.Load("TravelClouds")),
                Kit.Particle(Kit.Shape.Dot, true), Kit.Particle(Kit.Shape.Dot, false), Kit.Glow(Color.white, 1f),
            };
            var sphere = PlanetMesher.Sphere(1f, 6);
            sphere.RecalculateNormals();
            for (int i = 0; i < mats.Count; i++)
            {
                var go = new GameObject(mats[i].shader.name);
                go.transform.SetParent(root.transform, false);
                go.transform.localPosition = new Vector3((i - mats.Count * 0.5f) * 1.2f, 0f, 0f);
                go.transform.localScale = Vector3.one * 0.5f;
                go.AddComponent<MeshFilter>().sharedMesh = sphere;
                go.AddComponent<MeshRenderer>().sharedMaterial = mats[i];
            }
            return root;
        }

        static Light BuildSun()
        {
            var go = new GameObject("Sun");
            var light = go.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.6f;
            light.shadows = LightShadows.Soft;
            light.shadowStrength = 1f;
            RenderSettings.sun = light;
            return light;
        }

        void BuildCamera(float shadowDistance)
        {
            var go = new GameObject("Travel Camera") { tag = "MainCamera" };
            cam = go.AddComponent<Camera>();
            cam.nearClipPlane = 0.5f;
            cam.farClipPlane = 150000f;
            cam.fieldOfView = 58f;
            cam.allowHDR = true;
            cam.clearFlags = CameraClearFlags.Skybox;
            go.AddComponent<AudioListener>();

            var data = cam.GetUniversalAdditionalCameraData();
            data.renderPostProcessing = true;
            data.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;

            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
            {
                urp.shadowDistance = shadowDistance;
            }
        }

        static VolumeProfile BuildVolume()
        {
            var go = new GameObject("Post-processing");
            var volume = go.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 10f;
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();

            var bloom = profile.Add<Bloom>(true);
            bloom.intensity.Override(0.45f);
            bloom.threshold.Override(1.1f);
            bloom.scatter.Override(0.72f);

            var tonemap = profile.Add<Tonemapping>(true);
            tonemap.mode.Override(TonemappingMode.Neutral);

            var grade = profile.Add<ColorAdjustments>(true);
            grade.saturation.Override(14f);
            grade.contrast.Override(8f);
            grade.postExposure.Override(0f);

            var vignette = profile.Add<Vignette>(true);
            vignette.intensity.Override(0.22f);
            vignette.smoothness.Override(0.5f);

            var aberration = profile.Add<ChromaticAberration>(true);
            aberration.intensity.Override(0.12f);

            var lens = profile.Add<LensDistortion>(true);
            lens.intensity.Override(0f);

            volume.sharedProfile = profile;
            return profile;
        }
    }
}
