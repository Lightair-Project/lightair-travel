using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using static Unity.Mathematics.math;

namespace LightairTravel
{
    /// <summary>
    /// Builds a planet as a cube-sphere: six faces, each a quadtree of chunks. Chunks are split
    /// finer the closer they are to where the camera will go (the flight path), so the ground
    /// under a low flight is detailed while the far side stays coarse. Every chunk hangs a short
    /// skirt below its edges to hide the cracks between neighbours of different detail.
    /// Terrain and ocean chunks are generated in parallel Burst jobs.
    /// </summary>
    public static class PlanetMesher
    {
        static readonly float3[] FaceNormals =
        {
            new float3(0, 1, 0), new float3(0, -1, 0), new float3(-1, 0, 0),
            new float3(1, 0, 0), new float3(0, 0, 1), new float3(0, 0, -1),
        };

        public const int Res = 33;   // vertices along a chunk's edge

        [BurstCompile]
        struct ChunkJob : IJob
        {
            public float3 faceNormal, axisA, axisB;
            public float2 uvMin;
            public float uvSize;
            public int res;
            public bool ocean;
            public float skirt;
            public PlanetShape shape;
            public PlanetPalette palette;

            public NativeArray<float3> positions;   // res*res grid, then 4*res skirt vertices
            public NativeArray<float3> normals;
            public NativeArray<float4> colors;
            public NativeArray<float> minMax;       // lowest and highest ground height in the chunk

            public void Execute()
            {
                int border = res + 2;
                var dirs = new NativeArray<float3>(border * border, Allocator.Temp);
                var points = new NativeArray<float3>(border * border, Allocator.Temp);
                var heights = new NativeArray<float>(border * border, Allocator.Temp);
                float step = uvSize / (res - 1);

                for (int y = 0; y < border; y++)
                for (int x = 0; x < border; x++)
                {
                    float2 uv = uvMin + float2(x - 1, y - 1) * step;
                    float3 cube = faceNormal + (uv.x * 2f - 1f) * axisA + (uv.y * 2f - 1f) * axisB;
                    float3 dir = PlanetNoise.CubeToSphere(cube);
                    float h = PlanetNoise.Height(dir, shape);
                    int i = y * border + x;
                    dirs[i] = dir;
                    heights[i] = h;
                    points[i] = dir * (shape.radius + (ocean ? 0f : h));
                }

                float lo = float.MaxValue, hi = float.MinValue;
                for (int y = 0; y < res; y++)
                for (int x = 0; x < res; x++)
                {
                    int b = (y + 1) * border + (x + 1);
                    int o = y * res + x;
                    float3 dir = dirs[b];
                    float h = heights[b];
                    lo = min(lo, h);
                    hi = max(hi, h);
                    positions[o] = points[b];

                    if (ocean)
                    {
                        normals[o] = dir;
                        colors[o] = float4(saturate(-h / (15f * shape.scale)), 0f, 0f, 1f);
                        continue;
                    }

                    float3 dx = points[b + 1] - points[b - 1];
                    float3 dy = points[b + border] - points[b - border];
                    float3 n = normalize(cross(dy, dx));
                    if (dot(n, dir) < 0f)
                        n = -n;
                    normals[o] = n;
                    float slope = 1f - dot(n, dir);
                    colors[o] = float4(PlanetNoise.Biome(dir, h, slope, shape, palette), 1f);
                }

                // Skirt: a copy of each edge vertex, pulled down towards the centre.
                int s = res * res;
                for (int i = 0; i < res; i++)
                {
                    Skirt(s + i, i);                         // bottom edge (y = 0)
                    Skirt(s + res + i, (res - 1) * res + i); // top edge
                    Skirt(s + 2 * res + i, i * res);         // left edge (x = 0)
                    Skirt(s + 3 * res + i, i * res + res - 1); // right edge
                }

                minMax[0] = lo;
                minMax[1] = hi;
                dirs.Dispose();
                points.Dispose();
                heights.Dispose();
            }

            void Skirt(int to, int from)
            {
                float3 p = positions[from];
                positions[to] = p - normalize(p) * skirt;
                normals[to] = normals[from];
                colors[to] = colors[from];
            }
        }

        struct Pending
        {
            public ChunkJob job;
            public JobHandle handle;
            public string name;
        }

        struct Node
        {
            public int face;
            public float2 uvMin;
            public float size;
            public int depth;
        }

        /// <summary>
        /// Builds every chunk under `parent`, a little per step (so it can be spread over frames:
        /// call MoveNext until it ends). `focus` are points the camera passes; chunks are split
        /// while their size exceeds their distance to the nearest focus point / `detail`. Meshes
        /// made are added to `owned` (to destroy later).
        /// </summary>
        public static System.Collections.IEnumerator Build(Transform parent, PlanetShape shape, PlanetPalette palette,
            int baseChunks, int maxDepth, float detail, IReadOnlyList<Vector3> focus,
            Material terrain, Material ocean, List<Object> owned)
        {
            int res = Res;
            int[] indices = Indices(res);

            var leaves = new List<Node>();
            var stack = new Stack<Node>();
            float baseSize = 1f / baseChunks;
            for (int f = 0; f < 6; f++)
            for (int cy = 0; cy < baseChunks; cy++)
            for (int cx = 0; cx < baseChunks; cx++)
                stack.Push(new Node { face = f, uvMin = float2(cx, cy) * baseSize, size = baseSize, depth = 0 });

            int visited = 0;
            while (stack.Count > 0)
            {
                if (++visited % 400 == 0) yield return null;
                var node = stack.Pop();
                var normal = FaceNormals[node.face];
                var axisA = float3(normal.y, normal.z, normal.x);
                var axisB = cross(normal, axisA);
                float2 c = node.uvMin + node.size * 0.5f;
                float3 centre = PlanetNoise.CubeToSphere(normal + (c.x * 2f - 1f) * axisA + (c.y * 2f - 1f) * axisB) * shape.radius;
                float extent = node.size * shape.radius * 1.6f;   // roughly the chunk's width on the sphere

                float nearest = float.MaxValue;
                foreach (var p in focus)
                    nearest = min(nearest, distance(centre, (float3)p));

                if (node.depth < maxDepth && nearest - extent < extent * detail)
                {
                    float half = node.size * 0.5f;
                    for (int q = 0; q < 4; q++)
                        stack.Push(new Node
                        {
                            face = node.face,
                            uvMin = node.uvMin + float2(q % 2, q / 2) * half,
                            size = half,
                            depth = node.depth + 1,
                        });
                }
                else
                {
                    leaves.Add(node);
                }
            }

            // Jobs go out in small batches, each finished (and its meshes made) before the next:
            // thousands at once would crowd out the worker threads Unity renders with.
            int verts = res * res + 4 * res;
            const int Batch = 48;
            for (int first = 0; first < leaves.Count; first += Batch)
            {
                var pending = new List<Pending>(Batch * 2);
                for (int n = first; n < Mathf.Min(first + Batch, leaves.Count); n++)
                {
                    var node = leaves[n];
                    var normal = FaceNormals[node.face];
                    var axisA = float3(normal.y, normal.z, normal.x);
                    var axisB = cross(normal, axisA);
                    float spacing = node.size * shape.radius * 1.6f / (res - 1);
                    foreach (bool isOcean in new[] { false, true })
                    {
                        var job = new ChunkJob
                        {
                            faceNormal = normal, axisA = axisA, axisB = axisB,
                            uvMin = node.uvMin, uvSize = node.size, res = res,
                            ocean = isOcean, skirt = spacing * 3f, shape = shape, palette = palette,
                            positions = new NativeArray<float3>(verts, Allocator.Persistent),
                            normals = new NativeArray<float3>(verts, Allocator.Persistent),
                            colors = new NativeArray<float4>(verts, Allocator.Persistent),
                            minMax = new NativeArray<float>(2, Allocator.Persistent),
                        };
                        pending.Add(new Pending
                        {
                            job = job,
                            handle = job.Schedule(),
                            name = $"{(isOcean ? "Ocean" : "Terrain")} {node.face}/{node.depth}",
                        });
                    }
                }
                JobHandle.ScheduleBatchedJobs();
                yield return null;

                foreach (var p in pending)
                {
                    p.handle.Complete();
                    var job = p.job;
                    // Ocean chunks that are all well above sea level are never seen.
                    bool keep = !job.ocean || job.minMax[0] < 2f * shape.scale;
                    if (keep)
                    {
                        var mesh = new Mesh { name = p.name };
                        mesh.SetVertices(job.positions);
                        mesh.SetNormals(job.normals);
                        mesh.SetColors(job.colors);
                        mesh.SetIndices(indices, MeshTopology.Triangles, 0, false);
                        mesh.RecalculateBounds();
                        mesh.UploadMeshData(true);
                        owned.Add(mesh);

                        var go = Kit.Make(p.name);
                        go.transform.SetParent(parent, false);
                        go.AddComponent<MeshFilter>().sharedMesh = mesh;
                        var mr = go.AddComponent<MeshRenderer>();
                        mr.sharedMaterial = job.ocean ? ocean : terrain;
                        mr.shadowCastingMode = job.ocean ? ShadowCastingMode.Off : ShadowCastingMode.On;
                        mr.receiveShadows = true;
                        mr.lightProbeUsage = LightProbeUsage.Off;
                        mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                    }
                    job.positions.Dispose();
                    job.normals.Dispose();
                    job.colors.Dispose();
                    job.minMax.Dispose();
                }
                yield return null;
            }
        }

        /// <summary>A plain sphere (no terrain) for shells (atmosphere, black hole).</summary>
        public static Mesh Sphere(float radius, int res)
        {
            var verts = new List<Vector3>();
            var tris = new List<int>();
            int[] faceIndices = GridIndices(res);
            for (int f = 0; f < 6; f++)
            {
                float3 normal = FaceNormals[f];
                float3 axisA = float3(normal.y, normal.z, normal.x);
                float3 axisB = cross(normal, axisA);
                int start = verts.Count;
                for (int y = 0; y < res; y++)
                for (int x = 0; x < res; x++)
                {
                    float2 uv = float2(x, y) / (res - 1);
                    float3 cube = normal + (uv.x * 2f - 1f) * axisA + (uv.y * 2f - 1f) * axisB;
                    verts.Add(PlanetNoise.CubeToSphere(cube) * radius);
                }
                foreach (int i in faceIndices)
                    tris.Add(start + i);
            }
            var mesh = new Mesh { name = "Shell", indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * radius * 2f);
            return mesh;
        }

        static int[] GridIndices(int res)
        {
            var tris = new List<int>((res - 1) * (res - 1) * 6);
            for (int y = 0; y < res - 1; y++)
            for (int x = 0; x < res - 1; x++)
            {
                int i = x + y * res;
                tris.Add(i); tris.Add(i + res + 1); tris.Add(i + res);
                tris.Add(i); tris.Add(i + 1); tris.Add(i + res + 1);
            }
            return tris.ToArray();
        }

        // The grid, plus skirt quads along all four edges (both windings, so they show from either side).
        static int[] Indices(int res)
        {
            var tris = new List<int>(GridIndices(res));
            int s = res * res;
            void Strip(int skirtStart, System.Func<int, int> edge)
            {
                for (int i = 0; i < res - 1; i++)
                {
                    int a = edge(i), b = edge(i + 1), c = skirtStart + i, d = skirtStart + i + 1;
                    tris.Add(a); tris.Add(b); tris.Add(d);
                    tris.Add(a); tris.Add(d); tris.Add(c);
                    tris.Add(a); tris.Add(d); tris.Add(b);
                    tris.Add(a); tris.Add(c); tris.Add(d);
                }
            }
            Strip(s, i => i);
            Strip(s + res, i => (res - 1) * res + i);
            Strip(s + 2 * res, i => i * res);
            Strip(s + 3 * res, i => i * res + res - 1);
            return tris.ToArray();
        }
    }
}
