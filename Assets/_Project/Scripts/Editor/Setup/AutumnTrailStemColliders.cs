using System;
using System.Collections.Generic;
using System.Linq;
using ShadowTan.Core;
using UnityEditor;
using UnityEngine;
using static ShadowTan.EditorTools.AutumnVegetationBake;

namespace ShadowTan.EditorTools
{
    // Trail edges collide on the real front culms instead of a flat invisible wall: every stem in the
    // sparse/medium rows gets a capsule on the Vegetation layer (player only; camera and sword ignore it).
    // A hard backstop (BambooWall_L/R) sits just behind the first dense rows, which a 0.3 m capsule
    // cannot pass anyway. Re-run after Autumn Fix Pass → Run All (it re-enables the flat edge boxes).
    public static class AutumnTrailStemColliders
    {
        const float EdgeHalfWidth = 3.45f;      // trail edge, ARCHITECTURE §13.3.1
        const float MaxDepth = 3.75f;           // stems deeper than this sit behind the backstop
        const float BackstopThickness = 1.5f;
        const float BackstopStartZ = 8f;        // overlaps the clearing ring (r 11.4 around z 0.55)
        const float BackstopEndZ = 165f;        // overlaps the arena ring (inner r 26 around z 188)
        const float ColliderTop = 2.6f;         // above ground; heroine is 1.7 m tall
        // Horizontal drift over the capsule still built as a vertical capsule at the mid-point
        // (≤ 8 cm error against a 0.3 m player radius). Only strongly leaning arch culms get their own object.
        const float TiltLimit = 0.16f;
        const string GroupSuffix = "_StemColliders";

        [MenuItem("ShadowTan/Setup/Art/Autumn Fix Pass/Trail Stem Colliders")]
        public static void Build() => Run("Trail Stem Colliders", Build);

        static void Build(Transform props, Terrain terrain)
        {
            int layer = EnsureVegetationLayer();
            var sources = props.GetComponentsInChildren<MeshFilter>(true)
                .Where(f => f.sharedMesh && f.gameObject.activeInHierarchy && IsSource(f.name))
                .OrderBy(f => f.name, StringComparer.Ordinal).ToArray();
            if (sources.Length == 0) throw new InvalidOperationException("No trail bamboo meshes found.");

            int stems = 0, tilted = 0;
            foreach (var filter in sources)
            {
                var owner = filter.name.EndsWith("_LOD0", StringComparison.Ordinal) ? filter.transform.parent : filter.transform;
                string groupName = owner.name + GroupSuffix;
                var old = owner.Find(groupName);
                if (old) UnityEngine.Object.DestroyImmediate(old.gameObject);
                var group = new GameObject(groupName) { layer = layer };
                group.transform.SetParent(owner, false);
                GameObjectUtility.SetStaticEditorFlags(group, StaticEditorFlags.BatchingStatic);

                foreach (var stem in Stems(filter))
                {
                    float ground = Ground(terrain, stem.Root);
                    float depth = Mathf.Abs(stem.Root.x - CenterX) - EdgeHalfWidth;
                    if (depth < -0.3f || depth > MaxDepth || stem.Root.z < BackstopStartZ - 1f || stem.Root.z > BackstopEndZ) continue;
                    float bottom = Mathf.Max(stem.Bottom, ground - 0.2f);
                    float top = ground + ColliderTop;
                    if (top <= bottom + stem.Radius * 2f) continue;
                    Vector3 a = stem.At(bottom), b = stem.At(top);
                    Vector3 drift = b - a;
                    drift.y = 0f;
                    CapsuleCollider capsule;
                    if (drift.magnitude <= TiltLimit)
                    {
                        capsule = group.AddComponent<CapsuleCollider>();
                        capsule.center = group.transform.InverseTransformPoint((a + b) * 0.5f);
                    }
                    else
                    {
                        var child = new GameObject($"Stem_{stems:D4}") { layer = layer };
                        child.transform.SetParent(group.transform, false);
                        child.transform.SetPositionAndRotation((a + b) * 0.5f, Quaternion.FromToRotation(Vector3.up, b - a));
                        GameObjectUtility.SetStaticEditorFlags(child, StaticEditorFlags.BatchingStatic);
                        capsule = child.AddComponent<CapsuleCollider>();
                        tilted++;
                    }
                    capsule.direction = 1;
                    capsule.radius = stem.Radius + 0.01f;
                    capsule.height = Vector3.Distance(a, b) + capsule.radius * 2f;
                    stems++;
                }
                if (group.transform.childCount == 0 && !group.GetComponent<Collider>())
                    UnityEngine.Object.DestroyImmediate(group);
            }

            // The flat edge boxes are replaced by the stems; keep them in the scene (Fix Pass reuses them by name).
            int flat = 0;
            foreach (var t in props.GetComponentsInChildren<Transform>(true))
                if ((t.name.StartsWith("ForestBake_Chunk_Left_", StringComparison.Ordinal) ||
                     t.name.StartsWith("ForestBake_Chunk_Right_", StringComparison.Ordinal)) && t.name.Contains("_Collision_"))
                {
                    t.gameObject.SetActive(false);
                    flat++;
                }

            Transform walls = props.parent.Find("Walls/BambooWalls") ??
                throw new InvalidOperationException("Greybox/Walls/BambooWalls is missing.");
            foreach (var (name, side) in new[] { ("BambooWall_L", -1f), ("BambooWall_R", 1f) })
            {
                var wall = walls.Find(name) ?? throw new InvalidOperationException($"{name} is missing.");
                float offset = EdgeHalfWidth + MaxDepth + BackstopThickness * 0.5f;
                wall.position = new Vector3(CenterX + side * offset, 2.5f, (BackstopStartZ + BackstopEndZ) * 0.5f);
                wall.rotation = Quaternion.identity;
                wall.localScale = new Vector3(BackstopThickness, 5f, BackstopEndZ - BackstopStartZ);
            }

            Debug.Log($"ShadowTan / Trail Stem Colliders: {stems} stem capsules ({tilted} tilted) on layer Vegetation from " +
                      $"{sources.Length} meshes; {flat} flat edge boxes disabled; backstop at |x−70| = {EdgeHalfWidth + MaxDepth:F2} m, " +
                      $"z {BackstopStartZ}…{BackstopEndZ}.");
        }

        static bool IsSource(string name) =>
            (name.StartsWith("ForestBake_Chunk_Left_", StringComparison.Ordinal) ||
             name.StartsWith("ForestBake_Chunk_Right_", StringComparison.Ordinal)) && name.EndsWith("_LOD0", StringComparison.Ordinal) ||
            name == "ForestBake_Grove_Left" || name == "ForestBake_Grove_Right" ||
            name.StartsWith("Canopy_", StringComparison.Ordinal);

        internal sealed class Stem
        {
            internal Vector3[] Rings; // ring centres in world space, ascending y
            internal float Radius;
            internal Vector3 Root => Rings[0];
            internal float Bottom => Rings[0].y;

            internal Vector3 At(float y)
            {
                if (y <= Rings[0].y) return new Vector3(Rings[0].x, y, Rings[0].z);
                for (int i = 1; i < Rings.Length; i++)
                    if (y <= Rings[i].y)
                        return Vector3.Lerp(Rings[i - 1], Rings[i], Mathf.InverseLerp(Rings[i - 1].y, Rings[i].y, y));
                Vector3 last = Rings[^1], previous = Rings[^2];
                return last + (last - previous) * ((y - last.y) / Mathf.Max(last.y - previous.y, 1e-3f));
            }
        }

        // Culms are submesh 0. Each connected piece is one culm made of horizontal rings (AddCulm / AddEntrancePlant).
        internal static IEnumerable<Stem> Stems(MeshFilter filter)
        {
            var mesh = filter.sharedMesh;
            Vector3[] vertices = mesh.vertices;
            int[] triangles = mesh.GetTriangles(0);
            var parent = new int[vertices.Length];
            for (int i = 0; i < parent.Length; i++) parent[i] = i;
            int Root(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
            for (int i = 0; i < triangles.Length; i += 3)
            {
                int a = Root(triangles[i]);
                parent[Root(triangles[i + 1])] = a;
                parent[Root(triangles[i + 2])] = a;
            }
            var pieces = new Dictionary<int, List<int>>();
            foreach (int index in triangles.Distinct())
            {
                int root = Root(index);
                if (!pieces.TryGetValue(root, out var list)) pieces[root] = list = new List<int>();
                list.Add(index);
            }
            var toWorld = filter.transform.localToWorldMatrix;
            foreach (var piece in pieces.Values)
            {
                var rings = piece.Select(i => toWorld.MultiplyPoint3x4(vertices[i]))
                    .GroupBy(p => Mathf.RoundToInt(p.y * 100f)).Where(g => g.Count() >= 3)
                    .OrderBy(g => g.Key).ToArray();
                if (rings.Length < 2) continue; // caps and stray quads
                var centres = rings.Select(g => new Vector3(g.Average(p => p.x), g.Average(p => p.y), g.Average(p => p.z))).ToArray();
                Vector3 c0 = centres[0];
                float radius = rings[0].Average(p => new Vector2(p.x - c0.x, p.z - c0.z).magnitude);
                if (radius < 0.02f || radius > 0.3f) continue;
                yield return new Stem { Rings = centres, Radius = radius };
            }
        }

        static int EnsureVegetationLayer()
        {
            var manager = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
            var element = manager.FindProperty("layers").GetArrayElementAtIndex(Layers.VegetationIndex);
            if (element.stringValue != Layers.Vegetation)
            {
                if (!string.IsNullOrEmpty(element.stringValue))
                    throw new InvalidOperationException($"Layer {Layers.VegetationIndex} is already '{element.stringValue}'.");
                element.stringValue = Layers.Vegetation;
                manager.ApplyModifiedPropertiesWithoutUndo();
            }
            for (int other = 0; other < 32; other++)
                Physics.IgnoreLayerCollision(Layers.VegetationIndex, other, other != Layers.PlayerIndex);
            return Layers.VegetationIndex;
        }
    }
}
