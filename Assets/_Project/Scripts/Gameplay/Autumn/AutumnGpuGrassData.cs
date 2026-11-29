using System;
using ShadowTan.Core.Data;
using UnityEngine;

namespace ShadowTan.Gameplay.Autumn
{
    // Placement is baked once in the editor; animation and instancing stay on the GPU.
    public sealed class AutumnGpuGrassData : ScriptableObject
    {
        [Serializable]
        public sealed class Patch
        {
            public string Name;
            public Bounds Bounds;
            public Matrix4x4[] Instances;
        }

        public Patch[] Patches = Array.Empty<Patch>();
        public Mesh[] Lods = Array.Empty<Mesh>();
        public Material Material;
        public int InstanceCount;

        [Header("Interaction")]
        [Tooltip("Radius around the heroine in which blades lay down (m)."), Tbd("арт-проход травы")]
        [Min(0.1f)] public float heroineRadius = 1.1f;
        [Tooltip("Radius around the tiger in which blades lay down (m)."), Tbd("арт-проход травы")]
        [Min(0.1f)] public float tigerRadius = 2.4f;
        [Tooltip("A trail sample is recorded after the pusher moves this far (m)."), Tbd("арт-проход травы")]
        [Min(0.05f)] public float trailSpacing = 0.8f;
        [Tooltip("How flat the grass stays right behind the pusher (0..1)."), Tbd("арт-проход травы")]
        [Range(0f, 1f)] public float trailHold = 0.7f;
        [Tooltip("Time for flattened grass to stand back up, e-folding (s)."), Tbd("арт-проход травы")]
        [Min(0.1f)] public float recoverTime = 3.2f;
        [Tooltip("Spring overshoot when blades stand back up (0..1)."), Tbd("арт-проход травы")]
        [Range(0f, 1f)] public float springOvershoot = 0.3f;
        [Tooltip("Spring oscillation frequency while standing back up (rad/s)."), Tbd("арт-проход травы")]
        [Min(0f)] public float springFrequency = 6.5f;
    }
}
