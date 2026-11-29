using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace TanShadow.Spring
{
    // Слой оптимизации Spring_Qinglong (собирает Tools/Tan Shadow/Spring/Optimization).
    // 1. Статические скалы рисуются GPU-инстансингом по парам меш × материал с LOD на каждый инстанс
    //    (по образцу осенней AutumnGpuGrass). LOD0 — исходный меш, поэтому геометрия не дублируется.
    //    Тень скал рисуют не инстансы, а объединённые теневые прокси (LOD1/LOD2, один материал) в batches:
    //    их HDRP отсекает по каскадам почанково, а инстансы с общими bounds попадали бы во все каскады.
    // 2. Уникальные альфа-меши (плющ, орхидеи) объединены по чанкам в дочернем объекте batches.
    // Исходные объекты, компоненты и коллайдеры не меняются: пока компонент включён, их рендеринг
    // подавлен временным Renderer.forceRenderingOff, который не сериализуется. Выключение компонента
    // возвращает прежние значения. Активность batches переключает меню вместе с компонентом.
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class SpringOptimizationLayer : MonoBehaviour
    {
        [Tooltip("Исходники, которые заменяют инстансы")]
        [SerializeField] Renderer[] sources = Array.Empty<Renderer>();
        [Tooltip("Исходники, которые заменяют объединённые чанки batches")]
        [SerializeField] Renderer[] batchedSources = Array.Empty<Renderer>();
        [SerializeField] GameObject batches;
        [SerializeField] SpringInstanceSet instances;
        [Header("LOD инстансов: доля высоты экрана [Tbd]")]
        [SerializeField, Range(0f, 1f)] float lod1Below = 0.25f;
        [SerializeField, Range(0f, 1f)] float lod2Below = 0.08f;
        [SerializeField, Range(0f, 1f)] float cullBelow = 0.005f;
        [Tooltip("[Tbd] Тени инстансов рисуются ближе этой дистанции. 0 — брать HDRP maxShadowDistance")]
        [SerializeField, Min(0f)] float shadowRange;

        // Unity's default instancing layout carries objectToWorld and worldToObject.
        const int BatchSize = 511;
        const int Lods = 3;
        readonly Dictionary<Renderer, bool> hidden = new();
        readonly Dictionary<Material, Material> instanced = new();
        readonly Plane[] planes = new Plane[6];
        // [lod] — с тенями исходника, [Lods + lod] — без теней, [2·Lods + lod] — только тень (вне кадра).
        readonly List<Matrix4x4>[] lists = new List<Matrix4x4>[Lods * 3];
        bool warned;

        public IReadOnlyList<Renderer> Sources => sources;
        public IReadOnlyList<Renderer> BatchedSources => batchedSources;
        public GameObject Batches => batches;
        public SpringInstanceSet Instances => instances;

        public void Configure(Renderer[] instancedSources, Renderer[] chunkSources, GameObject batchRoot, SpringInstanceSet set)
        {
            Restore();
            sources = instancedSources ?? Array.Empty<Renderer>();
            batchedSources = chunkSources ?? Array.Empty<Renderer>();
            batches = batchRoot;
            instances = set;
            if (isActiveAndEnabled) Apply();
        }

        void OnEnable()
        {
            RenderPipelineManager.beginCameraRendering += Render;
            Apply();
        }

        void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= Render;
            Restore();
            foreach (var copy in instanced.Values)
                if (copy) DestroyCopy(copy);
            instanced.Clear();
        }

        // Рантайм-копии материалов с включённым instancing: исходные материалы не меняются.
        static void DestroyCopy(Material copy)
        {
            if (Application.isPlaying) Destroy(copy);
            else DestroyImmediate(copy);
        }

        bool HasInstances => instances && instances.batches != null && instances.batches.Length > 0;

        // Прятать исходники можно только когда есть чем их заменить.
        void Apply()
        {
            if (HasInstances && SystemInfo.supportsInstancing) Hide(sources);
            if (batches && batches.activeInHierarchy) Hide(batchedSources);
        }

        void Hide(Renderer[] list)
        {
            foreach (var renderer in list)
            {
                if (!renderer || hidden.ContainsKey(renderer)) continue;
                hidden.Add(renderer, renderer.forceRenderingOff);
                renderer.forceRenderingOff = true;
            }
        }

        void Restore()
        {
            foreach (var pair in hidden)
                if (pair.Key) pair.Key.forceRenderingOff = pair.Value;
            hidden.Clear();
        }

        Material Instanced(Material source)
        {
            if (!instanced.TryGetValue(source, out var copy) || !copy)
            {
                copy = new Material(source) { name = source.name + " (instanced)", hideFlags = HideFlags.HideAndDontSave, enableInstancing = true };
                instanced[source] = copy;
            }
#if UNITY_EDITOR
            // В редакторе держим копию в синхроне с исходным материалом (его могут править на лету).
            else if (!Application.isPlaying)
            {
                copy.CopyPropertiesFromMaterial(source);
                copy.enableInstancing = true;
            }
#endif
            return copy;
        }

        float ShadowRange(Camera camera)
        {
            if (shadowRange > 0f) return shadowRange;
            var settings = VolumeManager.instance.stack.GetComponent<HDShadowSettings>();
            return settings ? Mathf.Min(settings.maxShadowDistance.value, camera.farClipPlane) : 150f;
        }

        void Render(ScriptableRenderContext context, Camera camera)
        {
            if (!HasInstances || hidden.Count == 0 || !camera || camera.cameraType == CameraType.Preview) return;
#if UNITY_EDITOR
            if (UnityEditor.SceneVisibilityManager.instance.IsHidden(gameObject)) return;
#endif
            if (!SystemInfo.supportsInstancing)
            {
                Restore();
                if (!warned) Debug.LogWarning("Instancing unsupported: spring rocks fall back to the original renderers.", this);
                warned = true;
                return;
            }

            GeometryUtility.CalculateFrustumPlanes(camera, planes);
            Vector3 eye = camera.transform.position;
            float range = ShadowRange(camera);
            // Доля высоты экрана, как у LODGroup: size / (2 · d · tan(fov/2)), с учётом lodBias.
            float screen = camera.orthographic
                ? 1f / Mathf.Max(0.01f, 2f * camera.orthographicSize)
                : 1f / Mathf.Max(0.01f, 2f * Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad));
            screen *= QualitySettings.lodBias;

            for (int i = 0; i < lists.Length; i++) lists[i] ??= new List<Matrix4x4>();
            foreach (var batch in instances.batches)
            {
                if (batch.material == null || batch.lods == null || batch.lods.Length == 0 || batch.lods[0] == null) continue;
                var shadows = batch.shadowProxy ? ShadowCastingMode.Off : batch.shadows;
                bool castsShadows = shadows != ShadowCastingMode.Off;
                bool shadowOnly = shadows == ShadowCastingMode.ShadowsOnly;
                if (!GeometryUtility.TestPlanesAABB(planes, batch.total) &&
                    (!castsShadows || batch.total.SqrDistance(eye) > range * range)) continue;

                foreach (var list in lists) list.Clear();
                for (int i = 0; i < batch.instances.Length; i++)
                {
                    var b = batch.bounds[i];
                    float distance = camera.orthographic ? 1f : Mathf.Sqrt(b.SqrDistance(eye));
                    float relative = batch.sizes[i] * screen / Mathf.Max(distance, 0.01f);
                    if (relative < cullBelow) continue;
                    int lod = relative >= lod1Below ? 0 : relative >= lod2Below ? 1 : 2;
                    bool inShadowRange = castsShadows && distance < range;
                    if (GeometryUtility.TestPlanesAABB(planes, b))
                    {
                        if (shadowOnly) { if (inShadowRange) lists[2 * Lods + lod].Add(batch.instances[i]); }
                        else lists[(inShadowRange ? 0 : Lods) + lod].Add(batch.instances[i]);
                    }
                    // Вне кадра скала всё ещё может отбрасывать тень в кадр: рисуем её только в тени.
                    else if (inShadowRange)
                        lists[2 * Lods + lod].Add(batch.instances[i]);
                }

                var parameters = new RenderParams(Instanced(batch.material))
                {
                    camera = camera, layer = batch.layer, receiveShadows = batch.receiveShadows,
                    lightProbeUsage = batch.lightProbes, reflectionProbeUsage = batch.reflectionProbes,
                    renderingLayerMask = batch.renderingLayers, motionVectorMode = MotionVectorGenerationMode.Camera,
                    worldBounds = batch.total
                };
                for (int l = 0; l < lists.Length; l++)
                {
                    var list = lists[l];
                    if (list.Count == 0) continue;
                    int lod = l % Lods;
                    var mesh = lod < batch.lods.Length && batch.lods[lod] ? batch.lods[lod] : batch.lods[0];
                    parameters.shadowCastingMode = (l / Lods) switch
                    {
                        0 => shadows,
                        1 => ShadowCastingMode.Off,
                        _ => ShadowCastingMode.ShadowsOnly
                    };
                    for (int start = 0; start < list.Count; start += BatchSize)
                        Graphics.RenderMeshInstanced(parameters, mesh, batch.submesh, list, Mathf.Min(BatchSize, list.Count - start), start);
                }
            }
        }
    }
}
