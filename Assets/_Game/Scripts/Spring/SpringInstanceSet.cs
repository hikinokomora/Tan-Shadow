using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace TanShadow.Spring
{
    // Запечённые инстансы статических скал Spring_Qinglong для SpringOptimizationLayer.
    // Собирает Tools/Tan Shadow/Spring/Optimization/Build. LOD0 — исходный меш (без копии),
    // LOD1/LOD2 — меши, сгенерированные встроенным MeshLodUtility.
    public sealed class SpringInstanceSet : ScriptableObject
    {
        [Serializable]
        public sealed class Batch
        {
            public string name;
            public Mesh[] lods = new Mesh[3];
            public int submesh;
            public Material material;
            public ShadowCastingMode shadows;
            [Tooltip("Тень рисуют объединённые теневые прокси в batches, сами инстансы тень не отбрасывают")]
            public bool shadowProxy;
            public bool receiveShadows = true;
            public int layer;
            public uint renderingLayers = 1;
            public LightProbeUsage lightProbes = LightProbeUsage.BlendProbes;
            public ReflectionProbeUsage reflectionProbes = ReflectionProbeUsage.BlendProbes;
            public Matrix4x4[] instances = Array.Empty<Matrix4x4>();
            public Bounds[] bounds = Array.Empty<Bounds>();
            public float[] sizes = Array.Empty<float>();
            public Bounds total;
        }

        public Batch[] batches = Array.Empty<Batch>();
        public int sourceRenderers;
    }
}
