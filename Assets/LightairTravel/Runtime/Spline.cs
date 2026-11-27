using UnityEngine;

namespace LightairTravel
{
    /// <summary>A smooth path through timed points (Hermite with Catmull-Rom tangents): position as a function of time.</summary>
    public sealed class Spline
    {
        readonly float[] times;
        readonly Vector3[] points;
        readonly Vector3[] tangents;

        public float Start => times[0];
        public float End => times[times.Length - 1];

        public Spline(float[] times, Vector3[] points)
        {
            this.times = times;
            this.points = points;
            int n = points.Length;
            tangents = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                int a = Mathf.Max(i - 1, 0), b = Mathf.Min(i + 1, n - 1);
                tangents[i] = (points[b] - points[a]) / Mathf.Max(times[b] - times[a], 1e-4f);
            }
        }

        public Vector3 At(float t)
        {
            if (t <= times[0])
                return points[0] + tangents[0] * (t - times[0]);
            int n = times.Length;
            if (t >= times[n - 1])
                return points[n - 1] + tangents[n - 1] * (t - times[n - 1]);
            int i = 0;
            while (t > times[i + 1]) i++;
            float h = times[i + 1] - times[i];
            float s = (t - times[i]) / h;
            float s2 = s * s, s3 = s2 * s;
            return (2 * s3 - 3 * s2 + 1) * points[i] + (s3 - 2 * s2 + s) * h * tangents[i]
                 + (-2 * s3 + 3 * s2) * points[i + 1] + (s3 - s2) * h * tangents[i + 1];
        }

        public Vector3 Velocity(float t) => (At(t + 0.01f) - At(t - 0.01f)) / 0.02f;
    }

    public static class Motion
    {
        static readonly float[] Offsets = { -2f, -1.5f, -1f, -0.5f, 0f, 0.5f, 1f, 1.5f, 2f };

        /// <summary>
        /// The path averaged over a short window (Gaussian, `sigma` seconds), which rounds off the
        /// corners where a spline's curvature jumps: no snaps in heading or banking.
        /// </summary>
        public static System.Func<float, Vector3> Smooth(System.Func<float, Vector3> path, float sigma)
        {
            var weights = new float[Offsets.Length];
            float sum = 0f;
            for (int i = 0; i < Offsets.Length; i++)
            {
                weights[i] = Mathf.Exp(-0.5f * Offsets[i] * Offsets[i]);
                sum += weights[i];
            }
            for (int i = 0; i < weights.Length; i++) weights[i] /= sum;
            return t =>
            {
                var p = Vector3.zero;
                for (int i = 0; i < Offsets.Length; i++)
                    p += path(t + Offsets[i] * sigma) * weights[i];
                return p;
            };
        }
    }

    /// <summary>A ship's pose: where it is, which way it points, how it's banked.</summary>
    public struct Pose
    {
        public Vector3 position;
        public Quaternion rotation;
        public Vector3 Forward => rotation * Vector3.forward;
        public Vector3 Up => rotation * Vector3.up;
        public Vector3 Right => rotation * Vector3.right;

        /// <summary>Faces along the path, up towards `upHint`, banked into the turn.</summary>
        public static Pose Along(System.Func<float, Vector3> path, float t, Vector3 upHint, float bankScale = 1f)
        {
            var p = path(t);
            var v = (path(t + 0.05f) - path(t - 0.05f)) / 0.1f;
            const float h = 0.35f;
            var a = (path(t + h) - 2f * p + path(t - h)) / (h * h);
            var forward = v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward;
            var right = Vector3.Cross(upHint, forward).normalized;
            // Bank into turns like an aircraft: lean by the sideways acceleration.
            float bank = Mathf.Atan(Vector3.Dot(a, right) / 160f) * bankScale;
            bank = Mathf.Clamp(bank, -0.9f, 0.9f);
            var rot = Quaternion.LookRotation(forward, upHint) * Quaternion.AngleAxis(-bank * Mathf.Rad2Deg, Vector3.forward);
            return new Pose { position = p, rotation = rot };
        }
    }
}
