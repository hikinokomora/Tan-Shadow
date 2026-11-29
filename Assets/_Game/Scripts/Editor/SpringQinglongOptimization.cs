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

// Слой оптимизации Spring_Qinglong по образцу осеннего ForestBake: статические рендереры без LOD
// объединяются по пространственным чанкам и материалам, каждый чанк получает LOD0/1/2 и LODGroup.
// Исходные объекты, компоненты и коллайдеры не удаляются и не меняются; их рендеринг подавляет
// SpringOptimizationLayer (временный forceRenderingOff). Повторный запуск перезаписывает только
// свои объекты и ассеты с детерминированными именами.
public static class SpringQinglongOptimization
{
    const string Menu = "Tools/Tan Shadow/Spring/Optimization/";
    const string ScenePath = "Assets/_Game/Scenes/Spring_Qinglong.unity";
    const string Folder = "Assets/_Game/Art/Spring/Optimization/Generated";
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
        var scratch = new Mesh { name = "SpringOptimization scratch", hideFlags = HideFlags.HideAndDontSave };
        int built = 0;
        foreach (var mesh in plan.Groups.Where(g => g.Kind == Kind.Solid).SelectMany(g => g.Parts).Select(p => p.Mesh)
                     .Distinct().OrderBy(m => AssetDatabase.GetAssetPath(m) + m.name, StringComparer.Ordinal))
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
            sb.AppendLine($"- {mesh.name}: {string.Join(" / ", levels[0].Select(i => i.Length / 3))} tris");
            built++;
        }
        scratch.Clear();
        report = sb.ToString();
        return built;
    }

    sealed class MeshData
    {
        internal Vector3[] Positions;
        internal Vector3[] Normals;
        internal Vector4[] Tangents;
        internal Vector2[] Uv0;
        internal Vector2[] Uv1;
        internal Color[] Colors;
        internal int[][] Indices;
    }

    // Чтение вершин без изменения импорта: в редакторе AcquireReadOnlyMeshData работает и с нечитаемыми мешами.
    static void Read(Mesh mesh, out MeshData data)
    {
        using var array = Mesh.AcquireReadOnlyMeshData(mesh);
        var md = array[0];
        int n = md.vertexCount;
        data = new MeshData { Indices = new int[md.subMeshCount][] };
        using (var v = new Unity.Collections.NativeArray<Vector3>(n, Unity.Collections.Allocator.Temp))
        {
            md.GetVertices(v); data.Positions = v.ToArray();
            if (md.HasVertexAttribute(VertexAttribute.Normal)) { md.GetNormals(v); data.Normals = v.ToArray(); }
        }
        if (md.HasVertexAttribute(VertexAttribute.Tangent))
            using (var t = new Unity.Collections.NativeArray<Vector4>(n, Unity.Collections.Allocator.Temp))
            { md.GetTangents(t); data.Tangents = t.ToArray(); }
        using (var uv = new Unity.Collections.NativeArray<Vector2>(n, Unity.Collections.Allocator.Temp))
        {
            if (md.HasVertexAttribute(VertexAttribute.TexCoord0)) { md.GetUVs(0, uv); data.Uv0 = uv.ToArray(); }
            if (md.HasVertexAttribute(VertexAttribute.TexCoord1)) { md.GetUVs(1, uv); data.Uv1 = uv.ToArray(); }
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

    static void Fill(Mesh target, MeshData data, int[][] indices)
    {
        target.Clear();
        target.indexFormat = data.Positions.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        target.vertices = data.Positions;
        if (data.Normals != null) target.normals = data.Normals;
        if (data.Tangents != null) target.tangents = data.Tangents;
        if (data.Uv0 != null) target.uv = data.Uv0;
        if (data.Uv1 != null) target.uv2 = data.Uv1;
        if (data.Colors != null) target.colors = data.Colors;
        target.subMeshCount = indices.Length;
        for (int s = 0; s < indices.Length; s++) target.SetIndices(indices[s], MeshTopology.Triangles, s, false);
        target.RecalculateBounds();
    }

    // ------------------------------------------------------------------ batches

    sealed class Builder
    {
        readonly List<Vector3> positions = new();
        readonly List<Vector3> normals = new();
        readonly List<Vector4> tangents = new();
        readonly List<Vector2> uv0 = new();
        readonly List<Vector2> uv1 = new();
        readonly List<Color> colors = new();
        readonly List<int> indices = new();
        bool hasUv1, hasColors;
        internal int Triangles => indices.Count / 3;

        internal void Add(MeshData data, int[] source, Matrix4x4 matrix)
        {
            var map = new Dictionary<int, int>();
            var normalMatrix = matrix.inverse.transpose;
            bool flip = matrix.determinant < 0f;
            float sign = flip ? -1f : 1f;
            hasUv1 |= data.Uv1 != null;
            hasColors |= data.Colors != null;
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
                uv0.Add(data.Uv0 != null ? data.Uv0[i] : Vector2.zero);
                uv1.Add(data.Uv1 != null ? data.Uv1[i] : Vector2.zero);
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
            target.SetUVs(0, uv0);
            if (hasUv1) target.SetUVs(1, uv1);
            if (hasColors) target.SetColors(colors);
            target.SetIndices(indices, MeshTopology.Triangles, 0, true);
            target.RecalculateBounds();
        }
    }

    static Mesh SaveMesh(string name, Builder builder)
    {
        string path = $"{Folder}/{name}.asset";
        var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        bool created = !mesh;
        if (created) mesh = new Mesh();
        builder.WriteTo(mesh, name);
        if (created) AssetDatabase.CreateAsset(mesh, path);
        else EditorUtility.SetDirty(mesh);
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

    static string Build(Scene scene, PlanData plan)
    {
        EnsureFolder(Folder);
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

        var used = new HashSet<string>();
        long[] before = new long[3], after = new long[3];
        int shadowRenderers = 0;
        AssetDatabase.StartAssetEditing();
        try
        {
            foreach (var group in plan.Groups)
            {
                Vector3 origin = new((group.Key.Chunk.x + 0.5f) * ChunkSize, 0f, (group.Key.Chunk.y + 0.5f) * ChunkSize);
                var toChunk = Matrix4x4.Translate(-origin);
                var chunk = Child(batches, group.Name);
                used.Add(group.Name);
                chunk.SetPositionAndRotation(origin, Quaternion.identity);
                chunk.localScale = Vector3.one;
                chunk.gameObject.layer = group.Key.Layer;
                chunk.gameObject.SetActive(true);

                int levels = group.Kind == Kind.Solid ? 3 : 1;
                var renderers = new Renderer[levels];
                for (int l = 0; l < levels; l++)
                {
                    var builder = new Builder();
                    foreach (var part in group.Parts)
                    {
                        var data = Data(part.Mesh);
                        int[] source = l == 0 ? data.Indices[part.Submesh] : plan.Lods[part.Mesh][part.Submesh][l];
                        builder.Add(data, source, toChunk * part.Matrix);
                        if (l == 0) before[0] += data.Indices[part.Submesh].Length / 3;
                    }
                    after[l] += builder.Triangles;
                    string meshName = $"{group.Name}_LOD{l}";
                    var mesh = SaveMesh(meshName, builder);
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
                    // Тень дают LOD0 и LOD1; LOD2 стоит дальше дистанции теней, его тень не нужна.
                    renderer.shadowCastingMode = l < 2 ? group.Key.Shadows : ShadowCastingMode.Off;
                    if (renderer.shadowCastingMode != ShadowCastingMode.Off) shadowRenderers++;
                    renderer.receiveShadows = group.Key.Receive;
                    renderer.lightProbeUsage = group.Key.Probes;
                    renderer.reflectionProbeUsage = group.Key.Reflections;
                    renderer.renderingLayerMask = group.Key.RenderingLayers;
                    renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Camera;
                    // Батчи уже объединены: без BatchingStatic (иначе статический батчинг продублирует память)
                    // и без ContributeGI (лайтмапы не запечены). Участвуют в окклюзии.
                    GameObjectUtility.SetStaticEditorFlags(node.gameObject,
                        StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic);
                    renderers[l] = renderer;
                }

                var lodGroup = chunk.GetComponent<LODGroup>();
                if (!lodGroup) lodGroup = chunk.gameObject.AddComponent<LODGroup>();
                lodGroup.fadeMode = LODFadeMode.None;
                lodGroup.SetLODs(group.Kind == Kind.Solid
                    ? new[] { new LOD(LodHeights[0], new[] { renderers[0] }), new LOD(LodHeights[1], new[] { renderers[1] }),
                              new LOD(LodHeights[2], new[] { renderers[2] }) }
                    : new[] { new LOD(FoliageCullHeight, new[] { renderers[0] }) });
                lodGroup.RecalculateBounds();
            }
        }
        finally { AssetDatabase.StopAssetEditing(); }
        AssetDatabase.SaveAssets();

        int obsolete = 0;
        foreach (Transform chunk in batches)
            if (!used.Contains(chunk.name) && chunk.gameObject.activeSelf) { chunk.gameObject.SetActive(false); obsolete++; }

        batches.gameObject.SetActive(true);
        layer.Configure(plan.Sources.Cast<Renderer>().ToArray(), batches.gameObject);
        layer.enabled = true;
        EditorUtility.SetDirty(layer);

        int sourceShadows = plan.Sources.Count(r => r.shadowCastingMode != ShadowCastingMode.Off);
        return $"Sources: {plan.Sources.Count} renderers ({sourceShadows} shadow casters), {before[0]:N0} tris.\n" +
               $"Batches: {plan.Groups.Count} chunk groups, {plan.Groups.Count(g => g.Kind == Kind.Solid) * 3 + plan.Groups.Count(g => g.Kind == Kind.Foliage)} renderers " +
               $"({shadowRenderers} may cast shadows; one LOD active per chunk).\n" +
               $"Triangles LOD0 {after[0]:N0} / LOD1 {after[1]:N0} / LOD2 {after[2]:N0}. Obsolete chunks deactivated: {obsolete}.";
    }
}
