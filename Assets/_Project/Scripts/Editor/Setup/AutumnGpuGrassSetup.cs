using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ShadowTan.Gameplay.Autumn;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;
using static ShadowTan.EditorTools.AutumnVegetationBake;
using Random = System.Random;

namespace ShadowTan.EditorTools
{
    public static class AutumnGpuGrassSetup
    {
        const string Folder = Generated + "/GpuGrass";
        const string Wind = "Assets/_Project/Art/Environment/Autumn/Wind";
        const string RootName = "Autumn_GPU_Grass";
        const float CellSize = 0.34f;

        [MenuItem("ShadowTan/Setup/Art/GPU Grass/Build From Current Grass")]
        public static void Build() => Run("GPU Grass", Build);

        [MenuItem("ShadowTan/Setup/Art/GPU Grass/Toggle GPU Grass")]
        public static void Toggle()
        {
            var grass = UnityEngine.Object.FindAnyObjectByType<AutumnGpuGrass>(FindObjectsInactive.Include);
            if (!grass) throw new InvalidOperationException("Build GPU grass first.");
            Undo.RecordObject(grass, "Toggle GPU grass");
            grass.enabled = !grass.enabled;
            EditorUtility.SetDirty(grass);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(grass.gameObject.scene);
            SceneView.RepaintAll();
        }

        static void Build(Transform props, Terrain terrain)
        {
            var source = props.Find("DenseGrass_Root");
            if (!source) throw new InvalidOperationException("DenseGrass_Root is missing. Build the existing grass first.");
            var filters = source.GetComponentsInChildren<MeshFilter>(true)
                .Where(f => f.name.EndsWith("_LOD0", StringComparison.Ordinal) && f.sharedMesh &&
                    f.gameObject.activeInHierarchy).OrderBy(f => f.name, StringComparer.Ordinal).ToArray();
            if (filters.Length == 0) throw new InvalidOperationException("No active source LOD0 patches found.");

            EnsureFolder(Folder);
            Material material = MakeGrassMaterial();
            var retained = new HashSet<string>();
            Mesh[] lods = Enumerable.Range(0, 3)
                .Select(lod => SaveMesh($"{Folder}/GPU_Grass_LOD{lod}.asset", MakeTuft(lod), retained)).ToArray();
            var patches = new List<AutumnGpuGrassData.Patch>();
            var occupied = new HashSet<Vector2Int>();
            var stems = CollectStems(props.gameObject.scene);
            int count = 0;
            foreach (var patch in filters.Select(f => Sample(f, terrain, occupied, stems))
                         .Concat(Fringe(terrain, occupied, stems)))
            {
                if (patch.Instances.Length == 0) continue;
                patches.Add(patch);
                count += patch.Instances.Length;
            }
            if (count == 0) throw new InvalidOperationException("No grass roots extracted; original grass left unchanged.");

            string path = Folder + "/Autumn_GPU_Grass.asset";
            var data = AssetDatabase.LoadAssetAtPath<AutumnGpuGrassData>(path);
            if (!data)
            {
                data = ScriptableObject.CreateInstance<AutumnGpuGrassData>();
                AssetDatabase.CreateAsset(data, path);
            }
            data.Patches = patches.ToArray();
            data.Lods = lods;
            data.Material = material;
            data.InstanceCount = count;
            EditorUtility.SetDirty(data);

            Transform node = Node(props, RootName, Vector3.zero);
            var renderer = Component<AutumnGpuGrass>(node.gameObject);
            var hero = props.root.GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(t => t.name == "Heroine");
            // Heroine may live outside [Level]. Bind a scene object, never a prefab asset.
            if (!hero) hero = props.gameObject.scene.GetRootGameObjects()
                .SelectMany(go => go.GetComponentsInChildren<Transform>(true)).FirstOrDefault(t => t.name == "Heroine");
            // The tiger lays the grass down too when it is active (pounce, landing, retreat).
            var tigers = props.gameObject.scene.GetRootGameObjects()
                .SelectMany(go => go.GetComponentsInChildren<Transform>(true))
                .Where(t => t.name == "Baihu" && !PrefabUtility.IsPartOfPrefabAsset(t)).Take(1).ToArray();
            renderer.Configure(data, hero, new[] { source.gameObject }, tigers);
            renderer.enabled = true;
            EditorUtility.SetDirty(renderer);
            Debug.Log($"ShadowTan / GPU Grass: {patches.Count} patches, {count:N0} instanced tufts, kept clear of {stems.Count} culms; " +
                "14 curved, twisted blades with per-blade wind + sparse seed heads near camera, 3 mesh/density LODs. " +
                $"Pushers: {(hero ? hero.name : "heroine not bound")}, {(tigers.Length > 0 ? "Baihu" : "no tiger")}. " +
                "Original DenseGrass is retained; toggle the GPU component to compare.");
            SceneView.RepaintAll();
        }

        const float EdgeHalfWidth = 3.45f;  // trail edge, ARCHITECTURE §13.3.1
        const float FringeMin = 0.12f;      // the ragged grass edge reaches this far into the trail…
        const float FringeMax = 0.45f;      // …up to this far
        const float StemClearance = 0.22f;  // tuft root to culm surface
        const float StemInfluence = 0.7f;   // tufts closer than this to a culm are narrower (blades reach ~0.3–0.5 m)

        // Culm roots of every bamboo mesh, so tufts never grow through a stem.
        sealed class StemIndex
        {
            readonly Dictionary<Vector2Int, List<Vector3>> cells = new();
            internal int Count;

            internal void Add(Vector3 root, float radius)
            {
                var key = new Vector2Int(Mathf.FloorToInt(root.x), Mathf.FloorToInt(root.z));
                if (!cells.TryGetValue(key, out var list)) cells[key] = list = new List<Vector3>();
                list.Add(new Vector3(root.x, root.z, radius));
                Count++;
            }

            // Distance from p to the nearest culm surface and the direction away from it.
            internal float Clearance(Vector2 p, out Vector2 away)
            {
                float best = float.MaxValue;
                away = Vector2.zero;
                int cx = Mathf.FloorToInt(p.x), cz = Mathf.FloorToInt(p.y);
                for (int x = cx - 1; x <= cx + 1; x++)
                for (int z = cz - 1; z <= cz + 1; z++)
                {
                    if (!cells.TryGetValue(new Vector2Int(x, z), out var list)) continue;
                    foreach (var stem in list)
                    {
                        Vector2 delta = p - new Vector2(stem.x, stem.y);
                        float clearance = delta.magnitude - stem.z;
                        if (clearance >= best) continue;
                        best = clearance;
                        away = delta.sqrMagnitude > 1e-8f ? delta.normalized : Vector2.right;
                    }
                }
                return best;
            }
        }

        static StemIndex CollectStems(UnityEngine.SceneManagement.Scene scene)
        {
            static bool IsCulmMesh(string name) =>
                name.StartsWith("ForestBake_Chunk_", StringComparison.Ordinal) && name.EndsWith("_LOD0", StringComparison.Ordinal) ||
                name.StartsWith("ForestBake_Grove_", StringComparison.Ordinal) || name.StartsWith("Canopy_", StringComparison.Ordinal) ||
                name is "Entrance_ClearingCulm" or "EntranceUnderstory" or "BambooAtEntrance";
            var index = new StemIndex();
            foreach (var filter in scene.GetRootGameObjects().SelectMany(go => go.GetComponentsInChildren<MeshFilter>(true)))
                if (filter.sharedMesh && filter.gameObject.activeInHierarchy && IsCulmMesh(filter.name))
                    foreach (var stem in AutumnTrailStemColliders.Stems(filter))
                        index.Add(stem.Root, stem.Radius);
            return index;
        }

        // Nudges a tuft root off nearby culms; tufts that cannot be cleared are dropped.
        static bool ClearOfStems(ref Vector3 root, StemIndex stems, out float widthScale)
        {
            var p = new Vector2(root.x, root.z);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                float clearance = stems.Clearance(p, out Vector2 away);
                if (clearance >= StemClearance)
                {
                    widthScale = Mathf.Lerp(0.45f, 1f, Mathf.InverseLerp(StemClearance, StemInfluence, clearance));
                    root.x = p.x;
                    root.z = p.y;
                    return true;
                }
                p += away * (StemClearance - clearance + 0.02f);
            }
            widthScale = 0f;
            return false;
        }

        // Short, uneven grass spilling a little onto the trail, lower towards its centre.
        static IEnumerable<AutumnGpuGrassData.Patch> Fringe(Terrain terrain, HashSet<Vector2Int> occupied, StemIndex stems)
        {
            foreach (float side in new[] { -1f, 1f })
            {
                var random = new Random(side < 0 ? 51713 : 51719);
                for (float z0 = StartZ; z0 < EndZ; z0 += 10f)
                {
                    var matrices = new List<Matrix4x4>();
                    var bounds = new Bounds();
                    for (float z = z0; z < Mathf.Min(z0 + 10f, EndZ); z += 0.2f)
                    for (int k = 0; k < 2; k++)
                    {
                        float reach = Mathf.Lerp(FringeMin, FringeMax, Mathf.PerlinNoise(z * 0.37f, side * 11.3f + 3f));
                        float into = Range(random, -0.18f, reach);
                        var root = new Vector3(CenterX + side * (EdgeHalfWidth - into), 0f, z + Range(random, -0.1f, 0.1f));
                        var key = new Vector2Int(Mathf.FloorToInt(root.x / CellSize), Mathf.FloorToInt(root.z / CellSize));
                        if (!occupied.Add(key) || !ClearOfStems(ref root, stems, out float widthScale)) continue;
                        root.y = Ground(terrain, root) - 0.025f;
                        float tip = Mathf.InverseLerp(-0.18f, reach, into);
                        float height = Range(random, 1.55f, 2.25f) * Mathf.Lerp(0.5f, 0.24f, tip);
                        float width = Range(random, 0.7f, 1.05f) * widthScale;
                        matrices.Add(Matrix4x4.TRS(root, Quaternion.Euler(0, Range(random, 0, 360), 0),
                            new Vector3(width, height, width)));
                        var tuftBounds = new Bounds(root + Vector3.up * height * 0.5f, new Vector3(3.8f, height * 1.6f + 0.6f, 3.8f));
                        if (matrices.Count == 1) bounds = tuftBounds;
                        else bounds.Encapsulate(tuftBounds);
                    }
                    for (int i = matrices.Count - 1; i > 0; i--)
                    {
                        int j = random.Next(i + 1);
                        (matrices[i], matrices[j]) = (matrices[j], matrices[i]);
                    }
                    yield return new AutumnGpuGrassData.Patch
                    {
                        Name = $"Fringe_{(side < 0 ? "L" : "R")}_{Mathf.RoundToInt((z0 - StartZ) / 10f):D2}",
                        Bounds = bounds, Instances = matrices.ToArray()
                    };
                }
            }
        }

        static AutumnGpuGrassData.Patch Sample(MeshFilter filter, Terrain terrain, HashSet<Vector2Int> occupied,
            StemIndex stems)
        {
            Vector3[] vertices = filter.sharedMesh.vertices;
            if (vertices.Length % 4 != 0)
                throw new InvalidDataException($"{filter.name}: expected the existing quad-based grass topology.");
            int seed = 91271;
            foreach (char c in filter.name) seed = unchecked(seed * 31 + c);
            var random = new Random(seed);
            var matrices = new List<Matrix4x4>();
            bool trail = filter.name.Contains("_Left_") || filter.name.Contains("_Right_");
            var bounds = new Bounds();
            for (int i = 0; i < vertices.Length; i += 4)
            {
                Vector3 root = filter.transform.TransformPoint((vertices[i] + vertices[i + 1]) * 0.5f);
                var key = new Vector2Int(Mathf.FloorToInt(root.x / CellSize), Mathf.FloorToInt(root.z / CellSize));
                if (!occupied.Add(key)) continue;
                // Preserve current planting, including the widened 6.9 m trail and the tiger-eye lane.
                float edgeDistance = Mathf.Abs(root.x - CenterX) - EdgeHalfWidth;
                // The band at the edge itself is replanted by Fringe() with a ragged, lower edge.
                if (trail && edgeDistance < 0.18f) continue;
                if (!ClearOfStems(ref root, stems, out float widthScale)) continue;
                if (trail && Mathf.Abs(root.x - CenterX) < EdgeHalfWidth) continue; // nudged onto the trail
                root.y = Ground(terrain, root) - 0.025f;
                float depth = trail ? Mathf.SmoothStep(0, 1, Mathf.Clamp01(edgeDistance / 1.3f)) : 1f;
                // Tallest blade per tuft; blades average ~0.8 of it, so the bulk sits at the GDD 1.5–1.7 m.
                float height = Range(random, 1.55f, 2.25f) * Mathf.Lerp(0.52f, 1f, depth);
                float width = Range(random, 0.82f, 1.23f) * widthScale;
                matrices.Add(Matrix4x4.TRS(root, Quaternion.Euler(0, Range(random, 0, 360), 0),
                    new Vector3(width, height, width)));
                // Include the entire curved tuft, strong gusts and actor/encounter displacement.
                var tuftBounds = new Bounds(root + Vector3.up * height * 0.5f,
                    new Vector3(3.8f, height * 1.6f + 0.6f, 3.8f));
                if (matrices.Count == 1) bounds = tuftBounds;
                else bounds.Encapsulate(tuftBounds);
            }
            // Shuffle once, so density LOD prefixes cover the complete patch instead of one corner.
            for (int i = matrices.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (matrices[i], matrices[j]) = (matrices[j], matrices[i]);
            }
            return new AutumnGpuGrassData.Patch { Name = filter.name, Bounds = bounds, Instances = matrices.ToArray() };
        }

        // Blade ids 0..14 are leaves, 15 is the seed stem, 16+ are seed barbs (see AutumnGpuGrass.hlsl).
        const int MaxBlades = 15;

        sealed class Tuft
        {
            readonly List<Vector3> vertices = new();
            readonly List<Vector3> normals = new();
            readonly List<Vector4> uvs = new();
            readonly List<int> triangles = new();

            // A blade is a strip of rows; uv.zw carries its root so the shader can bend every blade
            // around its own base. Edge normals lean outwards for a rounded, non-flat light response.
            internal void Strip(IReadOnlyList<Vector3> centers, IReadOnlyList<Vector3> halfWidths,
                IReadOnlyList<float> heights, int variant, Vector3 root, float roundness)
            {
                int first = vertices.Count;
                for (int row = 0; row < centers.Count; row++)
                {
                    Vector3 along = (centers[Mathf.Min(row + 1, centers.Count - 1)] - centers[Mathf.Max(row - 1, 0)]).normalized;
                    Vector3 side = halfWidths[row].sqrMagnitude > 1e-12f ? halfWidths[row].normalized : Vector3.right;
                    Vector3 face = Vector3.Cross(side, along).normalized;
                    face = (face + Vector3.up * 0.3f).normalized;
                    var uvRoot = new Vector2(root.x, root.z);
                    Add(centers[row] - halfWidths[row], (face - side * roundness).normalized,
                        new Vector4(variant + 0.02f, heights[row], uvRoot.x, uvRoot.y));
                    Add(centers[row] + halfWidths[row], (face + side * roundness).normalized,
                        new Vector4(variant + 0.98f, heights[row], uvRoot.x, uvRoot.y));
                }
                for (int row = 0; row + 1 < centers.Count; row++)
                {
                    int a = first + row * 2;
                    triangles.AddRange(new[] { a, a + 1, a + 3, a, a + 3, a + 2 });
                }
            }

            void Add(Vector3 position, Vector3 normal, Vector4 uv)
            {
                vertices.Add(position);
                normals.Add(normal);
                uvs.Add(uv);
            }

            internal Mesh MakeMesh(string name)
            {
                var mesh = new Mesh { name = name };
                mesh.SetVertices(vertices);
                mesh.SetNormals(normals);
                mesh.SetUVs(0, uvs);
                mesh.SetTriangles(triangles, 0);
                mesh.RecalculateTangents();
                mesh.bounds = new Bounds(Vector3.up * 0.55f, new Vector3(3.8f, 2.4f, 3.8f));
                return mesh;
            }
        }

        static Mesh MakeTuft(int lod)
        {
            var tuft = new Tuft();
            var random = new Random(28411);
            int blades = lod == 0 ? 14 : lod == 1 ? 9 : 5;
            int segments = lod == 0 ? 6 : lod == 1 ? 3 : 2;
            // The same random sequence per blade keeps LOD prefixes on identical roots and shapes.
            for (int blade = 0; blade < blades && blade < MaxBlades; blade++)
            {
                float angle = blade * 2.399963f + Range(random, -0.25f, 0.25f);
                var forward = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle));
                Vector3 root = forward * Range(random, 0.02f, 0.2f);
                float height = Range(random, 0.62f, 1f);
                float bend = Range(random, 0.22f, 0.55f);
                // Most tall dry blades arch over and hang their tips; a few stay stiff and upright.
                float droop = random.NextDouble() < 0.6 ? Range(random, 0.12f, 0.38f) : Range(random, 0f, 0.05f);
                float twist = Range(random, -0.9f, 0.9f);
                float width = Range(random, 0.02f, 0.042f) * (lod == 2 ? 1.9f : lod == 1 ? 1.3f : 1f);
                var centers = new Vector3[segments + 1];
                var halves = new Vector3[segments + 1];
                var heights = new float[segments + 1];
                for (int row = 0; row <= segments; row++)
                {
                    float t = row / (float)segments;
                    centers[row] = root + Vector3.up * (height * t - droop * t * t * t) + forward * ((bend + droop) * t * t);
                    Vector3 right = Quaternion.AngleAxis(twist * t * Mathf.Rad2Deg, Vector3.up) * Vector3.Cross(Vector3.up, forward);
                    halves[row] = right * (width * (0.45f + 0.85f * Mathf.Sin(t * Mathf.PI)) * (1f - t * t * 0.96f));
                    heights[row] = t;
                }
                tuft.Strip(centers, halves, heights, blade, root, 0.8f);
            }
            // A few actual geometric seed heads instead of alpha cards or billboard flowers.
            if (lod < 2)
            {
                var forward = new Vector3(0.8f, 0, 0.6f);
                var right = Vector3.Cross(Vector3.up, forward);
                Vector3 Stem(float t) => Vector3.up * (1.12f * t) + forward * (0.18f * t * t);
                var centers = new Vector3[segments + 1];
                var halves = new Vector3[segments + 1];
                var heights = new float[segments + 1];
                for (int row = 0; row <= segments; row++)
                {
                    float t = row / (float)segments;
                    centers[row] = Stem(t);
                    halves[row] = right * Mathf.Lerp(0.007f, 0.004f, t);
                    heights[row] = t;
                }
                tuft.Strip(centers, halves, heights, MaxBlades, Vector3.zero, 0.6f);
                int barbs = lod == 0 ? 22 : 10;
                for (int i = 0; i < barbs; i++)
                {
                    float t = i / (float)barbs;
                    float h = Mathf.Lerp(0.75f, 1.06f, t);
                    float length = Mathf.Sin((t * 0.85f + 0.1f) * Mathf.PI) * 0.13f;
                    float a = i * 2.399963f;
                    Vector3 radial = new(Mathf.Cos(a), 0, Mathf.Sin(a));
                    Vector3 start = Stem(h / 1.12f);
                    Vector3 end = start + radial * length + Vector3.up * 0.09f;
                    Vector3 side = Vector3.Cross(radial, Vector3.up) * (lod == 0 ? 0.006f : 0.012f);
                    tuft.Strip(new[] { start, end }, new[] { side, side * 0.05f }, new[] { 0.65f, 1f },
                        MaxBlades + 1 + i % 3, Vector3.zero, 0.6f);
                }
            }
            return tuft.MakeMesh($"GPU_Grass_LOD{lod}");
        }

        static Material MakeGrassMaterial()
        {
            // Reuse this project's HDRP Lit graph scaffold, not a hand-lit/unlit approximation.
            string template = File.ReadAllText(Wind + "/DenseGrassWind.shadergraph");
            string guid = AssetDatabase.AssetPathToGUID(Wind + "/AutumnGpuGrass.hlsl");
            if (string.IsNullOrEmpty(guid)) throw new InvalidOperationException("Import AutumnGpuGrass.hlsl before building.");
            string graph = template.Replace("AutumnDenseGrass", "AutumnGpuBlade")
                .Replace("AutumnBakedFoliage", "AutumnGpuSurface")
                .Replace("61c00f013bd55ca696b706a14324ce31", guid)
                .Replace("\"m_MaterialTypeMask\": 2", "\"m_MaterialTypeMask\": 64")
                .Replace("\"m_AlphaTest\": true", "\"m_AlphaTest\": false")
                .Replace("\"m_SpecularAA\": false", "\"m_SpecularAA\": true");
            graph = AddTransmission(graph);
            graph = WidenUvInputs(graph);
            string graphPath = Folder + "/GpuGrassWind.shadergraph";
            if (!File.Exists(graphPath) || File.ReadAllText(graphPath) != graph) File.WriteAllText(graphPath, graph);
            AssetDatabase.ImportAsset(graphPath, ImportAssetOptions.ForceSynchronousImport);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(graphPath);
            if (!shader) throw new InvalidOperationException("GPU grass HDRP shader failed to import.");
            string path = Folder + "/M_Autumn_GPU_Grass.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!material)
            {
                material = new Material(shader);
                AssetDatabase.CreateAsset(material, path);
            }
            material.shader = shader;
            material.enableInstancing = true;
            material.SetColor("_BaseColor", Color.white);
            material.SetColor("_EmissiveColor", Color.black);
            material.SetFloat("_Smoothness", 0.22f);
            material.SetFloat("_DoubleSidedEnable", 1f);
            material.SetFloat("_DoubleSidedNormalMode", 1f);
            material.doubleSidedGI = true;
            HDMaterial.ValidateMaterial(material);
            EditorUtility.SetDirty(material);
            return material;
        }

        // Custom-function UV inputs become Vector4 so UV0.zw (each blade's root) reaches the HLSL.
        static string WidenUvInputs(string graph)
        {
            string[] objects = Regex.Split(graph.Trim(), @"\r?\n\s*\r?\n");
            int widened = 0;
            for (int i = 0; i < objects.Length; i++)
            {
                string o = objects[i];
                if (!o.Contains("\"m_Type\": \"UnityEditor.ShaderGraph.Vector2MaterialSlot\"") ||
                    !o.Contains("\"m_ShaderOutputName\": \"UV\"") || !o.Contains("\"m_SlotType\": 0")) continue;
                o = o.Replace("Vector2MaterialSlot", "Vector4MaterialSlot");
                o = Regex.Replace(o, "(\"m_(?:Default)?Value\": \\{\\s*\"x\": [^,]+,\\s*\"y\": [^\\s]+)(\\s*\\})",
                    m => m.Groups[1].Value + ",\n        \"z\": 0.0,\n        \"w\": 0.0" + m.Groups[2].Value);
                objects[i] = o;
                widened++;
            }
            if (widened != 2) throw new InvalidDataException($"Expected 2 UV inputs in the grass graph, found {widened}.");
            return string.Join("\n\n", objects) + "\n";
        }

        static string AddTransmission(string graph)
        {
            // Add an explicit colored-transmission block wired to the blade albedo. No diffusion
            // profile dependency and no emissive cheat. Keep IDs deterministic across rebuilds.
            string[] objects = Regex.Split(graph.Trim(), @"\r?\n\s*\r?\n");
            string block = objects.Single(o => o.Contains("\"m_Name\": \"SurfaceDescription.BaseColor\""));
            string Id(string obj) => Regex.Match(obj, "\"m_ObjectId\": \"([^\"]+)\"").Groups[1].Value;
            string blockId = Id(block);
            string slotId = Regex.Match(block, "\"m_Slots\": \\[\\s*\\{\\s*\"m_Id\": \"([^\"]+)\"").Groups[1].Value;
            string slot = objects.Single(o => Id(o) == slotId);
            const string newBlock = "7338f922fa704831bf6d81039b870244", newSlot = "70fb1f1856474d06a2bd1fe9bfba5149";
            string reference = "{ \"m_Id\": \"" + newBlock + "\" }, ";
            // Both the node list and fragment block list contain BaseColor's node reference.
            graph = graph.Replace("\"m_Nodes\": [", "\"m_Nodes\": [ " + reference);
            int context = graph.IndexOf("\"m_FragmentContext\"", StringComparison.Ordinal);
            int blocks = graph.IndexOf("\"m_Blocks\": [", context, StringComparison.Ordinal) + "\"m_Blocks\": [".Length;
            graph = graph.Insert(blocks, reference);
            string edge = "{ \"m_OutputSlot\": { \"m_Node\": { \"m_Id\": \"1d53ceb944315dd1ae83ae0ccfc9c22d\" }, \"m_SlotId\": 4 }, " +
                "\"m_InputSlot\": { \"m_Node\": { \"m_Id\": \"" + newBlock + "\" }, \"m_SlotId\": 0 } },";
            graph = graph.Replace("\"m_Edges\": [", "\"m_Edges\": [ " + edge);
            return graph + "\n\n" + block.Replace(blockId, newBlock).Replace(slotId, newSlot).Replace("BaseColor", "TransmissionTint") +
                "\n\n" + slot.Replace(slotId, newSlot).Replace("BaseColor", "TransmissionTint") + "\n";
        }
    }
}
