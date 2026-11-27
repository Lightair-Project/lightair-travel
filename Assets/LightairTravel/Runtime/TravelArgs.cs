using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace LightairTravel
{
    /// <summary>Lightair Travel's own command-line options (Unity's `-force-*`, `-screen-*` still apply).</summary>
    public sealed class TravelArgs
    {
        public int Seed = 1;
        public float Duration;           // 0: run forever
        public int Fps = 60;
        public bool Lockstep;
        public string Quality = "medium";
        public float Painterly = 1f;
        public string StillsDir;
        public string TracePath;
        public string FramesLog;
        public string SummaryPath;
        public float Start;
        public string StartLeg;
        public bool Overlay;
        public bool SyncScene;
        public float BeepEvery = 2f;
        public bool Audio = true;
        public bool HudOn = true;
        public string ExportSounds;
        public float[] StillsAt = Array.Empty<float>();

        public static TravelArgs Parse(string[] argv)
        {
            var a = new TravelArgs();
            for (int i = 0; i < argv.Length; i++)
            {
                string key = argv[i];
                string Next() => i + 1 < argv.Length ? argv[++i] : "";
                switch (key)
                {
                    case "--seed": a.Seed = Int(Next(), a.Seed); break;
                    case "--duration": a.Duration = Mathf.Max(0f, Float(Next(), a.Duration)); break;
                    case "--fps": a.Fps = Mathf.Clamp(Int(Next(), a.Fps), 10, 1000); break;
                    case "--lockstep": a.Lockstep = true; break;
                    case "--quality": a.Quality = Next().ToLowerInvariant(); break;
                    case "--painterly": a.Painterly = Mathf.Clamp01(Float(Next(), a.Painterly)); break;
                    case "--stills": a.StillsDir = Next(); break;
                    case "--trace": a.TracePath = Next(); break;
                    case "--frames-log": a.FramesLog = Next(); break;
                    case "--summary": a.SummaryPath = Next(); break;
                    case "--start": a.Start = Mathf.Max(0f, Float(Next(), 0f)); break;
                    case "--leg": a.StartLeg = Next().ToLowerInvariant(); break;
                    case "--overlay": a.Overlay = true; break;
                    case "--scene": a.SyncScene = Next().ToLowerInvariant() == "sync"; break;
                    case "--beep-every": a.BeepEvery = Mathf.Max(0f, Float(Next(), a.BeepEvery)); break;
                    case "--no-audio": a.Audio = false; break;
                    case "--no-hud": a.HudOn = false; break;
                    case "--export-sounds": a.ExportSounds = Next(); break;
                    case "--stills-at":
                        var times = new List<float>();
                        foreach (var part in Next().Split(',', StringSplitOptions.RemoveEmptyEntries))
                            times.Add(Float(part, 0f));
                        times.Sort();
                        a.StillsAt = times.ToArray();
                        break;
                }
            }
            if (a.SyncScene) a.Overlay = true;
            if (a.Quality != "low" && a.Quality != "high")
                a.Quality = "medium";
            return a;
        }

        static int Int(string s, int fallback) =>
            int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

        static float Float(string s, float fallback) =>
            float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;

        public override string ToString() =>
            $"{(SyncScene ? "sync scene" : $"seed {Seed}")}, {(Duration > 0f ? $"duration {Duration}s" : "endless")}, fps {Fps}{(Lockstep ? " lockstep" : "")}, quality {Quality}, painterly {Painterly}{(Overlay ? $", overlay (beep every {BeepEvery}s{(Audio && !Lockstep ? "" : ", silent")})" : "")}";
    }
}
