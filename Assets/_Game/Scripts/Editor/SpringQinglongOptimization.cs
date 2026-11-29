using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TanShadow.Spring;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

// Слой оптимизации Spring_Qinglong по образцу осенней локации. Статические скалы без LOD рисуются
// GPU-инстансингом (LOD0 — исходный меш, LOD1/LOD2 — встроенный MeshLodUtility), тонкая альфа-листва
// (плющ, орхидеи) объединяется по чанкам и материалам. Исходные объекты, компоненты и коллайдеры
// не удаляются и не меняются; их рендеринг подавляет SpringOptimizationLayer (временный forceRenderingOff).
// Повторный запуск перезаписывает только свои объекты и ассеты с детерминированными именами.
public static class SpringQinglongOptimization
{
    const string Menu = "Tools/Tan Shadow/Spring/Optimization/";
    const string ScenePath = "Assets/_Game/Scenes/Spring_Qinglong.unity";
    const string Folder = "Assets/_Game/Art/Spring/Optimization/Generated";
    const string InstancedFolder = Folder + "/Instanced";
    const string InstanceSetPath = Folder + "/SpringInstances.asset";
    const string ShadowsFolder = Folder + "/Shadows";
    const string ShadowMaterialPath = Folder + "/M_SpringShadowProxy.mat";
    // [Tbd] Чанк теневых прокси меньше чанка листвы: мельче отсечение по каскадам.
    const float ShadowChunkSize = 60f;
    const float ShadowLod1Height = 0.3f;
    const string RootName = "Spring_Qinglong_Optimization";
    const string BatchesName = "Batches";
    const string ReportPath = "Logs/SpringQinglongOptimization.md";

    // [Tbd] Размер чанка и пороги LOD (как у осеннего ForestBake: 0.60 / 0.15 / 0.03). У сканов почти у каждого
    // свой материал: при 60 м получалось 440 групп на 726 исходников, при 120 м — 270, каньон ~240 × 600 м.
    const float ChunkSize = 120f;
    static readonly float[] LodHeights = { 0.60f, 0.15f, 0.03f };
    // [Tbd] Тонкая альфа-листва (плющ, орхидеи) не децимируется: одна ступень и отсечение по размеру на экране.
    const float FoliageCullHeight = 0.02f;
    // Уровни встроенного генератора MeshLodUtility (каждый ≈ вдвое меньше треугольников): LOD1 = 1, LOD2 = 2.
    static readonly int[] GeneratedLevels = { 0, 1, 2 };

    // Компоненты-предки, которые не управляют рендерерами окружения (проверено аудитом).
    static readonly HashSet<string> SafeAncestorScripts = new(StringComparer.Ordinal)
        { "SpringDragonEncounter", "YinYangCover", "QinglongRockTone", "SpringEnvironmentStyle" };
    // Меши крыш укрытий ищет QinglongPatrolRouteBaker по имени и Renderer.enabled — не трогаем.
    static readonly string[] RoofNames = { "Beach_Rock_Formation", "Icelandic_Rock_taclb" };

    [MenuItem(Menu + "Audit Scene")]
    public static void Audit() => WithScene(scene =>
    {
        var plan = Plan(scene);
        File.WriteAllText(ReportPath, plan.Report());
        Debug.Log($"Spring optimization audit: {plan.Sources.Count} renderers to batch into {plan.Groups.Count} chunk groups, " +
                  $"{plan.Skipped.Count} skipped. Report: {ReportPath}");
    }, save: false);

    [MenuItem(Menu + "Build LODs")]
    public static void BuildLods() => WithScene(scene =>
    {
        var plan = Plan(scene);
        int built = BuildSourceLods(plan, out var report);
        Debug.Log($"Spring optimization: LOD chains for {built} source meshes.\n{report}");
    }, save: false);

    [MenuItem(Menu + "Build Batches")]
    public static void BuildBatches() => WithScene(scene =>
    {
        var plan = Plan(scene);
        BuildSourceLods(plan, out _);
        var report = Build(scene, plan);
        File.WriteAllText(ReportPath, plan.Report() + "\n" + report);
        Debug.Log($"Spring optimization built.\n{report}");
    }, save: true);

    [MenuItem(Menu + "Toggle Optimization")]
    public static void Toggle() => WithScene(scene =>
    {
        var layer = Layer(scene) ?? throw new InvalidOperationException("Build Batches first.");
        SetEnabled(layer, !layer.enabled);
        Debug.Log($"Spring optimization {(layer.enabled ? "ON (batches)" : "OFF (original renderers)")}.");
    }, save: true);

    [MenuItem(Menu + "Revert Optimization")]
    public static void Revert() => WithScene(scene =>
    {
        var layer = Layer(scene);
        if (!layer) { Debug.Log("Spring optimization: nothing to revert."); return; }
        SetEnabled(layer, false);
        Debug.Log("Spring optimization reverted: original renderers visible, batches inactive. " +
                  "Generated assets and the inactive layer stay for a later rebuild.");
    }, save: true);

    static void SetEnabled(SpringOptimizationLayer layer, bool on)
    {
        Undo.RecordObject(layer, "Toggle spring optimization");
        if (layer.Batches) Undo.RecordObject(layer.Batches, "Toggle spring optimization");
        if (on)
        {
            if (layer.Batches) layer.Batches.SetActive(true);
            layer.enabled = false; // перевызвать OnEnable после активации батчей
            layer.enabled = true;
        }
        else
        {
            layer.enabled = false;
            if (layer.Batches) layer.Batches.SetActive(false);
        }
        EditorUtility.SetDirty(layer);
        EditorSceneManager.MarkSceneDirty(layer.gameObject.scene);
    }

    static SpringOptimizationLayer Layer(Scene scene) => scene.GetRootGameObjects()
        .Select(g => g.GetComponent<SpringOptimizationLayer>()).FirstOrDefault(l => l);

    static void WithScene(Action<Scene> action, bool save)
    {
        var scene = SceneManager.GetActiveScene();
        if (scene.path != ScenePath || EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Open Spring_Qinglong in Edit Mode.");
        action(scene);
        if (!save) return;
        EditorSceneManager.MarkSceneDirty(scene);
        if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Could not save " + ScenePath);
    }

    // ------------------------------------------------------------------ plan

    enum Kind { Solid, Foliage }

    readonly struct GroupKey : IEquatable<GroupKey>
    {
        internal readonly Vector2Int Chunk;
        internal readonly Material Material;
        internal readonly ShadowCastingMode Shadows;
        internal readonly bool Receive;
        internal readonly int Layer;
        internal readonly uint RenderingLayers;
        internal readonly LightProbeUsage Probes;
        internal readonly ReflectionProbeUsage Reflections;

        internal GroupKey(Vector2Int chunk, Material material, Renderer r)
        {
            Chunk = chunk;
            Material = material;
            Shadows = r.shadowCastingMode;
            Receive = r.receiveShadows;
            Layer = r.gameObject.layer;
            RenderingLayers = r.renderingLayerMask;
            Probes = r.lightProbeUsage;
            Reflections = r.reflectionProbeUsage;
        }

        GroupKey(GroupKey o, Vector2Int chunk)
        {
            this = o;
            Chunk = chunk;
        }

        internal GroupKey WithoutChunk() => new(this, Vector2Int.zero);

        public bool Equals(GroupKey o) => Chunk == o.Chunk && Material == o.Material && Shadows == o.Shadows &&
            Receive == o.Receive && Layer == o.Layer && RenderingLayers == o.RenderingLayers &&
            Probes == o.Probes && Reflections == o.Reflections;
        public override bool Equals(object obj) => obj is GroupKey o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(Chunk, Material,
            (int)Shadows, Receive, Layer, RenderingLayers, (int)Probes, (int)Reflections);
    }

    sealed class Part
    {
        internal MeshRenderer Renderer;
        internal Mesh Mesh;
        internal int Submesh;
        internal Matrix4x4 Matrix;
    }

    sealed class Group
    {
        internal GroupKey Key;
        internal Kind Kind;
        internal string Name;
        internal readonly List<Part> Parts = new();
    }

    sealed class PlanData
    {
        internal readonly List<MeshRenderer> Sources = new();
        internal readonly List<Group> Groups = new();
        internal readonly List<(string path, string reason)> Skipped = new();
        internal readonly Dictionary<Mesh, int[][][]> Lods = new(); // mesh -> submesh -> level -> indices

        internal string Report()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Spring_Qinglong optimization plan");
            sb.AppendLine($"Batched renderers: {Sources.Count}; chunk groups: {Groups.Count}; skipped renderers: {Skipped.Count}.");
            sb.AppendLine("## Skipped by reason");
            foreach (var g in Skipped.GroupBy(s => s.reason).OrderByDescending(g => g.Count()))
                sb.AppendLine($"- {g.Key}: {g.Count()}");
            sb.AppendLine("## Groups");
            foreach (var g in Groups)
                sb.AppendLine($"- {g.Name}: {g.Parts.Count} parts, {g.Kind}, material {g.Key.Material.name}, shadows {g.Key.Shadows}");
            sb.AppendLine("## Skipped renderers");
            foreach (var s in Skipped.Where(s => s.reason != "under LODGroup (foliage/plants)").OrderBy(s => s.path))
                sb.AppendLine($"- {s.path} — {s.reason}");
            return sb.ToString();
        }
    }

    static string PathOf(Transform t)
    {
        var names = new List<string>();
        for (; t; t = t.parent) names.Insert(0, t.name);
        return string.Join("/", names);
    }

    // Пока слой включён, исходники скрыты его forceRenderingOff; на время планирования он приостанавливается,
    // иначе повторная сборка приняла бы их за уже скрытые и пропустила.
    static PlanData Plan(Scene scene)
    {
        var layer = Layer(scene);
        bool wasEnabled = layer && layer.enabled;
        if (wasEnabled) layer.enabled = false;
        try { return PlanVisible(scene); }
        finally { if (wasEnabled) layer.enabled = true; }
    }

    static PlanData PlanVisible(Scene scene)
    {
        var plan = new PlanData();
        var stones = new List<Transform>();
        foreach (var route in scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<QinglongPatrolRoute>(true)))
        {
            var shelters = new SerializedObject(route).FindProperty("shelters");
            for (int i = 0; shelters != null && i < shelters.arraySize; i++)
                if (shelters.GetArrayElementAtIndex(i).FindPropertyRelative("stone").objectReferenceValue is Collider c)
                    stones.Add(c.transform);
        }

        var groups = new Dictionary<GroupKey, Group>();
        foreach (var root in scene.GetRootGameObjects())
        {
            if (root.name == RootName) continue;
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                string reason = SkipReason(r, stones);
                if (reason != null)
                {
                    // Неактивное и выключенное в отчёт не пишем — это не кандидаты, а состояние сцены.
                    if (reason != "inactive/disabled") plan.Skipped.Add((PathOf(r.transform), reason));
                    continue;
                }

                var mesh = r.GetComponent<MeshFilter>().sharedMesh;
                var materials = r.sharedMaterials;
                Vector3 c = r.bounds.center;
                var chunk = new Vector2Int(Mathf.FloorToInt(c.x / ChunkSize), Mathf.FloorToInt(c.z / ChunkSize));
                for (int s = 0; s < mesh.subMeshCount && s < materials.Length; s++)
                {
                    var key = new GroupKey(chunk, materials[s], r);
                    if (!groups.TryGetValue(key, out var group))
                        groups[key] = group = new Group { Key = key, Kind = KindOf(materials[s]) };
                    group.Parts.Add(new Part { Renderer = r, Mesh = mesh, Submesh = s, Matrix = r.localToWorldMatrix });
                }
                plan.Sources.Add(r);
            }
        }

        // Детерминированные имена: чанк + стабильный ключ материала и режима теней.
        foreach (var group in groups.Values)
        {
            string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(group.Key.Material));
            string material = string.IsNullOrEmpty(guid) ? group.Key.Material.name : guid.Substring(0, 8);
            group.Name = $"Chunk_{group.Key.Chunk.x}_{group.Key.Chunk.y}_{Sanitize(group.Key.Material.name)}_{material}" +
                         $"_{(int)group.Key.Shadows}{(group.Key.Receive ? "r" : "n")}{group.Key.Layer}";
            group.Parts.Sort((a, b) => string.CompareOrdinal(PathOf(a.Renderer.transform) + a.Submesh,
                PathOf(b.Renderer.transform) + b.Submesh));
            plan.Groups.Add(group);
        }
        plan.Groups.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return plan;
    }

    static string Sanitize(string name) => new string(name.Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray());

    static Kind KindOf(Material m) =>
        m.IsKeywordEnabled("_ALPHATEST_ON") || m.renderQueue >= (int)RenderQueue.AlphaTest ? Kind.Foliage : Kind.Solid;

    static string SkipReason(MeshRenderer r, List<Transform> stones)
    {
        if (!r.enabled || !r.gameObject.activeInHierarchy) return "inactive/disabled";
        if (r.gameObject.hideFlags != HideFlags.None) return "hidden/runtime object";
        if (r.forceRenderingOff) return "rendering already forced off";
        if (r.GetComponentInParent<LODGroup>(true)) return "under LODGroup (foliage/plants)";
        var filter = r.GetComponent<MeshFilter>();
        if (!filter || !filter.sharedMesh) return "no mesh";
        if (r.sharedMaterials.Length == 0 || r.sharedMaterials.Any(m => !m)) return "missing material";
        if (r.sharedMaterials.Any(m => m.renderQueue >= (int)RenderQueue.GeometryLast + 1)) return "transparent (puddles/water)";
        if (r.lightmapIndex >= 0 && r.lightmapIndex < 0xFFFE) return "lightmapped";
        if (r.HasPropertyBlock()) return "has MaterialPropertyBlock";
        if (r.GetComponentInParent<SkinnedMeshRenderer>(true) || r.GetComponentInParent<Animator>(true) ||
            r.GetComponentInParent<ParticleSystem>(true)) return "animated/skinned/VFX hierarchy";
        foreach (var behaviour in r.GetComponents<MonoBehaviour>())
            if (behaviour) return $"own script {behaviour.GetType().Name}";
        for (var t = r.transform.parent; t; t = t.parent)
            foreach (var behaviour in t.GetComponents<MonoBehaviour>())
                if (behaviour && !SafeAncestorScripts.Contains(behaviour.GetType().Name))
                    return $"managed by {behaviour.GetType().Name} on {t.name}";
        foreach (var stone in stones)
            if (r.transform == stone || r.transform.IsChildOf(stone) || stone.IsChildOf(r.transform))
                return "patrol shelter stone (QinglongPatrolRoute)";
        for (var t = r.transform; t; t = t.parent)
            if (RoofNames.Any(n => t.name.StartsWith(n, StringComparison.Ordinal)))
                return "patrol roof mesh (QinglongPatrolRouteBaker)";
        return null;
    }

    // ------------------------------------------------------------------ source LODs

    // Встроенный генератор Mesh LOD (UnityEditor.MeshLodUtility) на рабочей копии исходного меша;
    // исходные FBX и их настройки импорта не меняются. Индексы уровней сохраняются в плане.
    static int BuildSourceLods(PlanData plan, out string report)
    {
        var sb = new StringBuilder();
        int built = 0;
        foreach (var mesh in plan.Groups.Where(g => g.Kind == Kind.Solid).SelectMany(g => g.Parts).Select(p => p.Mesh)
                     .Distinct().OrderBy(m => AssetDatabase.GetAssetPath(m) + m.name, StringComparer.Ordinal))
        {
            var scratch = new Mesh { name = "SpringOptimization scratch", hideFlags = HideFlags.HideAndDontSave };
            try
            {
                Read(mesh, out var data);
                Fill(scratch, data, data.Indices);
                MeshLodUtility.GenerateMeshLods(scratch, GeneratedLevels.Max() + 2);
                // Индексы уровней ссылаются на вершины исходника: генератор не должен был переставить буфер вершин.
                var generated = scratch.vertices;
                if (generated.Length != data.Positions.Length || generated[0] != data.Positions[0] ||
                    generated[^1] != data.Positions[^1])
                    throw new InvalidDataException($"MeshLodUtility reordered vertices of {mesh.name}; LOD indices would not match.");
                var levels = new int[mesh.subMeshCount][][];
                for (int s = 0; s < mesh.subMeshCount; s++)
                {
                    levels[s] = new int[GeneratedLevels.Length][];
                    for (int l = 0; l < GeneratedLevels.Length; l++)
                    {
                        int level = Mathf.Min(GeneratedLevels[l], scratch.lodCount - 1);
                        levels[s][l] = scratch.GetIndices(s, level, false);
                    }
                }
                plan.Lods[mesh] = levels;
                sb.AppendLine($"- {mesh.name}: {string.Join(" / ", GeneratedLevels.Select(l => levels.Sum(s => s[l].Length) / 3))} tris");
                built++;
            }
            finally { Object.DestroyImmediate(scratch); }
        }
        report = sb.ToString();
        return built;
    }

    sealed class MeshData
    {
        internal Vector3[] Positions;
        internal Vector3[] Normals;
        internal Vector4[] Tangents;
        internal readonly Vector4[][] Uvs = new Vector4[UvChannels][];
        internal readonly int[] UvDims = new int[UvChannels];
        internal Color[] Colors;
        internal int[][] Indices;
        internal Bounds Bounds;
    }

    const int UvChannels = 4;

    // Чтение вершин без изменения импорта: в редакторе AcquireReadOnlyMeshData работает и с нечитаемыми мешами.
    static void Read(Mesh mesh, out MeshData data)
    {
        using var array = Mesh.AcquireReadOnlyMeshData(mesh);
        var md = array[0];
        int n = md.vertexCount;
        data = new MeshData { Indices = new int[md.subMeshCount][], Bounds = mesh.bounds };
        using (var v = new Unity.Collections.NativeArray<Vector3>(n, Unity.Collections.Allocator.Temp))
        {
            md.GetVertices(v); data.Positions = v.ToArray();
            if (md.HasVertexAttribute(VertexAttribute.Normal)) { md.GetNormals(v); data.Normals = v.ToArray(); }
        }
        if (md.HasVertexAttribute(VertexAttribute.Tangent))
            using (var t = new Unity.Collections.NativeArray<Vector4>(n, Unity.Collections.Allocator.Temp))
            { md.GetTangents(t); data.Tangents = t.ToArray(); }
        using (var uv = new Unity.Collections.NativeArray<Vector4>(n, Unity.Collections.Allocator.Temp))
            for (int ch = 0; ch < UvChannels; ch++)
            {
                var attribute = VertexAttribute.TexCoord0 + ch;
                if (!md.HasVertexAttribute(attribute)) continue;
                md.GetUVs(ch, uv);
                data.Uvs[ch] = uv.ToArray();
                data.UvDims[ch] = md.GetVertexAttributeDimension(attribute);
            }
        if (md.HasVertexAttribute(VertexAttribute.Color))
            using (var c = new Unity.Collections.NativeArray<Color>(n, Unity.Collections.Allocator.Temp))
            { md.GetColors(c); data.Colors = c.ToArray(); }
        for (int s = 0; s < md.subMeshCount; s++)
        {
            var desc = md.GetSubMesh(s);
            using var idx = new Unity.Collections.NativeArray<int>(desc.indexCount, Unity.Collections.Allocator.Temp);
            md.GetIndices(idx, s);
            data.Indices[s] = idx.ToArray();
        }
    }

    static void SetUv(Mesh target, int channel, int dims, IList<Vector4> values)
    {
        switch (dims)
        {
            case 2: target.SetUVs(channel, values.Select(v => new Vector2(v.x, v.y)).ToArray()); break;
            case 3: target.SetUVs(channel, values.Select(v => new Vector3(v.x, v.y, v.z)).ToArray()); break;
            default: target.SetUVs(channel, values.ToArray()); break;
        }
    }

    static void Fill(Mesh target, MeshData data, int[][] indices)
    {
        target.Clear();
        target.indexFormat = data.Positions.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        target.vertices = data.Positions;
        if (data.Normals != null) target.normals = data.Normals;
        if (data.Tangents != null) target.tangents = data.Tangents;
        for (int ch = 0; ch < UvChannels; ch++)
            if (data.Uvs[ch] != null) SetUv(target, ch, data.UvDims[ch], data.Uvs[ch]);
        if (data.Colors != null) target.colors = data.Colors;
        target.subMeshCount = indices.Length;
        for (int s = 0; s < indices.Length; s++) target.SetIndices(indices[s], MeshTopology.Triangles, s, false);
        target.RecalculateBounds();
    }

    // LOD-меш инстанса: все сабмеши исходника с индексами уровня, только используемые вершины, исходное
    // локальное пространство и исходные bounds (иначе LOD-переход сдвинул бы отсечение).
    static MeshData Compact(MeshData data, int[][] levelIndices, out int[][] remapped)
    {
        var map = new int[data.Positions.Length];
        Array.Fill(map, -1);
        var order = new List<int>();
        remapped = new int[levelIndices.Length][];
        for (int s = 0; s < levelIndices.Length; s++)
        {
            var src = levelIndices[s];
            var dst = remapped[s] = new int[src.Length];
            for (int k = 0; k < src.Length; k++)
            {
                int i = src[k];
                if (map[i] < 0) { map[i] = order.Count; order.Add(i); }
                dst[k] = map[i];
            }
        }
        T[] Pick<T>(T[] values) => values == null ? null : order.Select(i => values[i]).ToArray();
        var result = new MeshData
        {
            Positions = Pick(data.Positions), Normals = Pick(data.Normals), Tangents = Pick(data.Tangents),
            Colors = Pick(data.Colors), Bounds = data.Bounds
        };
        for (int ch = 0; ch < UvChannels; ch++) { result.Uvs[ch] = Pick(data.Uvs[ch]); result.UvDims[ch] = data.UvDims[ch]; }
        return result;
    }

    static Mesh SaveLodMesh(string path, string name, MeshData data, int[][] levelIndices, HashSet<string> written)
    {
        var compact = Compact(data, levelIndices, out var remapped);
        var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        bool created = !mesh;
        if (created) mesh = new Mesh();
        Fill(mesh, compact, remapped);
        mesh.name = name;
        mesh.bounds = data.Bounds;
        mesh.UploadMeshData(false);
        if (created) AssetDatabase.CreateAsset(mesh, path);
        else EditorUtility.SetDirty(mesh);
        written.Add(path);
        return mesh;
    }

    // ------------------------------------------------------------------ batches

    sealed class Builder
    {
        readonly List<Vector3> positions = new();
        readonly List<Vector3> normals = new();
        readonly List<Vector4> tangents = new();
        readonly List<Vector4>[] uvs = Enumerable.Range(0, UvChannels).Select(_ => new List<Vector4>()).ToArray();
        readonly int[] uvDims = new int[UvChannels];
        readonly List<Color> colors = new();
        readonly List<int> indices = new();
        bool hasColors;
        internal int Triangles => indices.Count / 3;

        internal void Add(MeshData data, int[] source, Matrix4x4 matrix)
        {
            var map = new Dictionary<int, int>();
            var normalMatrix = matrix.inverse.transpose;
            bool flip = matrix.determinant < 0f;
            float sign = flip ? -1f : 1f;
            hasColors |= data.Colors != null;
            for (int ch = 0; ch < UvChannels; ch++) uvDims[ch] = Mathf.Max(uvDims[ch], data.UvDims[ch]);
            int Remap(int i)
            {
                if (map.TryGetValue(i, out int j)) return j;
                j = positions.Count;
                map[i] = j;
                positions.Add(matrix.MultiplyPoint3x4(data.Positions[i]));
                normals.Add(data.Normals != null ? normalMatrix.MultiplyVector(data.Normals[i]).normalized : Vector3.up);
                if (data.Tangents != null)
                {
                    Vector4 t = data.Tangents[i];
                    Vector3 d = matrix.MultiplyVector(new Vector3(t.x, t.y, t.z)).normalized;
                    tangents.Add(new Vector4(d.x, d.y, d.z, t.w * sign));
                }
                else tangents.Add(new Vector4(1, 0, 0, 1));
                for (int ch = 0; ch < UvChannels; ch++) uvs[ch].Add(data.Uvs[ch] != null ? data.Uvs[ch][i] : Vector4.zero);
                colors.Add(data.Colors != null ? data.Colors[i] : Color.white);
                return j;
            }
            for (int k = 0; k + 2 < source.Length; k += 3)
            {
                int a = Remap(source[k]), b = Remap(source[k + 1]), c = Remap(source[k + 2]);
                if (flip) { indices.Add(a); indices.Add(c); indices.Add(b); }
                else { indices.Add(a); indices.Add(b); indices.Add(c); }
            }
        }

        internal void WriteTo(Mesh target, string name)
        {
            target.Clear();
            target.name = name;
            target.indexFormat = positions.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            target.SetVertices(positions);
            target.SetNormals(normals);
            target.SetTangents(tangents);
            for (int ch = 0; ch < UvChannels; ch++)
                if (uvDims[ch] > 0) SetUv(target, ch, uvDims[ch], uvs[ch]);
            if (hasColors) target.SetColors(colors);
            target.SetIndices(indices, MeshTopology.Triangles, 0, true);
            target.RecalculateBounds();
        }
    }

    static Mesh SaveMesh(string name, Builder builder, HashSet<string> written)
    {
        string path = $"{Folder}/{name}.asset";
        var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        bool created = !mesh;
        if (created) mesh = new Mesh();
        builder.WriteTo(mesh, name);
        if (created) AssetDatabase.CreateAsset(mesh, path);
        else EditorUtility.SetDirty(mesh);
        written.Add(path);
        return mesh;
    }

    static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }

    static Transform Child(Transform parent, string name)
    {
        var t = parent.Find(name);
        if (t) return t;
        t = new GameObject(name).transform;
        Undo.RegisterCreatedObjectUndo(t.gameObject, "Spring optimization");
        t.SetParent(parent, false);
        return t;
    }

    readonly struct InstanceKey : IEquatable<InstanceKey>
    {
        internal readonly Mesh Mesh;
        internal readonly int Submesh;
        internal readonly GroupKey Group; // чанк в ключе группы обнулён

        internal InstanceKey(Mesh mesh, int submesh, GroupKey group)
        {
            Mesh = mesh;
            Submesh = submesh;
            Group = group;
        }

        public bool Equals(InstanceKey o) => Mesh == o.Mesh && Submesh == o.Submesh && Group.Equals(o.Group);
        public override bool Equals(object obj) => obj is InstanceKey o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(Mesh, Submesh, Group);
    }

    static string MeshKey(Mesh mesh)
    {
        if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long local))
            return $"{Sanitize(mesh.name)}_{guid.Substring(0, 8)}_{local & 0xFFFFFFFF:x8}";
        return Sanitize(mesh.name);
    }

    // Теневой прокси: только позиции (проходу ShadowCaster у HDRP/Lit больше ничего не нужно), вершины
    // сварены по совпадающим позициям — швы UV для глубины не важны.
    sealed class ShadowBuilder
    {
        readonly List<Vector3> positions = new();
        readonly Dictionary<Vector3, int> welded = new();
        readonly List<int> indices = new();
        internal int Triangles => indices.Count / 3;

        internal void Add(MeshData data, int[] source, Matrix4x4 matrix)
        {
            bool flip = matrix.determinant < 0f;
            var map = new Dictionary<int, int>();
            int Remap(int i)
            {
                if (map.TryGetValue(i, out int j)) return j;
                Vector3 p = matrix.MultiplyPoint3x4(data.Positions[i]);
                if (!welded.TryGetValue(p, out j)) { j = positions.Count; positions.Add(p); welded[p] = j; }
                map[i] = j;
                return j;
            }
            for (int k = 0; k + 2 < source.Length; k += 3)
            {
                int a = Remap(source[k]), b = Remap(source[k + 1]), c = Remap(source[k + 2]);
                if (a == b || b == c || a == c) continue;
                if (flip) { indices.Add(a); indices.Add(c); indices.Add(b); }
                else { indices.Add(a); indices.Add(b); indices.Add(c); }
            }
        }

        internal void WriteTo(Mesh target, string name)
        {
            target.Clear();
            target.name = name;
            target.indexFormat = positions.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            target.SetVertices(positions);
            target.SetIndices(indices, MeshTopology.Triangles, 0, true);
            target.RecalculateBounds();
        }
    }

    static Material ShadowMaterial(HashSet<string> written)
    {
        var material = AssetDatabase.LoadAssetAtPath<Material>(ShadowMaterialPath);
        if (!material)
        {
            material = new Material(Shader.Find("HDRP/Lit")) { name = Path.GetFileNameWithoutExtension(ShadowMaterialPath) };
            AssetDatabase.CreateAsset(material, ShadowMaterialPath);
        }
        written.Add(ShadowMaterialPath);
        return material;
    }

    // Тени инстансированных скал: объединённые по чанкам ShadowCastingMode.ShadowsOnly-меши уровней LOD1/LOD2
    // с одним материалом (SRP Batcher, один SetPass). HDRP отсекает их по каскадам почанково.
    static void BuildShadowProxies(PlanData plan, Transform batches, Func<Mesh, MeshData> data,
        HashSet<string> usedChunks, HashSet<string> written, StringBuilder sb)
    {
        EnsureFolder(ShadowsFolder);
        var material = ShadowMaterial(written);
        var cells = new SortedDictionary<string, (Vector2Int cell, int layer, uint renderingLayers, List<Part> parts)>(StringComparer.Ordinal);
        foreach (var group in plan.Groups.Where(g => g.Kind == Kind.Solid && g.Key.Shadows == ShadowCastingMode.On))
            foreach (var part in group.Parts)
            {
                Vector3 c = part.Renderer.bounds.center;
                var cell = new Vector2Int(Mathf.FloorToInt(c.x / ShadowChunkSize), Mathf.FloorToInt(c.z / ShadowChunkSize));
                string name = $"Shadow_{cell.x}_{cell.y}_{group.Key.Layer}_{group.Key.RenderingLayers}";
                if (!cells.TryGetValue(name, out var entry))
                    cells[name] = entry = (cell, group.Key.Layer, group.Key.RenderingLayers, new List<Part>());
                entry.parts.Add(part);
            }

        long[] tris = new long[3];
        foreach (var pair in cells)
        {
            var (cell, layer, renderingLayers, parts) = pair.Value;
            parts.Sort((a, b) => string.CompareOrdinal(PathOf(a.Renderer.transform) + a.Submesh, PathOf(b.Renderer.transform) + b.Submesh));
            Vector3 origin = new((cell.x + 0.5f) * ShadowChunkSize, 0f, (cell.y + 0.5f) * ShadowChunkSize);
            var toChunk = Matrix4x4.Translate(-origin);
            var chunk = Child(batches, pair.Key);
            usedChunks.Add(pair.Key);
            chunk.SetPositionAndRotation(origin, Quaternion.identity);
            chunk.localScale = Vector3.one;
            chunk.gameObject.layer = layer;
            chunk.gameObject.SetActive(true);

            var renderers = new Renderer[2];
            for (int l = 1; l <= 2; l++)
            {
                var builder = new ShadowBuilder();
                foreach (var part in parts)
                    builder.Add(data(part.Mesh), plan.Lods[part.Mesh][part.Submesh][l], toChunk * part.Matrix);
                tris[l] += builder.Triangles;
                string meshName = $"{pair.Key}_LOD{l}";
                string path = $"{ShadowsFolder}/{meshName}.asset";
                var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                bool created = !mesh;
                if (created) mesh = new Mesh();
                builder.WriteTo(mesh, meshName);
                if (created) AssetDatabase.CreateAsset(mesh, path);
                else EditorUtility.SetDirty(mesh);
                written.Add(path);

                var node = Child(chunk, meshName);
                node.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
                node.localScale = Vector3.one;
                node.gameObject.layer = layer;
                var filter = node.GetComponent<MeshFilter>();
                if (!filter) filter = node.gameObject.AddComponent<MeshFilter>();
                filter.sharedMesh = mesh;
                var renderer = node.GetComponent<MeshRenderer>();
                if (!renderer) renderer = node.gameObject.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
                renderer.receiveShadows = false;
                renderer.lightProbeUsage = LightProbeUsage.Off;
                renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
                renderer.renderingLayerMask = renderingLayers;
                renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
                renderer.allowOcclusionWhenDynamic = false;
                GameObjectUtility.SetStaticEditorFlags(node.gameObject, 0);
                renderers[l - 1] = renderer;
            }

            var lodGroup = chunk.GetComponent<LODGroup>();
            if (!lodGroup) lodGroup = chunk.gameObject.AddComponent<LODGroup>();
            lodGroup.fadeMode = LODFadeMode.None;
            // Дальнюю ступень не отсекаем: тень обрезает сама дистанция теней HDRP.
            lodGroup.SetLODs(new[]
            {
                new LOD(ShadowLod1Height, new[] { renderers[0] }),
                new LOD(0.0001f, new[] { renderers[1] })
            });
            lodGroup.RecalculateBounds();
        }
        sb.AppendLine($"Shadow proxies: {cells.Count} chunks of {ShadowChunkSize} m, LOD1 {tris[1]:N0} / LOD2 {tris[2]:N0} tris, one material.");
    }

    static string Build(Scene scene, PlanData plan)
    {
        EnsureFolder(Folder);
        EnsureFolder(InstancedFolder);
        var layer = Layer(scene);
        Transform root;
        if (layer) root = layer.transform;
        else
        {
            root = new GameObject(RootName).transform;
            Undo.RegisterCreatedObjectUndo(root.gameObject, "Spring optimization");
            layer = Undo.AddComponent<SpringOptimizationLayer>(root.gameObject);
        }
        // Последним в корнях сцены: SpringCanyonBuilder обращается к корням по индексу.
        root.SetAsLastSibling();
        root.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        root.localScale = Vector3.one;
        layer.enabled = false; // вернуть исходникам видимость на время сборки
        var batches = Child(root, BatchesName);

        var cache = new Dictionary<Mesh, MeshData>();
        MeshData Data(Mesh m)
        {
            if (!cache.TryGetValue(m, out var d)) { Read(m, out d); cache[m] = d; }
            return d;
        }

        var written = new HashSet<string>();
        var usedChunks = new HashSet<string>();
        var sb = new StringBuilder();
        AssetDatabase.StartAssetEditing();
        SpringInstanceSet set;
        try
        {
            // 1. Скалы: GPU-инстансинг. LOD0 — исходный меш, LOD1/LOD2 — компактные меши уровней генератора.
            var lodMeshes = new Dictionary<Mesh, Mesh[]>();
            long lodTris0 = 0, lodTris1 = 0, lodTris2 = 0;
            foreach (var mesh in plan.Lods.Keys.OrderBy(MeshKey, StringComparer.Ordinal))
            {
                var data = Data(mesh);
                var levels = plan.Lods[mesh];
                var chain = new Mesh[3];
                chain[0] = mesh;
                int previous = data.Indices.Sum(i => i.Length);
                lodTris0 += previous / 3;
                for (int l = 1; l < 3; l++)
                {
                    var indices = levels.Select(s => s[l]).ToArray();
                    int count = indices.Sum(i => i.Length);
                    // Генератор не смог упростить дальше — повторно используем предыдущий уровень, без копии.
                    if (count >= previous) { chain[l] = chain[l - 1]; }
                    else
                    {
                        string name = $"{MeshKey(mesh)}_LOD{l}";
                        chain[l] = SaveLodMesh($"{InstancedFolder}/{name}.asset", name, data, indices, written);
                        previous = count;
                    }
                    if (l == 1) lodTris1 += previous / 3; else lodTris2 += previous / 3;
                }
                lodMeshes[mesh] = chain;
            }

            var instanceGroups = new Dictionary<InstanceKey, List<Part>>();
            foreach (var group in plan.Groups.Where(g => g.Kind == Kind.Solid))
            {
                var key = group.Key.WithoutChunk();
                foreach (var part in group.Parts)
                {
                    var k = new InstanceKey(part.Mesh, part.Submesh, key);
                    if (!instanceGroups.TryGetValue(k, out var list)) instanceGroups[k] = list = new List<Part>();
                    list.Add(part);
                }
            }

            var batchList = new List<SpringInstanceSet.Batch>();
            foreach (var pair in instanceGroups)
            {
                var k = pair.Key;
                var parts = pair.Value.OrderBy(p => PathOf(p.Renderer.transform), StringComparer.Ordinal).ToList();
                var bounds = parts.Select(p => p.Renderer.bounds).ToArray();
                var total = bounds[0];
                foreach (var b in bounds) total.Encapsulate(b);
                string material = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(k.Group.Material));
                batchList.Add(new SpringInstanceSet.Batch
                {
                    name = $"{MeshKey(k.Mesh)}_s{k.Submesh}_{Sanitize(k.Group.Material.name)}_{(material.Length >= 8 ? material.Substring(0, 8) : "x")}" +
                           $"_{(int)k.Group.Shadows}{(k.Group.Receive ? "r" : "n")}{k.Group.Layer}",
                    lods = lodMeshes[k.Mesh],
                    submesh = k.Submesh,
                    material = k.Group.Material,
                    shadows = k.Group.Shadows,
                    shadowProxy = k.Group.Shadows == ShadowCastingMode.On,
                    receiveShadows = k.Group.Receive,
                    layer = k.Group.Layer,
                    renderingLayers = k.Group.RenderingLayers,
                    lightProbes = k.Group.Probes,
                    reflectionProbes = k.Group.Reflections,
                    instances = parts.Select(p => p.Matrix).ToArray(),
                    bounds = bounds,
                    sizes = bounds.Select(b => Mathf.Max(b.extents.x, Mathf.Max(b.extents.y, b.extents.z))).ToArray(),
                    total = total
                });
            }
            batchList.Sort((a, b) => string.CompareOrdinal(a.name, b.name));

            set = AssetDatabase.LoadAssetAtPath<SpringInstanceSet>(InstanceSetPath);
            if (!set)
            {
                set = ScriptableObject.CreateInstance<SpringInstanceSet>();
                set.name = Path.GetFileNameWithoutExtension(InstanceSetPath);
                AssetDatabase.CreateAsset(set, InstanceSetPath);
            }
            set.batches = batchList.ToArray();
            set.sourceRenderers = plan.Groups.Where(g => g.Kind == Kind.Solid).SelectMany(g => g.Parts).Select(p => p.Renderer).Distinct().Count();
            EditorUtility.SetDirty(set);
            written.Add(InstanceSetPath);

            int instanceCount = batchList.Sum(b => b.instances.Length);
            sb.AppendLine($"Instanced rocks: {set.sourceRenderers} renderers → {batchList.Count} instance batches " +
                          $"({instanceCount} submesh instances, {plan.Lods.Count} unique meshes).");
            sb.AppendLine($"Unique mesh triangles LOD0 {lodTris0:N0} / LOD1 {lodTris1:N0} / LOD2 {lodTris2:N0}.");

            // 2. Плющ и орхидеи: объединённые чанки без децимации, одна ступень LODGroup с отсечением по размеру.
            long foliageTris = 0;
            int foliageGroups = 0;
            foreach (var group in plan.Groups.Where(g => g.Kind == Kind.Foliage))
            {
                Vector3 origin = new((group.Key.Chunk.x + 0.5f) * ChunkSize, 0f, (group.Key.Chunk.y + 0.5f) * ChunkSize);
                var toChunk = Matrix4x4.Translate(-origin);
                var chunk = Child(batches, group.Name);
                usedChunks.Add(group.Name);
                chunk.SetPositionAndRotation(origin, Quaternion.identity);
                chunk.localScale = Vector3.one;
                chunk.gameObject.layer = group.Key.Layer;
                chunk.gameObject.SetActive(true);

                var builder = new Builder();
                foreach (var part in group.Parts)
                    builder.Add(Data(part.Mesh), Data(part.Mesh).Indices[part.Submesh], toChunk * part.Matrix);
                foliageTris += builder.Triangles;
                string meshName = $"{group.Name}_LOD0";
                var mesh = SaveMesh(meshName, builder, written);
                var node = Child(chunk, meshName);
                node.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
                node.localScale = Vector3.one;
                node.gameObject.layer = group.Key.Layer;
                var filter = node.GetComponent<MeshFilter>();
                if (!filter) filter = node.gameObject.AddComponent<MeshFilter>();
                filter.sharedMesh = mesh;
                var renderer = node.GetComponent<MeshRenderer>();
                if (!renderer) renderer = node.gameObject.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = group.Key.Material;
                renderer.shadowCastingMode = group.Key.Shadows;
                renderer.receiveShadows = group.Key.Receive;
                renderer.lightProbeUsage = group.Key.Probes;
                renderer.reflectionProbeUsage = group.Key.Reflections;
                renderer.renderingLayerMask = group.Key.RenderingLayers;
                renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Camera;
                // Меши уже объединены: без BatchingStatic (продублировал бы память) и без ContributeGI (лайтмапов нет).
                GameObjectUtility.SetStaticEditorFlags(node.gameObject,
                    StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic);

                var lodGroup = chunk.GetComponent<LODGroup>();
                if (!lodGroup) lodGroup = chunk.gameObject.AddComponent<LODGroup>();
                lodGroup.fadeMode = LODFadeMode.None;
                lodGroup.SetLODs(new[] { new LOD(FoliageCullHeight, new Renderer[] { renderer }) });
                lodGroup.RecalculateBounds();
                foliageGroups++;
            }
            sb.AppendLine($"Foliage chunks: {foliageGroups} ({foliageTris:N0} tris, one LOD culled below {FoliageCullHeight:P0} of screen).");

            BuildShadowProxies(plan, batches, Data, usedChunks, written, sb);
        }
        finally { AssetDatabase.StopAssetEditing(); }

        // Свои устаревшие объекты и ассеты (прошлые схемы сборки) убираются, чтобы повтор не плодил их.
        // Исходные объекты сцены сюда не попадают: только дети Batches и файлы в Generated.
        int staleObjects = 0;
        foreach (var chunk in batches.Cast<Transform>().ToArray())
            if (!usedChunks.Contains(chunk.name)) { Undo.DestroyObjectImmediate(chunk.gameObject); staleObjects++; }
        int staleAssets = 0;
        foreach (string guid in AssetDatabase.FindAssets("", new[] { Folder }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (AssetDatabase.IsValidFolder(path) || written.Contains(path)) continue;
            if (AssetDatabase.DeleteAsset(path)) staleAssets++;
        }
        AssetDatabase.SaveAssets();

        batches.gameObject.SetActive(true);
        var solidSources = plan.Groups.Where(g => g.Kind == Kind.Solid).SelectMany(g => g.Parts).Select(p => (Renderer)p.Renderer).Distinct();
        var foliageSources = plan.Groups.Where(g => g.Kind == Kind.Foliage).SelectMany(g => g.Parts).Select(p => (Renderer)p.Renderer).Distinct();
        // Рендерер с альфа- и сплошным сабмешами заменён обоими путями; прятать его можно, только если готовы оба.
        var mixed = new HashSet<Renderer>(solidSources.Intersect(foliageSources));
        layer.Configure(solidSources.Where(r => !mixed.Contains(r)).OrderBy(r => PathOf(r.transform), StringComparer.Ordinal).ToArray(),
            foliageSources.OrderBy(r => PathOf(r.transform), StringComparer.Ordinal).ToArray(), batches.gameObject, set);
        layer.enabled = true;
        EditorUtility.SetDirty(layer);

        int sourceShadows = plan.Sources.Count(r => r.shadowCastingMode != ShadowCastingMode.Off);
        sb.Insert(0, $"Sources: {plan.Sources.Count} renderers ({sourceShadows} shadow casters).\n");
        sb.AppendLine($"Stale generated objects removed: {staleObjects}; stale generated assets removed: {staleAssets}; " +
                      $"renderers with mixed solid/alpha submeshes: {mixed.Count}.");
        return sb.ToString();
    }
}
