using UnityEngine;
using UnityEngine.Rendering;

namespace LightairTravel
{
    /// <summary>
    /// A black hole at its root's origin, everything sized from the horizon radius: the lensing
    /// shell (TravelBlackHole.shader), gas spiralling in towards the disk, and two jets along
    /// its axis. The root can be tilted; the disk lies in its local y = 0 plane.
    /// </summary>
    public sealed class BlackHole
    {
        public readonly float Horizon, DiskInner, DiskOuter, Shell;
        public readonly Transform Root;
        readonly Material material;

        public BlackHole(Transform parent, float horizon, string quality, uint seed)
        {
            Horizon = horizon;
            DiskInner = horizon * 3f;
            DiskOuter = horizon * 14f;
            Shell = horizon * 32f;
            float k = horizon / 600f;   // effects below were tuned at horizon 600

            Root = Kit.Make("Black hole").transform;
            Root.SetParent(parent, false);

            material = new Material(Kit.Load("TravelBlackHole")) { name = "Black hole" };
            material.SetFloat("_Horizon", Horizon);
            material.SetFloat("_DiskInner", DiskInner);
            material.SetFloat("_DiskOuter", DiskOuter);
            material.SetFloat("_Shell", Shell);
            material.SetFloat("_Steps", quality switch { "low" => 90f, "high" => 200f, _ => 140f });
            var shell = Kit.Make("Lensing shell");
            shell.transform.SetParent(Root, false);
            shell.AddComponent<MeshFilter>().sharedMesh = PlanetMesher.Sphere(Shell * 1.06f, 24);
            var mr = shell.AddComponent<MeshRenderer>();
            mr.sharedMaterial = material;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;

            // Gas falling in: born on a wide ring, orbiting and sinking towards the disk.
            var infall = Kit.System("Infalling gas", Root, Kit.Particle(Kit.Shape.Dot, true, 1.3f), seed,
                ParticleSystemSimulationSpace.Local);
            infall.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            var main = infall.main;
            main.loop = true;
            main.duration = 9f;
            main.prewarm = true;
            main.maxParticles = 6000;
            main.startLifetime = new ParticleSystem.MinMaxCurve(6f, 9f);
            main.startSpeed = 0f;
            main.startSize = new ParticleSystem.MinMaxCurve(45f * k, 140f * k);
            var shape = infall.shape;
            shape.shapeType = ParticleSystemShapeType.Circle;
            shape.radius = 13500f * k;
            shape.radiusThickness = 0.35f;
            var vel = infall.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.Local;
            vel.orbitalZ = new ParticleSystem.MinMaxCurve(0.22f, 0.32f);
            vel.radial = new ParticleSystem.MinMaxCurve(-900f * k, -650f * k);
            var col = infall.colorOverLifetime;
            col.enabled = true;
            var g = new Gradient();
            g.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(0.45f, 0.15f, 0.6f), 0f),
                    new GradientColorKey(new Color(1f, 0.4f, 0.25f), 0.6f),
                    new GradientColorKey(new Color(1f, 0.9f, 0.7f), 1f),
                },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(0.8f, 0.15f), new GradientAlphaKey(0.8f, 0.85f), new GradientAlphaKey(0f, 1f) });
            col.color = g;
            var emission = infall.emission;
            emission.rateOverTime = quality switch { "low" => 200f, "high" => 520f, _ => 340f };
            infall.Play();

            // Jets along the axis, both ways.
            for (int i = 0; i < 2; i++)
            {
                var jet = Kit.System($"Jet {i}", Root, Kit.Particle(Kit.Shape.Dot, true, 1.6f), seed + 1 + (uint)i,
                    ParticleSystemSimulationSpace.Local);
                jet.transform.localRotation = Quaternion.LookRotation(i == 0 ? Vector3.up : Vector3.down);
                var jm = jet.main;
                jm.loop = true;
                jm.duration = 5f;
                jm.prewarm = true;
                jm.startLifetime = new ParticleSystem.MinMaxCurve(3f, 5f);
                jm.startSpeed = new ParticleSystem.MinMaxCurve(4500f * k, 6500f * k);
                jm.startSize = new ParticleSystem.MinMaxCurve(100f * k, 260f * k);
                var js = jet.shape;
                js.shapeType = ParticleSystemShapeType.Cone;
                js.angle = 3.5f;
                js.radius = 220f * k;
                var jc = jet.colorOverLifetime;
                jc.enabled = true;
                jc.color = Kit.Fade(new Color(0.85f, 0.95f, 1f), new Color(0.35f, 0.3f, 1f), 0.02f, 0.4f);
                var jsz = jet.sizeOverLifetime;
                jsz.enabled = true;
                jsz.size = new ParticleSystem.MinMaxCurve(1f, Kit.Curve(0f, 0.5f, 1f, 2.5f));
                var je = jet.emission;
                je.rateOverTime = 160f;
                jet.Play();
            }
        }
    }
}
