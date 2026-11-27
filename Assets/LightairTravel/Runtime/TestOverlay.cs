using UnityEngine;
using UnityEngine.UI;

namespace LightairTravel
{
    /// <summary>
    /// What a script reads back from a recording to measure it. Drawn on a screen-space overlay,
    /// after all post-processing, in plain black and white so it survives heavy compression:
    ///
    /// - A barcode strip across the top edge (the cockpit display's "telemetry bus"): 32 equal
    ///   cells, lit (bright cyan) = 1, dark = 0. 0 lit, 1 dark (start marker); 2–25 the frame
    ///   number in 24 bits, most significant first; 26 the frame number's lowest bit again
    ///   (odd/even, for quick duplicate checks); 27–29 lit while a flash is on; 30 dark, 31 lit
    ///   (end marker).
    /// - A second row under it, the same height: 0 lit, 1 dark; 2–28 the wall clock in
    ///   milliseconds since midnight UTC, 27 bits, most significant first; 29 its lowest bit
    ///   again; 30 dark, 31 lit. Compared with when a frame arrives somewhere, it gives delay.
    /// - A telemetry readout under them (frame, time, seed) for people.
    /// - A flash: the sync lamp (top right) and the flash cells light for
    ///   `FlashLength` seconds every `interval` seconds, with a 1 kHz beep scheduled on the audio
    ///   clock to start at the same moment.
    /// </summary>
    public sealed class TestOverlay
    {
        public const int Blocks = 32;
        public const float FlashLength = 0.1f;
        public const float BeepHz = 1000f;

        readonly Image[] blocks = new Image[Blocks];
        readonly Image[] clock = new Image[Blocks];
        readonly Image corner;
        readonly Image labelBack;
        readonly Image stripBack;
        readonly Image lampPanel;
        readonly Text label;
        readonly int seed;
        readonly float interval;
        readonly AudioSource[] voices;
        readonly AudioClip beep;
        double dspAtZero = double.NaN;
        int nextBeep;
        int voice;
        public readonly RectTransform Canvas;

        public TestOverlay(int seed, float interval, bool audio, GameObject audioHost)
        {
            this.seed = seed;
            this.interval = interval;
            Canvas = HudKit.Canvas;

            // The telemetry bus: the barcode, styled as part of the cockpit display (cyan cells
            // on a dark strip: still black and white enough for the analyzer).
            const float strip = 1f / 22f;
            stripBack = HudKit.Rect("Telemetry bus", new Vector2(0f, 1f - strip * 2f), Vector2.one, HudKit.Off);
            for (int i = 0; i < Blocks; i++)
            {
                blocks[i] = HudKit.Rect($"Cell {i}", new Vector2(i / (float)Blocks, 1f - strip), new Vector2((i + 1) / (float)Blocks, 1f), HudKit.Off);
                blocks[i].rectTransform.offsetMin = new Vector2(2f, 3f);
                blocks[i].rectTransform.offsetMax = new Vector2(-2f, -3f);
                clock[i] = HudKit.Rect($"Clock cell {i}", new Vector2(i / (float)Blocks, 1f - strip * 2f), new Vector2((i + 1) / (float)Blocks, 1f - strip), HudKit.Off);
                clock[i].rectTransform.offsetMin = new Vector2(2f, 3f);
                clock[i].rectTransform.offsetMax = new Vector2(-2f, -3f);
            }

            // Telemetry readout under it, left.
            labelBack = HudKit.Box("Telemetry", new Vector2(0f, 1f), new Vector2(330f, -1080f * strip * 2f - 30f), new Vector2(620f, 40f), HudKit.Panel);
            HudKit.Corners(labelBack.transform, HudKit.Cyan, 10f, 2f);
            label = HudKit.Label("Text", labelBack.transform, TextAnchor.MiddleLeft, 20, HudKit.Cyan);

            // Sync lamp, right.
            var lamp = HudKit.Box("Sync", new Vector2(1f, 1f), new Vector2(-100f, -1080f * strip * 2f - 30f), new Vector2(160f, 40f), HudKit.Panel);
            HudKit.Corners(lamp.transform, HudKit.Cyan, 10f, 2f);
            var lampText = HudKit.Label("Text", lamp.transform, TextAnchor.MiddleLeft, 20, HudKit.Cyan);
            lampText.text = "SYNC";
            corner = HudKit.Box("Lamp", new Vector2(1f, 0.5f), new Vector2(-30f, 0f), new Vector2(26f, 26f), HudKit.Off, lamp.transform);
            lampPanel = lamp;

            if (audio)
            {
                beep = Beep();
                voices = new AudioSource[2];
                for (int i = 0; i < voices.Length; i++)
                {
                    voices[i] = audioHost.AddComponent<AudioSource>();
                    voices[i].playOnAwake = false;
                    voices[i].clip = beep;
                }
            }
        }

        public Image Rect(string name, Vector2 min, Vector2 max) => HudKit.Rect(name, min, max, Color.white);

        static AudioClip Beep()
        {
            int rate = AudioSettings.outputSampleRate > 0 ? AudioSettings.outputSampleRate : 48000;
            int n = Mathf.RoundToInt(rate * FlashLength);
            var data = new float[n];
            int fade = rate / 200;   // 5 ms ramps, no clicks
            for (int i = 0; i < n; i++)
            {
                float env = Mathf.Min(1f, Mathf.Min(i, n - 1 - i) / (float)fade);
                data[i] = 0.22f * env * Mathf.Sin(2f * Mathf.PI * BeepHz * i / rate);
            }
            var clip = AudioClip.Create("Beep", n, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        public bool FlashOn(double t) => interval > 0f && t >= -1e-6 && (t + 1e-6) % interval < FlashLength;   // the epsilon: frames landing exactly on a beep

        /// <summary>Updates the overlay for frame `frame` at time `t` (seconds since the start).</summary>
        public void Apply(long frame, double t, long wallMs)
        {
            // Second row: the wall clock, milliseconds since midnight UTC, for measuring delay.
            SetClock(0, true);
            SetClock(1, false);
            for (int b = 0; b < 27; b++)
                SetClock(2 + b, ((wallMs >> (26 - b)) & 1) == 1);
            SetClock(29, (wallMs & 1) == 1);
            SetClock(30, false);
            SetClock(31, true);

            bool flash = FlashOn(t);
            Set(0, true);
            Set(1, false);
            for (int b = 0; b < 24; b++)
                Set(2 + b, ((frame >> (23 - b)) & 1) == 1);
            Set(26, (frame & 1) == 1);
            Set(27, flash);
            Set(28, flash);
            Set(29, flash);
            Set(30, false);
            Set(31, true);
            corner.color = flash ? Color.white : HudKit.Off;
            int minutes = (int)(t / 60.0);
            label.text = $"TELEMETRY   F {frame:0000000}   T+{minutes:00}:{t - minutes * 60.0:00.000}   SEED {seed}";

            // Beeps go on the audio clock a little ahead, to start exactly when the flash does.
            if (voices != null && interval > 0f)
            {
                if (double.IsNaN(dspAtZero))
                {
                    dspAtZero = AudioSettings.dspTime - t;
                    nextBeep = Mathf.CeilToInt((float)(t / interval));
                }
                while (nextBeep * (double)interval < t + 0.4)
                {
                    double at = dspAtZero + nextBeep * (double)interval;
                    if (at > AudioSettings.dspTime + 0.01)
                    {
                        voices[voice].PlayScheduled(at);
                        voice = (voice + 1) % voices.Length;
                    }
                    nextBeep++;
                }
            }
        }

        void Set(int i, bool on) => blocks[i].color = on ? HudKit.Cyan : HudKit.Off;

        void SetClock(int i, bool on) => clock[i].color = on ? HudKit.Cyan : HudKit.Off;

        /// <summary>Puts the barcode, corner and label above anything added later.</summary>
        public void BringToFront()
        {
            stripBack.transform.SetAsLastSibling();
            foreach (var b in blocks) b.transform.SetAsLastSibling();
            foreach (var b in clock) b.transform.SetAsLastSibling();
            lampPanel.transform.SetAsLastSibling();
            labelBack.transform.SetAsLastSibling();
        }
    }

    /// <summary>
    /// `--scene sync`: a plain test pattern instead of the journey, for measuring capture alone:
    /// the overlay, a bar sweeping across the screen once a second, colour bars, a grey ramp in
    /// 16 steps over a smooth one, and the whole screen flashing white with each beep.
    /// </summary>
    public sealed class SyncScene
    {
        readonly RectTransform sweep;
        readonly Image full;
        readonly TestOverlay overlay;

        public SyncScene(TestOverlay overlay)
        {
            this.overlay = overlay;
            var bg = overlay.Rect("Background", Vector2.zero, Vector2.one);
            bg.color = new Color(0.08f, 0.08f, 0.1f);
            bg.transform.SetAsFirstSibling();

            Color[] bars =
            {
                new Color(0.75f, 0.75f, 0.75f), new Color(0.75f, 0.75f, 0f), new Color(0f, 0.75f, 0.75f), new Color(0f, 0.75f, 0f),
                new Color(0.75f, 0f, 0.75f), new Color(0.75f, 0f, 0f), new Color(0f, 0f, 0.75f), Color.black,
            };
            for (int i = 0; i < bars.Length; i++)
            {
                var bar = overlay.Rect($"Colour bar {i}", new Vector2(i / 8f, 0.42f), new Vector2((i + 1) / 8f, 0.78f));
                bar.color = bars[i];
            }

            var ramp = new Texture2D(256, 1, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (int x = 0; x < 256; x++) ramp.SetPixel(x, 0, new Color(x / 255f, x / 255f, x / 255f));
            ramp.Apply();
            var smooth = new GameObject("Smooth ramp");
            smooth.transform.SetParent(overlay.Canvas, false);
            var raw = smooth.AddComponent<RawImage>();
            raw.texture = ramp;
            var srt = smooth.GetComponent<RectTransform>();
            srt.anchorMin = new Vector2(0f, 0.12f);
            srt.anchorMax = new Vector2(1f, 0.24f);
            srt.offsetMin = srt.offsetMax = Vector2.zero;
            for (int i = 0; i < 16; i++)
            {
                var step = overlay.Rect($"Grey step {i}", new Vector2(i / 16f, 0.25f), new Vector2((i + 1) / 16f, 0.38f));
                step.color = new Color(i / 15f, i / 15f, i / 15f);
            }

            var bar2 = overlay.Rect("Sweep", new Vector2(0f, 0f), new Vector2(0f, 0.9f));
            sweep = bar2.rectTransform;
            bar2.color = Color.white;

            full = overlay.Rect("Full-screen flash", Vector2.zero, new Vector2(1f, 1f - 2f / 22f));
            full.color = Color.clear;
            overlay.BringToFront();
        }

        public void Apply(double t)
        {
            float x = (float)(t % 1.0);
            sweep.anchorMin = new Vector2(x, 0f);
            sweep.anchorMax = new Vector2(x + 0.006f, 0.9f);
            full.color = overlay.FlashOn(t) ? Color.white : Color.clear;
        }
    }
}
