using System.Linq;
using NUnit.Framework;
using ShadowTan.Gameplay.Autumn;
using UnityEditor;
using UnityEngine;

namespace ShadowTan.Tests
{
    public sealed class AutumnGpuGrassTests
    {
        const string Path = "Assets/_Project/Art/Environment/Autumn/Location/Generated/GpuGrass/Autumn_GPU_Grass.asset";

        [Test]
        public void TrailEdgeHasARaggedFringe()
        {
            var fringe = Data().Patches.Where(p => p.Name.StartsWith("Fringe_")).ToArray();
            Assert.That(fringe.Length, Is.EqualTo(30), "15 segments of 10 m per side.");
            float deepest = fringe.SelectMany(p => p.Instances)
                .Min(m => Mathf.Abs(m.MultiplyPoint3x4(Vector3.zero).x - 70f));
            Assert.That(deepest, Is.LessThan(3.45f - 0.3f), "Grass should reach a little onto the trail.");
        }

        static AutumnGpuGrassData Data()
        {
            var data = AssetDatabase.LoadAssetAtPath<AutumnGpuGrassData>(Path);
            Assert.That(data, Is.Not.Null, "Run Build From Current Grass first.");
            return data;
        }

        [Test]
        public void BakedRootsAreFiniteAndDoNotEnterTheWidenedTrail()
        {
            var data = Data();
            int count = 0;
            Assert.That(data.Patches.Length, Is.GreaterThan(0));
            foreach (var patch in data.Patches)
            {
                bool trail = patch.Name.Contains("_Left_") || patch.Name.Contains("_Right_");
                bool fringe = patch.Name.StartsWith("Fringe_");
                Assert.That(patch.Instances.Length, Is.GreaterThan(0));
                foreach (var matrix in patch.Instances)
                {
                    for (int i = 0; i < 16; i++) Assert.That(float.IsNaN(matrix[i]) || float.IsInfinity(matrix[i]), Is.False);
                    Assert.That(matrix.determinant, Is.GreaterThan(0));
                    Vector3 root = matrix.MultiplyPoint3x4(Vector3.zero);
                    Assert.That(patch.Bounds.Contains(root), Is.True);
                    // Roots nudged off a culm may move towards the trail, but never past its edge.
                    if (trail) Assert.That(Mathf.Abs(root.x - 70f), Is.GreaterThanOrEqualTo(3.45f));
                    // The ragged fringe may spill at most 0.45 m onto the trail (+0.02 m stem nudge).
                    if (fringe) Assert.That(Mathf.Abs(root.x - 70f), Is.GreaterThanOrEqualTo(3.45f - 0.47f));
                    count++;
                }
            }
            Assert.That(count, Is.EqualTo(data.InstanceCount));
        }

        [Test]
        public void LodsDecreaseGeometryAndMaterialIsLitAndNonEmissive()
        {
            var data = Data();
            Assert.That(data.Lods.Length, Is.EqualTo(3));
            int previous = int.MaxValue;
            foreach (var mesh in data.Lods)
            {
                Assert.That(mesh, Is.Not.Null);
                Assert.That(mesh.vertexCount, Is.GreaterThan(0).And.LessThan(previous));
                Assert.That(mesh.uv.Length, Is.EqualTo(mesh.vertexCount));
                Assert.That(mesh.normals.Length, Is.EqualTo(mesh.vertexCount));
                Assert.That(mesh.tangents.Length, Is.EqualTo(mesh.vertexCount));
                Assert.That(mesh.GetVertexAttributeDimension(UnityEngine.Rendering.VertexAttribute.TexCoord0), Is.EqualTo(4),
                    "UV0.zw must carry each blade's root for per-blade wind and trampling.");
                previous = mesh.vertexCount;
            }
            Assert.That(data.Material.enableInstancing, Is.True);
            Assert.That(data.Material.shader.name, Is.EqualTo("ShadowTan/Autumn/GpuGrassWind"));
            Assert.That(ShaderUtil.GetShaderMessages(data.Material.shader)
                .Any(m => m.severity.ToString() == "Error"), Is.False);
            Assert.That(data.Material.GetColor("_EmissiveColor").maxColorComponent, Is.EqualTo(0));
        }

        [Test]
        public void BladeRootsSitAtTheBaseOfEveryLeafBlade()
        {
            var mesh = Data().Lods[0];
            var uvs = new System.Collections.Generic.List<Vector4>();
            mesh.GetUVs(0, uvs);
            Vector3[] vertices = mesh.vertices;
            for (int i = 0; i < uvs.Count; i++)
            {
                if (uvs[i].x >= 15f || uvs[i].y > 0.001f) continue; // leaf blades, bottom row only
                var root = new Vector2(uvs[i].z, uvs[i].w);
                Assert.That(Vector2.Distance(root, new Vector2(vertices[i].x, vertices[i].z)), Is.LessThan(0.1f));
                Assert.That(vertices[i].y, Is.EqualTo(0f).Within(1e-4f));
            }
        }

        [Test]
        public void TrailBufferMatchesShaderArraySize()
        {
            string hlsl = System.IO.File.ReadAllText("Assets/_Project/Art/Environment/Autumn/Wind/AutumnGpuGrass.hlsl");
            StringAssert.Contains($"#define AUTUMN_GRASS_TRAIL {AutumnGpuGrass.TrailSize}", hlsl);
        }

        [Test]
        public void DisablingGpuRendererRestoresPreviousLegacyVisibility()
        {
            if (!SystemInfo.supportsInstancing) Assert.Ignore("GPU instancing unsupported on this test device.");
            var owner = new GameObject("GPU Grass Test (temporary)");
            try
            {
                var legacy = new GameObject("Legacy Test Renderer", typeof(MeshRenderer));
                legacy.transform.SetParent(owner.transform);
                var renderer = legacy.GetComponent<MeshRenderer>();
                var grass = owner.AddComponent<AutumnGpuGrass>();
                grass.Configure(Data(), null, new[] { legacy });
                Assert.That(renderer.forceRenderingOff, Is.True);
                grass.enabled = false;
                Assert.That(renderer.forceRenderingOff, Is.False);
                renderer.forceRenderingOff = true;
                grass.enabled = true;
                grass.enabled = false;
                Assert.That(renderer.forceRenderingOff, Is.True, "A pre-existing hidden renderer must stay hidden.");
            }
            finally { Object.DestroyImmediate(owner); }
        }
    }
}
