using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShadowTan.Gameplay.Autumn
{
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class AutumnGpuGrass : MonoBehaviour
    {
        [SerializeField] AutumnGpuGrassData data;
        [SerializeField] Transform actor;
        [Tooltip("Large pushers, e.g. the tiger. Inactive objects do not push.")]
        [SerializeField] Transform[] largeActors = Array.Empty<Transform>();
        [SerializeField] GameObject[] replacedRoots = Array.Empty<GameObject>();
        [SerializeField, Min(1f)] float nearDistance = 22f;
        [SerializeField, Min(1f)] float middleDistance = 48f;
        [SerializeField, Min(1f)] float drawDistance = 115f;

        // Unity's default instancing layout includes both objectToWorld and worldToObject.
        const int BatchSize = 511;
        // Must match AUTUMN_GRASS_TRAIL in AutumnGpuGrass.hlsl.
        public const int TrailSize = 24;
        const int MaxPushers = 4;
        static readonly int ObserverId = Shader.PropertyToID("_AutumnGrassObserver");
        static readonly int TrailId = Shader.PropertyToID("_AutumnGrassPushers");
        static readonly int TrailForceId = Shader.PropertyToID("_AutumnGrassPusherForces");
        readonly Plane[] planes = new Plane[6];
        readonly Dictionary<Renderer, bool> hidden = new();
        readonly List<CachedPatch> patches = new();
        readonly Vector4[] trail = new Vector4[TrailSize];
        readonly Vector4[] trailForce = new Vector4[TrailSize];
        readonly Sample[] history = new Sample[TrailSize - MaxPushers];
        readonly Vector3[] lastRecorded = new Vector3[MaxPushers];
        readonly bool[] hasRecorded = new bool[MaxPushers];
        int historyNext;
        MaterialPropertyBlock properties;
        Matrix4x4 cachedTransform;
        AutumnGpuGrassData cachedData;
        bool warned;

        sealed class CachedPatch
        {
            internal Bounds Bounds;
            internal Matrix4x4[] Instances;
        }

        struct Sample
        {
            internal Vector3 Position;
            internal Vector2 Direction;
            internal float Radius;
            internal float Time;
            internal bool Valid;
        }

        public void Configure(AutumnGpuGrassData source, Transform interactor, GameObject[] replaced,
            Transform[] large = null)
        {
            Restore();
            data = source;
            actor = interactor;
            largeActors = large ?? Array.Empty<Transform>();
            replacedRoots = replaced;
            if (isActiveAndEnabled) Rebuild();
            else cachedData = null;
        }

        void OnEnable()
        {
            RenderPipelineManager.beginCameraRendering += Render;
            ClearTrail();
            Rebuild();
        }

        void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= Render;
            Restore();
            patches.Clear();
            cachedData = null;
            ClearTrail();
            Shader.SetGlobalVectorArray(TrailId, trail);
            Shader.SetGlobalVectorArray(TrailForceId, trailForce);
        }

        void OnValidate() => cachedData = null;

        void Update()
        {
            if (!data) return;
            if (!Application.IsPlaying(gameObject))
            {
                ClearTrail();
            }
            else
            {
                float now = Time.time;
                int slot = 0;
                Push(actor, data.heroineRadius, 0, now, ref slot);
                for (int i = 0; i < largeActors.Length && i < MaxPushers - 1; i++)
                    Push(largeActors[i], data.tigerRadius, i + 1, now, ref slot);
                // Oldest first: the few samples about to be overwritten fade out instead of popping.
                for (int i = 0, rank = 0; i < history.Length && slot < TrailSize; i++)
                {
                    var sample = history[(historyNext + i) % history.Length];
                    if (!sample.Valid) continue;
                    float strength = Recovery(now - sample.Time) * Mathf.Clamp01(++rank / 4f);
                    if (Mathf.Abs(strength) < 0.01f) continue;
                    Write(slot++, sample.Position, sample.Radius, sample.Direction, strength);
                }
                for (; slot < TrailSize; slot++) Write(slot, Vector3.zero, 0.001f, Vector2.zero, 0f);
            }
            Shader.SetGlobalVectorArray(TrailId, trail);
            Shader.SetGlobalVectorArray(TrailForceId, trailForce);
        }

        // Current pusher position at full strength; leaves a fading sample every trailSpacing metres.
        void Push(Transform pusher, float radius, int index, float now, ref int slot)
        {
            if (!pusher || !pusher.gameObject.activeInHierarchy)
            {
                hasRecorded[index] = false;
                return;
            }
            Vector3 position = pusher.position;
            Vector3 travel = hasRecorded[index] ? position - lastRecorded[index] : Vector3.zero;
            Vector2 direction = new Vector2(travel.x, travel.z);
            direction = direction.sqrMagnitude > 1e-6f ? direction.normalized : Vector2.zero;
            if (!hasRecorded[index] || travel.sqrMagnitude >= data.trailSpacing * data.trailSpacing)
            {
                history[historyNext] = new Sample
                    { Position = position, Direction = direction, Radius = radius, Time = now, Valid = true };
                historyNext = (historyNext + 1) % history.Length;
                lastRecorded[index] = position;
                hasRecorded[index] = true;
            }
            Write(slot++, position, radius, direction, 1f);
        }

        float Recovery(float age)
        {
            float decay = Mathf.Exp(-age / data.recoverTime);
            float spring = data.springOvershoot * Mathf.Exp(-age * 1.4f) * Mathf.Sin(age * data.springFrequency);
            return data.trailHold * decay - spring;
        }

        void Write(int slot, Vector3 position, float radius, Vector2 direction, float strength)
        {
            trail[slot] = new Vector4(position.x, position.y, position.z, radius);
            trailForce[slot] = new Vector4(direction.x, direction.y, strength, 0f);
        }

        void ClearTrail()
        {
            Array.Clear(history, 0, history.Length);
            Array.Clear(hasRecorded, 0, hasRecorded.Length);
            historyNext = 0;
            for (int i = 0; i < TrailSize; i++) Write(i, Vector3.zero, 0.001f, Vector2.zero, 0f);
        }

        void Rebuild()
        {
            patches.Clear();
            Restore();
            if (!data || !data.Material || data.Lods.Length != 3 ||
                !data.Lods[0] || !data.Lods[1] || !data.Lods[2] || !SystemInfo.supportsInstancing)
                return; // Leave the original grass visible on unsupported hardware/incomplete setup.

            properties ??= new MaterialPropertyBlock();
            cachedTransform = transform.localToWorldMatrix;
            cachedData = data;
            foreach (var patch in data.Patches)
            {
                var matrices = new Matrix4x4[patch.Instances.Length];
                for (int i = 0; i < matrices.Length; i++) matrices[i] = cachedTransform * patch.Instances[i];
                var b = patch.Bounds;
                Vector3 x = cachedTransform.MultiplyVector(new Vector3(b.extents.x, 0, 0));
                Vector3 y = cachedTransform.MultiplyVector(new Vector3(0, b.extents.y, 0));
                Vector3 z = cachedTransform.MultiplyVector(new Vector3(0, 0, b.extents.z));
                Vector3 extents = new(Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
                    Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y), Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z));
                patches.Add(new CachedPatch { Instances = matrices,
                    Bounds = new Bounds(cachedTransform.MultiplyPoint3x4(b.center), extents * 2f) });
            }

            foreach (var root in replacedRoots)
            {
                if (!root) continue;
                foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                    if (!hidden.ContainsKey(renderer))
                    {
                        hidden.Add(renderer, renderer.forceRenderingOff);
                        renderer.forceRenderingOff = true;
                    }
            }
        }

        void Restore()
        {
            foreach (var pair in hidden) if (pair.Key) pair.Key.forceRenderingOff = pair.Value;
            hidden.Clear();
        }

        void Render(ScriptableRenderContext context, Camera camera)
        {
            if (!camera || camera.cameraType is CameraType.Preview or CameraType.Reflection ||
                (camera.cullingMask & (1 << gameObject.layer)) == 0) return;
#if UNITY_EDITOR
            if (UnityEditor.SceneVisibilityManager.instance.IsHidden(gameObject)) return;
#endif
            if (cachedData != data || cachedTransform != transform.localToWorldMatrix) Rebuild();
            if (patches.Count == 0) return;
            if (!data.Material.enableInstancing || !data.Material.shader.isSupported)
            {
                Restore();
                if (!warned) Debug.LogWarning("GPU grass shader/instancing unavailable; original grass restored.", this);
                warned = true;
                return;
            }
            if (warned) { Rebuild(); warned = false; }

            GeometryUtility.CalculateFrustumPlanes(camera, planes);
            Vector3 observer = camera.transform.position;
            properties.SetVector(ObserverId, new Vector4(observer.x, observer.y, observer.z, drawDistance));
            var parameters = new RenderParams(data.Material)
            {
                camera = camera, layer = gameObject.layer, matProps = properties,
                receiveShadows = true, shadowCastingMode = ShadowCastingMode.On,
                lightProbeUsage = LightProbeUsage.BlendProbes,
                motionVectorMode = MotionVectorGenerationMode.Camera
            };
            foreach (var patch in patches)
            {
                float distance2 = patch.Bounds.SqrDistance(observer);
                if (distance2 > drawDistance * drawDistance || !GeometryUtility.TestPlanesAABB(planes, patch.Bounds)) continue;
                int lod = distance2 < nearDistance * nearDistance ? 0 : distance2 < middleDistance * middleDistance ? 1 : 2;
                // Nested prefix keeps the same roots in every LOD. Far blades widen, not multiply.
                float distance = Mathf.Sqrt(distance2);
                float density = distance < middleDistance
                    ? Mathf.Lerp(1f, 0.62f, Mathf.InverseLerp(nearDistance, middleDistance, distance))
                    : Mathf.Lerp(0.62f, 0.34f, Mathf.InverseLerp(middleDistance, drawDistance, distance));
                int count = Mathf.CeilToInt(patch.Instances.Length * density);
                parameters.worldBounds = patch.Bounds;
                parameters.shadowCastingMode = lod < 2 ? ShadowCastingMode.On : ShadowCastingMode.Off;
                for (int start = 0; start < count; start += BatchSize)
                    Graphics.RenderMeshInstanced(parameters, data.Lods[lod], 0, patch.Instances,
                        Mathf.Min(BatchSize, count - start), start);
            }
        }
    }
}
