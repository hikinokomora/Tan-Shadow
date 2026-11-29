using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using static ShadowTan.EditorTools.AutumnVegetationBake;
using HDAdditionalLightData = UnityEngine.Rendering.HighDefinition.HDAdditionalLightData;
using HDRenderPipelineAsset = UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset;
using HDShadowSettings = UnityEngine.Rendering.HighDefinition.HDShadowSettings;
using Object = UnityEngine.Object;
using Random = System.Random;

namespace ShadowTan.EditorTools
{
    // Правки осенней сцены после ревью. Каждый шаг идемпотентен: читает исходные данные (оригинальные меши,
    // GroundDecals, легаси-бамбук, формулу террейна из AutumnPolishPass) и перезаписывает только свой результат.
    public static class AutumnFixPass
    {
        const string Menu = "ShadowTan/Setup/Art/Autumn Fix Pass/";
        const string Folder = Generated + "/FixPass";
        const string ForestFolder = Generated + "/Forest";

        // Измерено до правок: коридор между коллайдерами и кромкой травы 2.3 м. Новая тропа — ровно ×3 от оси.
        internal const float OldHalfWidth = 1.15f;
        internal const float HalfWidth = OldHalfWidth * 3f;
        const float Shift = HalfWidth - OldHalfWidth;
        // Глаза тигра — у новой кромки, в первых редких рядах: морда видна с тропы, тело за плотным слоем.
        const float EyesOffset = HalfWidth + 0.95f;

        static readonly Vector3 TerrainOrigin = new Vector3(20f, 0f, -40f);
        static readonly Vector3 TerrainSize = new Vector3(100f, 1f, 290f);

        // Чёрный задник: граница видимой зоны леса (поляна, тропа, арена).
        const float BackdropClearingRadius = 25.5f;
        const float BackdropTrailHalf = 10.55f;
        const float BackdropArenaRadius = 35f;
        const float WallZ = -6.9f;

        [MenuItem(Menu + "Run All")]
        public static void RunAll()
        {
            Run("All", c =>
            {
                Terrain(c);
                WidenTrail(c);
                PruneBamboo(c);
                Backdrop(c);
                StoneMound(c);
                Decals(c);
                BambooLitter(c);
                TallGrass(c);
                GrassStreaming(c);
                Palette(c);
                ForestShadows(c);
            });
        }

        [MenuItem(Menu + "1 Terrain (trail x3, shrink)")] public static void MenuTerrain() => Run("Terrain", Terrain);
        [MenuItem(Menu + "2 Widen Trail + Bamboo Rows")] public static void MenuWiden() => Run("Widen Trail", WidenTrail);
        [MenuItem(Menu + "3 Prune Unused Bamboo")] public static void MenuPrune() => Run("Prune Bamboo", PruneBamboo);
        [MenuItem(Menu + "4 Black Backdrop")] public static void MenuBackdrop() => Run("Backdrop", Backdrop);
        [MenuItem(Menu + "5 Start Stone Mound + Hole")] public static void MenuMound() => Run("Stone Mound", StoneMound);
        [MenuItem(Menu + "6 Trail Decals")] public static void MenuDecals() => Run("Decals", Decals);
        [MenuItem(Menu + "7 Arena Grass Streaming")] public static void MenuGrass() => Run("Grass Streaming", GrassStreaming);
        [MenuItem(Menu + "8 Palette")] public static void MenuPalette() => Run("Palette", Palette);
        [MenuItem(Menu + "9 Bamboo Base Litter")] public static void MenuLitter() => Run("Bamboo Litter", BambooLitter);
        [MenuItem(Menu + "10 Tall Grass")] public static void MenuTallGrass() => Run("Tall Grass", c => { TallGrass(c); GrassStreaming(c); });
        [MenuItem(Menu + "11 Forest Shadows")] public static void MenuShadows() => Run("Forest Shadows", ForestShadows);
        [MenuItem(Menu + "12 Arch Bamboo")] public static void MenuArch() => Run("Arch Bamboo", Canopy);

        // ------------------------------------------------------------------ context

        sealed class Context
        {
            internal Scene Scene;
            internal Transform Level, Greybox, Props, Forest, Grass, Polish, Clearing, EntranceFix;
            internal Terrain Terrain;
            internal readonly List<string> Report = new List<string>();
            internal Transform Find(Transform root, string path)
            {
                var t = root.Find(path);
                if (t == null) throw new InvalidOperationException($"Missing {root.name}/{path}");
                return t;
            }
        }

        static void Run(string label, Action<Context> step)
        {
            var scene = SceneManager.GetActiveScene();
            if (EditorApplication.isPlayingOrWillChangePlaymode || scene.path != ScenePath)
                throw new InvalidOperationException("Open Autumn_Gameplay in Edit Mode.");

            EnsureFolder(Folder);
            var c = new Context { Scene = scene };
            c.Level = scene.GetRootGameObjects().Single(r => r.name == "[Level]").transform;
            c.Greybox = c.Find(c.Level, "Greybox");
            c.Props = c.Find(c.Greybox, "Props");
            c.Forest = c.Find(c.Props, AutumnDenseForest.RootName);
            c.Grass = c.Find(c.Props, "DenseGrass_Root");
            c.Polish = c.Find(c.Props, "Autumn_ScenePolish");
            c.Clearing = c.Find(c.Greybox, "Entrance_Root/Entrance_Clearing");
            c.EntranceFix = c.Find(c.Greybox, "Entrance_Fix");
            c.Terrain = c.Find(c.Greybox, "Ground/AutumnTerrain").GetComponent<Terrain>();

            var timer = System.Diagnostics.Stopwatch.StartNew();
            step(c);
            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene)) throw new IOException($"Could not save {scene.path}.");
            Debug.Log($"ShadowTan / Autumn Fix Pass / {label}: {timer.Elapsed.TotalSeconds:F1} s.\n" + string.Join("\n", c.Report));
        }

        // ------------------------------------------------------------------ 1. terrain

        const string TerrainDataPath = Location + "/Terrain/AutumnTerrain_Grass.asset";
        static readonly string[] TerrainLayerNames = { "WildGrassDetail", "WildGrassMacro", "TroddenEarth", "ArenaSand" };

        // TerrainData хранится бинарно. Если файл испорчен (например, git нормализовал в нём переводы строк),
        // Unity не может его загрузить. Террейн плоский, а раскраску задаёт Splat, поэтому данные пересоздаются
        // без потерь в тот же файл: GUID в .meta сохраняется, ссылки сцены остаются целыми.
        static TerrainData EnsureTerrainData(Context c)
        {
            var data = AssetDatabase.LoadAssetAtPath<TerrainData>(TerrainDataPath);
            if (data == null)
            {
                const string temp = Folder + "/__TerrainRebuild.asset";
                var fresh = new TerrainData { heightmapResolution = 513, name = Path.GetFileNameWithoutExtension(TerrainDataPath) };
                fresh.alphamapResolution = 1024;
                fresh.baseMapResolution = 1024;
                fresh.size = TerrainSize;
                fresh.terrainLayers = TerrainLayerNames
                    .Select(n => AssetDatabase.LoadAssetAtPath<TerrainLayer>($"{Generated}/ScenePolish/{n}.terrainlayer")
                                 ?? throw new InvalidOperationException($"Missing terrain layer {n}."))
                    .ToArray();
                AssetDatabase.CreateAsset(fresh, temp);
                AssetDatabase.SaveAssets();
                File.Copy(temp, TerrainDataPath, true);
                AssetDatabase.DeleteAsset(temp);
                AssetDatabase.ImportAsset(TerrainDataPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                data = AssetDatabase.LoadAssetAtPath<TerrainData>(TerrainDataPath)
                       ?? throw new IOException($"Could not rebuild {TerrainDataPath}.");
                c.Report.Add("Terrain data was unreadable and has been rebuilt (flat, 513 heightmap, 1024 splat, 4 layers).");
            }

            string expected = Path.GetFileNameWithoutExtension(TerrainDataPath);
            if (data.name != expected)
            {
                data.name = expected;
                EditorUtility.SetDirty(data);
            }
            c.Terrain.terrainData = data;
            var collider = c.Terrain.GetComponent<TerrainCollider>();
            if (collider != null) collider.terrainData = data;
            EditorUtility.SetDirty(c.Terrain);
            return data;
        }

        static void Terrain(Context c)
        {
            var terrain = c.Terrain;
            var data = EnsureTerrainData(c);
            terrain.transform.position = TerrainOrigin;
            if (data.size != TerrainSize) data.size = TerrainSize;

            int width = data.alphamapWidth, height = data.alphamapHeight;
            var weights = new float[height, width, 4];
            for (int iz = 0; iz < height; iz++)
            {
                float z = TerrainOrigin.z + TerrainSize.z * iz / (height - 1f);
                for (int ix = 0; ix < width; ix++)
                {
                    float x = TerrainOrigin.x + TerrainSize.x * ix / (width - 1f);
                    Vector4 w = Splat(x, z);
                    weights[iz, ix, 0] = w.x;
                    weights[iz, ix, 1] = w.y;
                    weights[iz, ix, 2] = w.z;
                    weights[iz, ix, 3] = w.w;
                }
            }

            data.SetAlphamaps(0, 0, weights);
            data.SetHeights(0, 0, Bumps(data));
            EditorUtility.SetDirty(data);
            terrain.Flush();

            // Земля за пределами террейна закрыта чёрным задником и лесом — лишний 490-метровый плейн не нужен.
            var floor = c.Props.Find("Arena Polish/Forest depth/Forest floor beyond terrain");
            if (floor != null) floor.gameObject.SetActive(false);
            c.Report.Add($"Terrain: {TerrainSize.x}x{TerrainSize.z} m at {TerrainOrigin}; trail tread x3 from z>=4; " +
                         $"ground bumps {BumpRange} m peak-to-peak, trail and mound footprint flat.");
        }

        // Неровности земли: полный размах BumpRange, центр на нулевой высоте — объекты, поставленные по y = 0,
        // уходят в землю или висят не больше чем на половину размаха. Тропа и подножие насыпи ровные:
        // по тропе не должно быть препятствий (ARCHITECTURE §13.3.1), насыпь стоит на абсолютной высоте.
        const float BumpRange = 0.4f;

        // Высоты абсолютные, а не добавочные: повторный запуск даёт тот же рельеф. Нормировка по сетке — размах ровно BumpRange.
        static float[,] Bumps(TerrainData data)
        {
            int res = data.heightmapResolution;
            var noise = new float[res, res];
            float lo = float.MaxValue, hi = float.MinValue;
            for (int iz = 0; iz < res; iz++)
            for (int ix = 0; ix < res; ix++)
            {
                float x = TerrainOrigin.x + TerrainSize.x * ix / (res - 1f);
                float z = TerrainOrigin.z + TerrainSize.z * iz / (res - 1f);
                float n = 0.55f * Mathf.PerlinNoise(x * 0.11f + 61.3f, z * 0.11f + 7.9f) +
                          0.30f * Mathf.PerlinNoise(x * 0.27f + 12.6f, z * 0.27f + 40.1f) +
                          0.15f * Mathf.PerlinNoise(x * 0.61f + 88.2f, z * 0.61f + 3.3f);
                noise[iz, ix] = n;
                lo = Mathf.Min(lo, n);
                hi = Mathf.Max(hi, n);
            }

            var heights = new float[res, res];
            for (int iz = 0; iz < res; iz++)
            for (int ix = 0; ix < res; ix++)
            {
                float x = TerrainOrigin.x + TerrainSize.x * ix / (res - 1f);
                float z = TerrainOrigin.z + TerrainSize.z * iz / (res - 1f);
                float t = (noise[iz, ix] - lo) / Mathf.Max(hi - lo, 0.0001f);
                heights[iz, ix] = BumpRange * (t - 0.5f) * BumpMask(x, z) / TerrainSize.y;
            }
            return heights;
        }

        static float BumpMask(float x, float z)
        {
            float trail = Fade(HalfWidth + 0.5f, HalfWidth + 2.5f, Mathf.Abs(x - CenterX));
            float dx = Mathf.Max(0f, Mathf.Max(MoundMinX - x, x - MoundMaxX));
            float dz = Mathf.Max(0f, Mathf.Max(WallZ - z, z - MoundMaxZ));
            float mound = Fade(0f, 2.5f, Mathf.Sqrt(dx * dx + dz * dz));
            return Mathf.Min(trail, mound);
        }

        // Формула AutumnPolishPass.BakeTerrain (проверено: совпадает с текущим alphamap до 0.002),
        // ширина утоптанной полосы ×3 на тропе. На поляне (z<4) рисунок прежний.
        internal static Vector4 Splat(float x, float z)
        {
            float offset = x - CenterX;
            float patch = Mathf.PerlinNoise(x * 0.13f + 14f, z * 0.15f + 23f);
            float broadPatch = Mathf.PerlinNoise(x * 0.052f + 31f, z * 0.055f + 17f);
            float widen = Mathf.Lerp(1f, HalfWidth / OldHalfWidth, Fade(4f, 11f, z));
            float trailCenter = Mathf.Sin(z * 0.27f) * 0.13f * widen;
            float tread = 1f - Fade(0.57f * widen, (1.56f + 0.44f * (patch - 0.5f)) * widen, Mathf.Abs(offset - trailCenter));
            tread *= Fade(-7.2f, -3.4f, z) * (1f - Fade(158f, 168f, z));
            tread *= Mathf.Lerp(0.70f, 0.96f, patch);
            float clearing = Mathf.Sqrt(Mathf.Pow((offset + 0.42f) / 6.1f, 2f) + Mathf.Pow((z - 0.6f) / 9.5f, 2f));
            float wear = (1f - Fade(0.17f, 1.15f, clearing + (broadPatch - 0.5f) * 0.33f)) * Mathf.Lerp(0.28f, 0.64f, patch);
            tread = Mathf.Max(tread, wear);

            float distance = Mathf.Sqrt(offset * offset + (z - 188f) * (z - 188f));
            float sand = 1f - Fade(24.1f, 27.0f, distance + (patch - 0.5f) * 0.85f);
            float sandDetail = sand * Mathf.Lerp(0.09f, 0.21f, broadPatch);
            float grassWeight = (1f - sand) * (1f - tread);
            float dryBlend = Mathf.Lerp(0.16f, 0.72f, broadPatch * 0.74f + patch * 0.26f);
            var w = new Vector4(grassWeight * (1f - dryBlend), grassWeight * dryBlend, tread * (1f - sand) + sandDetail, sand - sandDetail);
            float sum = w.x + w.y + w.z + w.w;
            return sum > 0.0001f ? w / sum : new Vector4(1f, 0f, 0f, 0f);
        }

        static float Fade(float a, float b, float v)
        {
            float t = Mathf.Clamp01((v - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        // ------------------------------------------------------------------ 2. trail x3 + bamboo rows

        struct Row
        {
            internal float Min, Max, Step, Keep;
            internal int Band;
            internal Row(float min, float max, float step, float keep, int band) { Min = min; Max = max; Step = step; Keep = keep; Band = band; }
        }

        // Глубина ряда — от новой кромки тропы. Band 0: первые три ряда, редко и без нижнего яруса листьев
        // (окно для морды тигра). Band 1: средняя плотность. Band 2: плотная стена, щели на уровне глаз закрыты.
        static readonly Row[] Rows =
        {
            new Row(0.25f, 0.45f, 0.413f, 0.30f, 0), new Row(0.65f, 0.85f, 0.413f, 0.30f, 0), new Row(1.05f, 1.30f, 0.413f, 0.30f, 0),
            new Row(1.50f, 1.75f, 0.413f, 0.70f, 1), new Row(2.00f, 2.35f, 0.413f, 0.70f, 1), new Row(2.65f, 3.00f, 0.413f, 0.70f, 1),
            new Row(3.25f, 3.55f, 0.413f, 1.00f, 2), new Row(3.80f, 4.15f, 0.413f, 1.00f, 2), new Row(4.40f, 4.80f, 0.413f, 1.00f, 2),
            new Row(5.05f, 5.50f, 0.830f, 0.85f, 2)
        };
        const float WallEnd = 5.6f;
        const float FrontLeafFloor = 3.4f;
        static readonly float[] TrailThresholds = { 0.60f, 0.15f, 0.03f };

        static void WidenTrail(Context c)
        {
            var points = c.Scene.GetRootGameObjects().Single(r => r.name == "[Encounter]").transform.Find("Points");
            var ambush = new List<Vector3>();
            foreach (Transform p in points)
            {
                if (!p.name.StartsWith("AmbushPoint_Trail_", StringComparison.Ordinal)) continue;
                float side = Mathf.Sign(p.position.x - CenterX);
                p.position = new Vector3(CenterX + side * EyesOffset, p.position.y, p.position.z);
                ambush.Add(p.position);
            }

            var meshes = new HashSet<string>(StringComparer.Ordinal);
            int plants = 0;
            foreach (int side in new[] { -1, 1 })
            for (int index = 0; index < 15; index++)
                plants += BuildTrailChunk(c, side, index, ambush, meshes);
            c.Report.Add($"Trail bamboo: 30 chunks, {plants} plants (rows: 3 sparse, 3 medium, 4 wall).");

            ShiftTrailGrass(c);
            int legacyWalls = 0;
            foreach (var (name, x) in new[] { ("BambooWall_L", 67.25f - Shift), ("BambooWall_R", 72.75f + Shift) })
            {
                var wall = c.Find(c.Greybox, "Walls/BambooWalls/" + name);
                wall.position = new Vector3(x, wall.position.y, wall.position.z);
                legacyWalls++;
            }

            foreach (var edge in new[] { "Entrance_ClearingEdge_13", "Entrance_ClearingEdge_14" })
                c.Find(c.Clearing, edge).gameObject.SetActive(false);

            Canopy(c);
            ShiftTripoTrail(c);
            CutCorridor(c);

            var volume = c.Forest.Find("ForestBake_TrailAtmosphere")?.GetComponent<BoxCollider>();
            if (volume != null) volume.size = new Vector3(2f * (HalfWidth + 4f), volume.size.y, volume.size.z);
            var triggers = c.Scene.GetRootGameObjects().Single(r => r.name == "[Flow]").transform.Find("Triggers");
            foreach (var name in new[] { "AutumnZoneTrigger_Trail", "TrailActivationTrigger" })
            {
                var box = triggers.Find(name)?.GetComponent<BoxCollider>();
                if (box != null && box.size.x < 2f * HalfWidth + 2f) box.size = new Vector3(2f * HalfWidth + 2f, box.size.y, box.size.z);
            }

            var tuning = AssetDatabase.LoadAssetAtPath<ScriptableObject>("Assets/_Game/Data/Autumn/BaihuTuning.asset");
            if (tuning != null)
            {
                var so = new SerializedObject(tuning);
                so.FindProperty("trailEyesSideOffset").floatValue = EyesOffset;
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(tuning);
            }

            // Перепечённые чанки снова с прокси тени только в LOD0 — возвращаем прокси во все LOD (шаг 11 делает то же для всех).
            ShadowProxies(c, out _, out _, out _);
            c.Report.Add($"Trail width {2f * OldHalfWidth:F2} -> {2f * HalfWidth:F2} m; ambush/eyes offset {EyesOffset:F2} m; walls moved {legacyWalls}.");
        }

        static int BuildTrailChunk(Context c, int side, int index, List<Vector3> ambush, HashSet<string> meshes)
        {
            string sideName = side < 0 ? "Left" : "Right";
            string name = $"ForestBake_Chunk_{sideName}_{index:00}";
            Transform chunk = c.Find(c.Forest, name);
            var source = c.Find(chunk, name + "_LOD0").GetComponent<MeshRenderer>();
            Material[] materials = source.sharedMaterials;

            const float length = 10f;
            float z0 = StartZ + index * length;
            var outward = new Vector3(side, 0f, 0f);
            Vector3 center = new Vector3(CenterX + side * (HalfWidth + 2.9f), 0f, z0 + length * 0.5f);
            center.y = Ground(c.Terrain, center);
            chunk.SetPositionAndRotation(center, Quaternion.identity);

            var random = new Random(70411 + index * 17027 + (side < 0 ? 0 : 913));
            var list = new List<AutumnDenseForest.Plant>();
            var bands = new List<int>();
            for (int r = 0; r < Rows.Length; r++)
            {
                Row row = Rows[r];
                for (float slot = row.Step * (0.27f + r * 0.11f % 0.66f); slot < length; slot += Range(random, row.Step * 0.88f, row.Step * 1.08f))
                {
                    float z = z0 + Mathf.Clamp(slot + Range(random, -0.12f, 0.12f), 0.04f, length - 0.04f);
                    float depth = Range(random, row.Min, row.Max);
                    bool keep = random.NextDouble() < row.Keep;
                    bool partner = row.Step < 0.5f && random.NextDouble() < 0.30;
                    float partnerZ = Mathf.Clamp(z + Range(random, 0.08f, 0.18f) * (random.Next(2) == 0 ? -1f : 1f), z0 + 0.025f, z0 + length - 0.025f);
                    float partnerDepth = Range(random, row.Min, row.Max);
                    if (keep) TryAdd(z, depth);
                    if (keep && partner) TryAdd(partnerZ, partnerDepth);

                    void TryAdd(float pz, float pd)
                    {
                        var plant = MakePlant(c.Terrain, random, side, pz, pd, row.Band);
                        if (row.Band < 2 && BlocksSight(plant, ambush, side)) return;
                        list.Add(plant);
                        bands.Add(row.Band);
                    }
                }
            }

            CloseWallGaps(c.Terrain, list, bands, side, z0, length, random);

            int hue = random.Next(4);
            var lods = new LOD[3];
            for (int lod = 0; lod < 3; lod++)
            {
                var geometry = new Geometry(center, 2);
                for (int i = 0; i < list.Count; i++)
                {
                    AutumnDenseForest.AddCulm(geometry, list[i], lod, hue);
                    AutumnDenseForest.AddLeaves(geometry, list[i], lod, bands[i] == 0 ? FrontLeafFloor : 0f);
                }

                string lodName = $"{name}_LOD{lod}";
                Mesh mesh = SaveMesh($"{ForestFolder}/{lodName}.asset", geometry.MakeMesh(), meshes);
                MeshRenderer renderer = Render(Node(chunk, lodName, center), mesh, materials,
                    ShadowCastingMode.Off, RendererFlags | StaticEditorFlags.OccluderStatic);
                Renderer[] renderers = lod == 0
                    ? new Renderer[] { renderer, AutumnDenseForest.AddShadows(chunk, center, list, hue, materials[0], meshes) }
                    : new Renderer[] { renderer };
                lods[lod] = new LOD(TrailThresholds[lod], renderers);
            }

            SetLods(chunk, lods);

            int wallLayer = LayerMask.NameToLayer("Wall");
            const int segments = 3;
            for (int i = 0; i < segments; i++)
            {
                float segment = length / segments;
                var point = new Vector3(CenterX + side * (HalfWidth + 0.17f), 0f, z0 + segment * (i + 0.5f));
                point.y = Ground(c.Terrain, point) + 1.24f;
                Transform node = Node(chunk, $"{name}_Collision_{i}", point);
                node.gameObject.layer = wallLayer;
                Component<BoxCollider>(node.gameObject).size = new Vector3(0.34f, 2.6f, segment + 0.015f);
            }

            return list.Count;
        }

        static AutumnDenseForest.Plant MakePlant(Terrain terrain, Random random, int side, float z, float depth, int band)
        {
            var outward = new Vector3(side, 0f, 0f);
            var along = Vector3.forward;
            var position = new Vector3(CenterX + side * (HalfWidth + depth), 0f, z);
            position.y = Ground(terrain, position) - 0.025f;
            float height = Range(random, 10f, 16f);
            float angle = Range(random, 0f, 2f * Mathf.PI);
            Vector3 lean = (outward * Mathf.Cos(angle) + along * Mathf.Sin(angle)) *
                           (height * Mathf.Tan(Range(random, 0f, 4f) * Mathf.Deg2Rad));
            if (band == 0 && Vector3.Dot(lean, outward) < 0f) lean = Vector3.Reflect(lean, outward);
            int row = band == 0 ? 0 : band == 1 ? 1 : 3;
            return new AutumnDenseForest.Plant(position, outward, lean, height, Range(random, 0.061f, 0.119f),
                Range(random, 0.42f, 0.66f), random.NextDouble() >= 0.60, row, random.Next());
        }

        // Линия взгляда с тропы на глаза у каждой AmbushPoint_Trail: стебли первых рядов на высоте морды её не перекрывают.
        static bool BlocksSight(AutumnDenseForest.Plant plant, List<Vector3> ambush, int side)
        {
            Vector3 foot = plant.Center(0f);
            float t = Mathf.Clamp01((1.35f) / plant.Height);
            Vector3 p = plant.Center(t);
            var flat = new Vector2(p.x, p.z);
            foreach (Vector3 eye in ambush)
            {
                if (Mathf.Sign(eye.x - CenterX) != side) continue;
                var e = new Vector2(eye.x, eye.z);
                if (DistanceToSegment(flat, new Vector2(CenterX, eye.z - 8f), e) < 0.5f) return true;
                if (DistanceToSegment(flat, new Vector2(CenterX, eye.z - 2f), e) < 0.5f) return true;
                if (DistanceToSegment(flat, new Vector2(CenterX - side * 1.5f, eye.z + 3f), e) < 0.45f) return true;
            }
            return false;
        }

        static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(0.0001f, ab.sqrMagnitude));
            return Vector2.Distance(p, a + ab * t);
        }

        // Как CloseEyeLevelGaps в AutumnDenseForest, но только для плотной стены (band 2).
        static void CloseWallGaps(Terrain terrain, List<AutumnDenseForest.Plant> plants, List<int> bands, int side,
            float z0, float length, Random random)
        {
            const float maxGap = 0.142f;
            var coverage = new List<Vector2>();
            for (int i = 0; i < plants.Count; i++)
            {
                if (bands[i] != 2) continue;
                var plant = plants[i];
                Vector3 foot = plant.Center(0f);
                float eye = Ground(terrain, foot) + 1.6f;
                float height = (eye - foot.y) / plant.Height;
                float z = plant.Center(height).z;
                float radius = plant.Radius * Mathf.Lerp(1f, 0.49f, height) - 0.006f;
                coverage.Add(new Vector2(z - radius, z + radius));
            }

            coverage.Sort((a, b) => a.x.CompareTo(b.x));
            float covered = z0;
            var gaps = new List<Vector2>();
            foreach (Vector2 interval in coverage)
            {
                if (interval.x - covered > (covered <= z0 ? maxGap * 0.5f : maxGap)) gaps.Add(new Vector2(covered, interval.x));
                covered = Mathf.Max(covered, interval.y);
            }
            if (z0 + length - covered > maxGap * 0.5f) gaps.Add(new Vector2(covered, z0 + length));

            foreach (Vector2 gap in gaps)
            {
                int stems = Mathf.CeilToInt((gap.y - gap.x) / 0.16f);
                for (int i = 0; i < stems; i++)
                {
                    float z = Mathf.Lerp(gap.x, gap.y, (i + 0.5f) / stems);
                    plants.Add(MakePlant(terrain, random, side, z, Range(random, 3.45f, 4.1f), 2));
                    bands.Add(2);
                }
            }
        }

        static void ShiftTrailGrass(Context c)
        {
            int moved = 0;
            foreach (Transform chunk in c.Grass)
            {
                bool left = chunk.name.StartsWith("DenseGrass_Chunk_Left_", StringComparison.Ordinal);
                bool right = chunk.name.StartsWith("DenseGrass_Chunk_Right_", StringComparison.Ordinal);
                if (!left && !right) continue;
                var renderer = chunk.GetComponentsInChildren<MeshRenderer>(true).FirstOrDefault(r => r.name.EndsWith("_LOD0", StringComparison.Ordinal));
                if (renderer == null) continue;
                foreach (var filter in chunk.GetComponentsInChildren<MeshFilter>(true))
                    filter.sharedMesh = Original(filter, $"{Generated}/DenseGrass/{filter.name}.asset");
                renderer.ResetBounds();
                float edge = left ? renderer.bounds.max.x : renderer.bounds.min.x;
                float target = CenterX + (left ? -HalfWidth : HalfWidth);
                chunk.position += new Vector3(target - edge, 0f, 0f);

                // Живая кромка: в полосе глаз тигра (до EyesOffset) трава ~0.8 м, дальше плавно дорастает до полной высоты.
                // Морда на высоте 1.2–1.6 м у новой кромки остаётся над травой, тело — в высокой траве и бамбуке за ней.
                foreach (var filter in chunk.GetComponentsInChildren<MeshFilter>(true))
                {
                    Mesh original = filter.sharedMesh;
                    var vertices = original.vertices;
                    for (int i = 0; i < vertices.Length; i++)
                    {
                        Vector3 world = filter.transform.TransformPoint(vertices[i]);
                        float depth = Mathf.Abs(world.x - CenterX) - HalfWidth;
                        float scale = Mathf.Lerp(0.45f, 1f, Fade(EyesOffset - HalfWidth + 0.25f, EyesOffset - HalfWidth + 1.3f, depth));
                        float ground = Ground(c.Terrain, world);
                        world.y = ground + (world.y - ground) * scale;
                        vertices[i] = filter.transform.InverseTransformPoint(world);
                    }
                    var mesh = Object.Instantiate(original);
                    mesh.vertices = vertices;
                    mesh.RecalculateBounds();
                    filter.sharedMesh = SaveOwnMesh($"{Folder}/DenseGrass/{filter.name}.asset", mesh);
                }
                moved++;
            }
            c.Report.Add($"Trail grass: {moved} chunks moved to the new edge (x = 70 ± {HalfWidth:F2}); edge grass 45% height in the eyes band, 100% from {EyesOffset - HalfWidth + 1.3f:F2} m.");
        }

        // Свод над тропой (GDD-AU: «свод из наклонённых стеблей»). Было 36 стеблей, корни у самой кромки — в окне для глаз
        // тигра. Теперь корни за первыми редкими рядами (глубже глаз, стебли на высоте морды её не закрывают), вершины
        // перекинуты через тропу и дальше; с каждой стороны шаг ≈ ArchSpacing. Три меша по ArchSpan м вдоль Z — вся тропа.
        const float ArchStartZ = 9f, ArchSpan = 51f, ArchSpacing = 1.9f;

        static void Canopy(Context c)
        {
            int plants = 0;
            for (int start = 0; start < 3; start++)
            {
                Transform node = c.Find(c.Polish, $"Canopy_{start}");
                Material[] materials = node.GetComponent<MeshRenderer>().sharedMaterials;
                float z0 = ArchStartZ + start * ArchSpan;
                var origin = new Vector3(CenterX, 0f, z0 + ArchSpan * 0.5f);
                var random = new Random(55117 + start * 977);
                var geometry = new Geometry(origin, 2);
                foreach (int side in new[] { -1, 1 })
                for (float z = z0 + Range(random, 0f, ArchSpacing); z < z0 + ArchSpan;
                     z += Range(random, ArchSpacing * 0.7f, ArchSpacing * 1.3f))
                {
                    var foot = new Vector3(CenterX + side * (HalfWidth + Range(random, 1.5f, 3.0f)), 0f, z);
                    foot.y = Ground(c.Terrain, foot) - 0.09f;
                    AutumnDenseForest.AddEntrancePlant(geometry, foot, new Vector3(-side, 0f, 0f),
                        new Vector3(-side * Range(random, 7f, 10.5f), 0f, Range(random, -0.9f, 0.9f)),
                        Range(random, 11f, 15f), Range(random, 0.045f, 0.075f), random);
                    plants++;
                }

                node.SetPositionAndRotation(origin, Quaternion.identity);
                node.GetComponent<MeshFilter>().sharedMesh = SaveOwnMesh($"{Folder}/Canopy_{start}.asset", geometry.MakeMesh());
                var renderer = node.GetComponent<MeshRenderer>();
                renderer.sharedMaterials = materials;
                // Свод отбрасывает пятнистую тень на тропу: она держится на всём протяжении, а не только у камеры.
                renderer.shadowCastingMode = ShadowCastingMode.On;
            }
            c.Report.Add($"Arch bamboo: {plants} leaning stems over the trail (was 36), roots 1.5-3 m behind the edge, " +
                         $"step ~{ArchSpacing} m per side, z {ArchStartZ}..{ArchStartZ + 3f * ArchSpan}; they cast shadows.");
        }

        static void ShiftTripoTrail(Context c)
        {
            var root = c.Find(c.Props, "TripoProp_Root");
            int batches = 0, instances = 0;
            foreach (Transform batch in root)
            {
                if (!batch.name.StartsWith("TripoProp_Batch_Trail_", StringComparison.Ordinal)) continue;
                foreach (var filter in batch.GetComponentsInChildren<MeshFilter>(true))
                {
                    Mesh original = Original(filter, $"{Generated}/Tripo/Chunks/{filter.name}.asset");
                    var vertices = original.vertices;
                    for (int i = 0; i < vertices.Length; i++)
                    {
                        Vector3 world = filter.transform.TransformPoint(vertices[i]);
                        world.x += Mathf.Sign(world.x - CenterX) * Shift;
                        vertices[i] = filter.transform.InverseTransformPoint(world);
                    }
                    var mesh = Object.Instantiate(original);
                    mesh.vertices = vertices;
                    mesh.RecalculateBounds();
                    filter.sharedMesh = SaveOwnMesh($"{Folder}/Tripo/{filter.name}.asset", mesh);
                }
                batch.GetComponent<LODGroup>()?.RecalculateBounds();
                batches++;
            }

            foreach (Transform instance in c.Find(root, "TripoProp_Instances"))
            {
                if (!instance.name.StartsWith("TripoProp_Trail_", StringComparison.Ordinal)) continue;
                float dx = instance.position.x - CenterX;
                if (Mathf.Abs(dx) >= HalfWidth) continue;
                instance.position += new Vector3(Mathf.Sign(dx) * Shift, 0f, 0f);
                instances++;
            }
            c.Report.Add($"Tripo trail props: {batches} batches and {instances} collider instances moved to the new edge.");
        }

        static bool InCorridor(Vector3 p, float margin = 0.2f) =>
            p.z > 9.3f && p.z < 162f && Mathf.Abs(p.x - CenterX) < HalfWidth + margin;

        // Всё, что после расширения оказалось внутри тропы на входе с поляны: подлесок, солома, Tripo-пучки поляны.
        static void CutCorridor(Context c)
        {
            int removed = 0;
            removed += CutPlants(c.Find(c.Polish, "EntranceUnderstory"), "ScenePolish/EntranceUnderstory.asset", 0, null, null, -1,
                foot => InCorridor(foot, 0.35f));
            foreach (var name in new[] { "EntranceFerns", "EntranceStraw" })
                removed += CutSmall(c.Find(c.Polish, name), $"ScenePolish/{name}.asset", p => InCorridor(p));
            removed += CutSmall(c.Find(c.Clearing, "Entrance_ClearingStraw"), "Entrance/Entrance_ClearingStraw.asset", p => InCorridor(p));

            var root = c.Find(c.Props, "TripoProp_Root");
            foreach (Transform batch in root)
            {
                if (!batch.name.StartsWith("TripoProp_Batch_Clearing_", StringComparison.Ordinal)) continue;
                foreach (var filter in batch.GetComponentsInChildren<MeshFilter>(true))
                    removed += CutSmall(filter.transform, $"Tripo/Chunks/{filter.name}.asset", p => InCorridor(p, 0.4f), "Tripo/");
                batch.GetComponent<LODGroup>()?.RecalculateBounds();
            }
            foreach (Transform instance in c.Find(root, "TripoProp_Instances"))
                if (instance.name.StartsWith("TripoProp_Clearing_", StringComparison.Ordinal) && InCorridor(instance.position, 0.4f) &&
                    instance.GetComponent<Collider>() == null)
                    instance.gameObject.SetActive(false);
            c.Report.Add($"Corridor cleanup: {removed} plant/tuft parts removed from the new trail mouth.");
        }

        // ------------------------------------------------------------------ 3. unused bamboo

        internal static bool InsideBackdrop(Vector3 p, float margin)
        {
            if (p.z > WallZ && Vector2.Distance(new Vector2(p.x, p.z), new Vector2(CenterX, 0f)) <= BackdropClearingRadius - margin) return true;
            if (p.z > 0f && p.z < 170f && Mathf.Abs(p.x - CenterX) <= BackdropTrailHalf - margin) return true;
            return Vector2.Distance(new Vector2(p.x, p.z), new Vector2(CenterX, 188f)) <= BackdropArenaRadius - margin;
        }

        static void PruneBamboo(Context c)
        {
            // Легаси Bamboo_Giant — только источник для ForestBake_Grove. Убираем то, что за чёрным задником (не видно)
            // и то, что попало в первые редкие ряды у новой тропы. Пользовательские выключенные не трогаем.
            Transform legacy = c.Find(c.Props, "Bamboo");
            var left = new List<Transform>();
            var right = new List<Transform>();
            int disabledFar = 0, disabledFront = 0, alreadyOff = 0;
            foreach (Transform plant in legacy)
            {
                if (!plant.name.StartsWith("Bamboo_Giant_", StringComparison.Ordinal) || !plant.TryGetComponent<LODGroup>(out _)) continue;
                if (!plant.gameObject.activeSelf) { alreadyOff++; continue; }
                Vector3 p = plant.position;
                bool front = p.z > 9f && p.z < 162f && Mathf.Abs(p.x - CenterX) < HalfWidth + 1.4f;
                bool far = !InsideBackdrop(p, 0.3f);
                if (front || far)
                {
                    plant.gameObject.SetActive(false);
                    if (front) disabledFront++; else disabledFar++;
                    continue;
                }
                (p.x < CenterX ? left : right).Add(plant);
            }

            foreach (var (sideName, plants, seed) in new[] { ("Left", left, 91873 + 14029), ("Right", right, 91873 + 15737) })
            {
                var node = c.Find(c.Forest, "ForestBake_Grove_" + sideName);
                Material[] materials = node.GetComponent<MeshRenderer>().sharedMaterials;
                var geometry = new Geometry(c.Forest.position, 2);
                var random = new Random(seed);
                foreach (Transform plant in plants) AutumnDenseForest.AddGrovePlant(geometry, plant, random);
                node.GetComponent<MeshFilter>().sharedMesh = SaveOwnMesh($"{Folder}/ForestBake_Grove_{sideName}.asset", geometry.MakeMesh());
                node.GetComponent<MeshRenderer>().sharedMaterials = materials;
            }

            int culms = CutPlants(c.Find(c.Clearing, "Entrance_ClearingCulm"), "Entrance/Entrance_ClearingCulm.asset", 0,
                c.Find(c.Clearing, "Entrance_ClearingLeaves"), "Entrance/Entrance_ClearingLeaves.asset", 0,
                foot => !InsideBackdrop(foot, -1.5f) || InCorridor(foot, 0.35f));

            c.Report.Add($"Legacy bamboo: grove {left.Count}+{right.Count} kept; disabled {disabledFar} behind the backdrop and " +
                         $"{disabledFront} in the sparse front rows; {alreadyOff} user-disabled untouched. Clearing culm parts removed: {culms}.");
        }

        // ------------------------------------------------------------------ 4. black backdrop

        static void Backdrop(Context c)
        {
            Transform root = c.Find(c.Level, "Atmosphere/BambooBackdrop_Black");
            var material = root.GetComponentsInChildren<MeshRenderer>(true).Select(r => r.sharedMaterial).First(m => m != null);
            material.SetFloat("_DoubleSidedEnable", 1f);
            material.SetFloat("_CullMode", 0f);
            material.SetFloat("_CullModeForward", 0f);
            material.SetColor("_UnlitColor", new Color(0.008f, 0.008f, 0.008f, 1f));
            material.SetColor("_EmissiveColor", Color.black);
            UnityEngine.Rendering.HighDefinition.HDMaterial.ValidateMaterial(material);
            EditorUtility.SetDirty(material);
            foreach (Transform child in root)
                if (child.name != "Loop") child.gameObject.SetActive(false);

            var path = new List<Vector3>();
            void Arc(Vector3 center, float radius, float fromDeg, float toDeg)
            {
                int steps = Mathf.CeilToInt(Mathf.Abs(toDeg - fromDeg) * Mathf.Deg2Rad * radius / 1.5f);
                for (int i = path.Count > 0 ? 1 : 0; i <= steps; i++)
                {
                    float a = Mathf.Lerp(fromDeg, toDeg, (float)i / steps) * Mathf.Deg2Rad;
                    path.Add(center + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * radius);
                }
            }
            void Line(Vector3 a, Vector3 b)
            {
                int steps = Mathf.CeilToInt(Vector3.Distance(a, b) / 1.5f);
                for (int i = 1; i <= steps; i++) path.Add(Vector3.Lerp(a, b, (float)i / steps));
            }

            var clearing = new Vector3(CenterX, 0f, 0f);
            var arena = new Vector3(CenterX, 0f, 188f);
            float wallAngle = Mathf.Asin(-WallZ / BackdropClearingRadius) * Mathf.Rad2Deg;
            float clearingJoin = Mathf.Acos(BackdropTrailHalf / BackdropClearingRadius) * Mathf.Rad2Deg;
            float joinZ = Mathf.Sqrt(BackdropClearingRadius * BackdropClearingRadius - BackdropTrailHalf * BackdropTrailHalf);
            float arenaZ = 188f - Mathf.Sqrt(BackdropArenaRadius * BackdropArenaRadius - BackdropTrailHalf * BackdropTrailHalf);
            float arenaJoin = Mathf.Atan2(arenaZ - 188f, -BackdropTrailHalf) * Mathf.Rad2Deg + 360f;

            Arc(clearing, BackdropClearingRadius, 180f + wallAngle, 180f - clearingJoin);
            Line(path[path.Count - 1], new Vector3(CenterX - BackdropTrailHalf, 0f, arenaZ));
            Arc(arena, BackdropArenaRadius, arenaJoin, 540f - arenaJoin - 360f + 0f);
            Line(path[path.Count - 1], new Vector3(CenterX + BackdropTrailHalf, 0f, joinZ));
            Arc(clearing, BackdropClearingRadius, clearingJoin, -wallAngle);

            var geometry = new Geometry(Vector3.zero, 1);
            float travelled = 0f;
            for (int i = 1; i < path.Count; i++)
            {
                Vector3 a = path[i - 1], b = path[i];
                float ta = travelled, tb = travelled + Vector3.Distance(a, b);
                travelled = tb;
                float ha = 9.6f + 1.3f * Mathf.Sin(ta * 0.37f) + 0.6f * Mathf.Sin(ta * 1.13f);
                float hb = 9.6f + 1.3f * Mathf.Sin(tb * 0.37f) + 0.6f * Mathf.Sin(tb * 1.13f);
                a.y = Ground(c.Terrain, a) - 0.6f;
                b.y = Ground(c.Terrain, b) - 0.6f;
                geometry.Quad(0, a, b, b + Vector3.up * hb, a + Vector3.up * ha, new Rect(0f, 0f, 1f, 1f));
            }

            Transform loop = root.Find("Loop");
            if (loop == null)
            {
                loop = new GameObject("Loop").transform;
                loop.SetParent(root, false);
            }
            loop.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            loop.gameObject.layer = LayerMask.NameToLayer("Ignore Raycast");
            var renderer = Render(loop, SaveOwnMesh($"{Folder}/BambooBackdrop_Loop.asset", geometry.MakeMesh()),
                new[] { material }, ShadowCastingMode.Off, StaticEditorFlags.BatchingStatic);
            renderer.receiveShadows = false;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            renderer.allowOcclusionWhenDynamic = true;
            c.Report.Add($"Black backdrop: one loop, {path.Count - 1} panels, {travelled:F0} m; clearing r{BackdropClearingRadius}, " +
                         $"trail ±{BackdropTrailHalf}, arena r{BackdropArenaRadius}, height 8.3..11.5 m.");
        }

        // ------------------------------------------------------------------ 5. stone mound + hole

        const float DeckY = 1.2f, DeckFrontZ = -5.6f, PathEndZ = 2.6f, PathHalf = 2.6f, ShoulderWidth = 1.6f;
        const float MoundMinX = 55.5f, MoundMaxX = 84.5f, MoundMaxZ = 5.4f;

        static float PathY(float z) =>
            z <= DeckFrontZ ? DeckY : DeckY * (1f - Fade(0f, 1f, (z - DeckFrontZ) / (PathEndZ - DeckFrontZ)));

        static float HeapY(float x, float z)
        {
            float rx = (x - CenterX) / 13.5f, rz = (z - WallZ) / 11.8f;
            float r = Mathf.Sqrt(rx * rx + rz * rz);
            if (r >= 1f) return 0f;
            float h = 3.3f * Mathf.Pow(1f - r, 1.2f);
            h += (Mathf.PerlinNoise(x * 0.33f + 3.1f, z * 0.33f + 9.7f) - 0.5f) * 0.45f * Mathf.Clamp01(h * 1.5f);
            return Mathf.Max(0f, h);
        }

        internal static float MoundY(float x, float z)
        {
            if (z < WallZ - 0.2f) return 0f;
            float path = PathY(z);
            float dx = Mathf.Abs(x - CenterX);
            if (dx >= PathHalf + ShoulderWidth) return HeapY(x, z);
            float heap = Mathf.Max(HeapY(x, z), path);
            float s = Fade(0f, 1f, (dx - PathHalf) / ShoulderWidth);
            return Mathf.Lerp(path, heap, s);
        }

        static Vector3 MoundNormal(float x, float z)
        {
            const float e = 0.15f;
            float dx = MoundY(x + e, z) - MoundY(x - e, z);
            float dz = MoundY(x, z + e) - MoundY(x, z - e);
            return new Vector3(-dx, 2f * e, -dz).normalized;
        }

        static void StoneMound(Context c)
        {
            // Насыпь из круглых камней вместо лестницы (силуэт грейбокса: конус от портала к земле).
            c.Find(c.EntranceFix, "Slope").gameObject.SetActive(false);
            foreach (var name in new[] { "WornStonePaving", "PavingInfill", "RusticatedPlinth" })
                c.Find(c.EntranceFix, "Entrance_Polish/" + name).gameObject.SetActive(false);

            Transform root = c.Props.Find("Start_StoneMound");
            if (root == null)
            {
                root = new GameObject("Start_StoneMound").transform;
                root.SetParent(c.Props, false);
            }
            root.SetPositionAndRotation(Vector3.zero, Quaternion.identity);

            var stoneMaterial = AssetDatabase.LoadAssetAtPath<Material>(Location + "/Materials/M_Autumn_Stone.mat");
            var pebbleMaterial = AssetDatabase.LoadAssetAtPath<Material>(Location + "/Materials/M_Autumn_Pebbles.mat");
            StoneSurface(stoneMaterial, c.Report);
            // Оба материала используются только насыпью: бурые камни насыпи (GDD-AU §03, «Камни» #78583D),
            // подложка чуть светлее, чтобы камни на ней читались.
            pebbleMaterial.SetFloat("_NormalScale", 1.3f);
            AutumnFixPalette.Tint(pebbleMaterial, AutumnFixPalette.StoneBedAlbedo, c.Report);

            // Подложка и коллайдер ходьбы из одной высотной сетки.
            const float step = 0.35f;
            int nx = Mathf.CeilToInt((MoundMaxX - MoundMinX) / step) + 1;
            int nz = Mathf.CeilToInt((MoundMaxZ - WallZ) / step) + 1;
            Mesh Grid(float lift)
            {
                var verts = new List<Vector3>();
                var uvs = new List<Vector2>();
                var tris = new List<int>();
                for (int iz = 0; iz < nz; iz++)
                for (int ix = 0; ix < nx; ix++)
                {
                    float x = Mathf.Min(MoundMinX + ix * step, MoundMaxX);
                    float z = Mathf.Min(WallZ + iz * step, MoundMaxZ);
                    float y = MoundY(x, z);
                    verts.Add(new Vector3(x, y > 0.001f ? y + lift : -0.15f, z));
                    uvs.Add(new Vector2(x / 0.75f, z / 0.75f));
                    if (ix > 0 && iz > 0)
                    {
                        int a = iz * nx + ix, b = a - 1, d = a - nx, e = d - 1;
                        tris.AddRange(new[] { e, b, a, e, a, d });
                    }
                }
                var mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
                mesh.SetVertices(verts);
                mesh.SetUVs(0, uvs);
                mesh.SetTriangles(tris, 0);
                mesh.RecalculateNormals();
                mesh.RecalculateTangents();
                mesh.RecalculateBounds();
                return mesh;
            }

            var bed = Node(root, "Mound_Bed", Vector3.zero);
            var bedRenderer = Render(bed, SaveOwnMesh($"{Folder}/Mound_Bed.asset", Grid(-0.07f)), new[] { pebbleMaterial },
                ShadowCastingMode.Off, RendererFlags);
            var walk = Node(root, "Mound_Walk", Vector3.zero);
            walk.gameObject.layer = LayerMask.NameToLayer("Ground");
            Component<MeshCollider>(walk.gameObject).sharedMesh = SaveOwnMesh($"{Folder}/Mound_Walk.asset", Grid(0f));

            // Порядок подассетов FBX между сессиями редактора не гарантирован: сортируем, чтобы насыпь не менялась.
            Mesh[] cobbles = AssetDatabase.LoadAllAssetsAtPath(Location + "/Models/SM_RoundedCobblePack_Fixed.fbx").OfType<Mesh>()
                .OrderBy(m => m.name, StringComparer.Ordinal).ToArray();
            Mesh[] pebbles = AssetDatabase.LoadAllAssetsAtPath(Location + "/Models/SM_StonesPebblesPack_Fixed.fbx").OfType<Mesh>()
                .OrderBy(m => m.name, StringComparer.Ordinal).ToArray();
            if (cobbles.Length == 0 || pebbles.Length == 0) throw new InvalidOperationException("Stone packs are missing.");

            var random = new Random(4242);
            var placed = new List<Vector4>();
            var large = new List<CombineInstance>();
            var medium = new List<CombineInstance>();
            var small = new List<CombineInstance>();
            var boulders = new List<(Vector3 center, float radius)>();

            // Меши паков тяжёлые (~1100 треугольников на камень): мелочь даёт текстура подложки, а камней — сотни, не тысячи.
            Scatter(cobbles, large, 45, 0.60f, 1.10f, 0.38f, flankOnly: true, minHeight: 0.3f, boulders);
            Scatter(cobbles, medium, 210, 0.28f, 0.52f, 0.42f, flankOnly: false, minHeight: 0.04f, null);
            Scatter(pebbles, small, 24, 0.08f, 0.15f, 0.35f, flankOnly: false, minHeight: 0.0f, null);

            void Scatter(Mesh[] source, List<CombineInstance> output, int count, float minSize, float maxSize, float sink,
                bool flankOnly, float minHeight, List<(Vector3, float)> colliders)
            {
                int attempts = 0;
                while (output.Count < count && attempts++ < count * 40)
                {
                    float x = Range(random, MoundMinX + 0.5f, MoundMaxX - 0.5f);
                    float z = Range(random, WallZ + 0.25f, MoundMaxZ - 0.3f);
                    float y = MoundY(x, z);
                    bool onPath = Mathf.Abs(x - CenterX) < PathHalf + 0.3f;
                    if (y < minHeight || (flankOnly && onPath) || (y < 0.02f && random.NextDouble() < 0.6)) continue;
                    if (Mathf.Abs(x - CenterX) < 2.6f && z < DeckFrontZ) continue;
                    float size = Range(random, minSize, maxSize) * (onPath ? 0.8f : 1f);
                    if (placed.Any(p => (new Vector2(p.x - x, p.z - z)).magnitude < (p.w + size) * 0.42f)) continue;

                    Mesh mesh = source[random.Next(source.Length)];
                    Vector3 extent = mesh.bounds.size;
                    float scale = size / Mathf.Max(extent.x, Mathf.Max(extent.y, extent.z));
                    Vector3 normal = MoundNormal(x, z);
                    Quaternion rotation = Quaternion.FromToRotation(Vector3.up, normal) *
                        Quaternion.Euler(Range(random, -12f, 12f), Range(random, 0f, 360f), Range(random, -12f, 12f));
                    if (onPath) rotation = Quaternion.FromToRotation(Vector3.up, normal) * Quaternion.Euler(0f, Range(random, 0f, 360f), 0f);

                    var matrix = Matrix4x4.TRS(Vector3.zero, rotation, Vector3.one * scale);
                    float lowest = float.MaxValue, highest = float.MinValue;
                    Bounds b = mesh.bounds;
                    for (int k = 0; k < 8; k++)
                    {
                        var corner = new Vector3((k & 1) == 0 ? b.min.x : b.max.x, (k & 2) == 0 ? b.min.y : b.max.y, (k & 4) == 0 ? b.min.z : b.max.z);
                        float cy = matrix.MultiplyPoint3x4(corner).y;
                        lowest = Mathf.Min(lowest, cy);
                        highest = Mathf.Max(highest, cy);
                    }
                    float tall = highest - lowest;
                    float embed = onPath ? 0.55f : sink;
                    var position = new Vector3(x, y - lowest - tall * embed, z);
                    output.Add(new CombineInstance { mesh = mesh, transform = Matrix4x4.TRS(position, rotation, Vector3.one * scale) });
                    placed.Add(new Vector4(x, y, z, size));
                    colliders?.Add((new Vector3(x, y + tall * (0.5f - embed) * 0.8f, z), size * 0.42f));
                }
            }

            Mesh Combine(List<CombineInstance> list)
            {
                var mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
                mesh.CombineMeshes(list.ToArray(), true, true);
                mesh.RecalculateBounds();
                return mesh;
            }

            var largeRenderer = Render(Node(root, "Mound_Stones_Large", Vector3.zero), SaveOwnMesh($"{Folder}/Mound_Stones_Large.asset", Combine(large)),
                new[] { stoneMaterial }, ShadowCastingMode.On, RendererFlags);
            var mediumRenderer = Render(Node(root, "Mound_Stones_Medium", Vector3.zero), SaveOwnMesh($"{Folder}/Mound_Stones_Medium.asset", Combine(medium)),
                new[] { stoneMaterial }, ShadowCastingMode.On, RendererFlags);
            // Мелкие камни — тем же материалом: один масштаб текстуры для всех размеров.
            var smallRenderer = Render(Node(root, "Mound_Pebbles", Vector3.zero), SaveOwnMesh($"{Folder}/Mound_Pebbles.asset", Combine(small)),
                new[] { stoneMaterial }, ShadowCastingMode.Off, RendererFlags);
            // Издалека (с середины тропы) остаются подложка и крупные камни.
            SetLods(root, new[]
            {
                new LOD(0.30f, new Renderer[] { bedRenderer, largeRenderer, mediumRenderer, smallRenderer }),
                new LOD(0.02f, new Renderer[] { bedRenderer, largeRenderer })
            });
            FillClearingGap(c);

            // Коллайдеры переиспользуются по имени: повторный прогон не пересоздаёт объекты и не меняет сцену.
            Transform colliders = Node(root, "Mound_BoulderColliders", Vector3.zero);
            var boulderNames = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < boulders.Count; i++)
            {
                var node = Node(colliders, $"Boulder_{i:00}", boulders[i].center);
                node.gameObject.layer = LayerMask.NameToLayer("Wall");
                Component<SphereCollider>(node.gameObject).radius = boulders[i].radius;
                boulderNames.Add(node.name);
            }
            for (int i = colliders.childCount - 1; i >= 0; i--)
                if (!boulderNames.Contains(colliders.GetChild(i).name)) Object.DestroyImmediate(colliders.GetChild(i).gameObject);

            // Дырка слева: у FootEast не было пары, со ступеней можно было уйти вдоль стены на −X.
            Transform east = c.Find(c.Clearing, "Entrance_ClearingFootEast");
            Transform west = c.Clearing.Find("Entrance_ClearingFootWest");
            if (west == null)
            {
                west = Object.Instantiate(east.gameObject, c.Clearing).transform;
                west.name = "Entrance_ClearingFootWest";
            }
            foreach (Transform foot in new[] { east, west })
            {
                var box = foot.GetComponent<BoxCollider>();
                box.size = new Vector3(box.size.x, 4.6f, box.size.z);
                float x = foot == east ? east.position.x : 2f * CenterX - east.position.x;
                foot.SetPositionAndRotation(new Vector3(x, 2.2f, east.position.z), east.rotation);
            }

            int verts = large.Concat(medium).Concat(small).Sum(i => i.mesh.vertexCount);
            c.Report.Add($"Stone mound: {large.Count} large (+{boulders.Count} colliders), {medium.Count} head-sized, {small.Count} pebbles, " +
                         $"{verts:N0} verts; peak {HeapY(CenterX + 4f, WallZ + 0.3f):F2} m, path {DeckY} -> 0 m over {PathEndZ - DeckFrontZ:F1} m. " +
                         "Stairs disabled; Entrance_ClearingFootWest added.");
        }

        // UV паков SM_RoundedCobblePack/SM_StonesPebblesPack — плоская проекция сверху на крошечный участок атласа
        // (0,38…0,62), а камни отмасштабированы от 0,08 до 1,1 м: плотность текселей разная в 10 раз, бока смазаны.
        // Вдобавок T_Cobble — мощёная кладка из разноцветных плит, и тайлинг 16×3 растягивал её в полосы.
        // Поэтому без правки геометрии: triplanar HDRP Lit в мировых координатах (одна плотность для всех камней,
        // швы смешиваются) и скан скалы Megascans Rock Cliff (ArtSource/Environment/Autumn/RockCliff) в его
        // реальном масштабе 2×2 м.
        const float StoneTileMeters = 2f;

        static void StoneSurface(Material stone, List<string> report)
        {
            const string textures = Location + "/Textures/";
            Texture2D Map(string file, bool srgb, bool normal)
            {
                string path = textures + file;
                var importer = (TextureImporter)AssetImporter.GetAtPath(path)
                               ?? throw new InvalidOperationException($"Missing {path} — run make_rock_cliff.py.");
                var type = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
                if (importer.textureType != type || importer.sRGBTexture != srgb || importer.anisoLevel != 4)
                {
                    importer.textureType = type;
                    importer.sRGBTexture = srgb;
                    importer.anisoLevel = 4;
                    importer.SaveAndReimport();
                }
                return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            }
            stone.SetTexture("_BaseColorMap", Map("T_RockCliff_BaseColor.jpg", true, false));
            stone.SetTexture("_NormalMap", Map("T_RockCliff_Normal.jpg", false, true));
            stone.SetTexture("_MaskMap", Map("T_RockCliff_Mask.png", false, false));
            stone.SetFloat("_MetallicRemapMax", 0f);
            stone.SetFloat("_SmoothnessRemapMin", 0f);
            stone.SetFloat("_SmoothnessRemapMax", 1f);
            stone.SetFloat("_AORemapMin", 0f);
            stone.SetFloat("_AORemapMax", 1f);
            foreach (var map in new[] { "_BaseColorMap", "_NormalMap", "_MaskMap" })
            {
                stone.SetTextureScale(map, Vector2.one);
                stone.SetTextureOffset(map, Vector2.zero);
            }
            stone.SetFloat("_UVBase", 5f); // UVBaseMapping.Triplanar
            stone.SetFloat("_ObjectSpaceUVMapping", 0f);
            stone.SetFloat("_TexWorldScale", 1f / StoneTileMeters);
            stone.SetFloat("_InvTilingScale", StoneTileMeters);
            stone.SetFloat("_NormalScale", 1.2f);
            UnityEngine.Rendering.HighDefinition.HDMaterial.ValidateMaterial(stone);
            AutumnFixPalette.Tint(stone, AutumnFixPalette.StoneAlbedo, report);
            report.Add($"Stone surface: triplanar world mapping, Megascans Rock Cliff every {StoneTileMeters} m (was T_Cobble 16×3 on pack UVs).");
        }

        // Кольцо бамбука поляны было разорвано на западе (≈162°…198°, проём под склон старой схемы) — это и есть
        // дырка слева от старта. Закрываем её чанками того же кольца, которые стояли за 60-метровой стеной и не были видны.
        static void FillClearingGap(Context c)
        {
            var pivot = new Vector3(CenterX, 0f, 0f);
            int moved = 0, hidden = 0;
            void Move(Transform root, string name, float yaw)
            {
                Transform t = c.Find(root, name);
                Quaternion target = Quaternion.Euler(0f, yaw, 0f);
                if (Quaternion.Angle(t.rotation, target) < 0.01f) return;
                if (Quaternion.Angle(t.rotation, Quaternion.identity) > 0.01f)
                    throw new InvalidOperationException($"{name} has an unexpected rotation.");
                t.SetPositionAndRotation(pivot + target * (t.position - pivot), target);
                t.gameObject.SetActive(true);
                moved++;
            }
            Move(c.Forest, "ForestBake_Chunk_ClearingSouth_01", 68f);
            Move(c.Forest, "ForestBake_Chunk_ClearingSouth_02", 78f);
            Move(c.Grass, "DenseGrass_Chunk_ClearingSouth_02", 68f);
            Move(c.Grass, "DenseGrass_Chunk_ClearingSouth_03", 68f);

            foreach (var name in new[] { "ForestBake_Chunk_ClearingSouth_03", "ForestBake_Chunk_ClearingSouth_04" })
            { c.Find(c.Forest, name).gameObject.SetActive(false); hidden++; }
            foreach (var name in new[] { "01", "04", "05", "06", "07" })
            { c.Find(c.Grass, "DenseGrass_Chunk_ClearingSouth_" + name).gameObject.SetActive(false); hidden++; }
            c.Report.Add($"Clearing gap: {moved} ring chunks moved from behind the wall into 162..204°; {hidden} hidden chunks disabled.");
        }

        // ------------------------------------------------------------------ 6. trail decals

        static void Decals(Context c)
        {
            // Декали вдоль тропы: разнесены по новой ширине (×3 от оси) и развёрнуты на 180° вокруг своего центра.
            // Размер и порядок материалов прежние. Декали поляны и арены не трогаются.
            Transform source = c.Find(c.Props, "GroundDecals");
            var groups = source.GetComponentsInChildren<MeshFilter>(true)
                .Where(f => f.sharedMesh != null && f.GetComponent<MeshRenderer>()?.sharedMaterial != null)
                .GroupBy(f => Mathf.FloorToInt(f.transform.position.z / 18f));
            int flipped = 0;
            foreach (var group in groups)
            {
                var origin = new Vector3(CenterX, 0f, group.Key * 18f + 9f);
                var subsets = group.GroupBy(f => f.GetComponent<MeshRenderer>().sharedMaterial)
                    .OrderBy(s => s.Key.name, StringComparer.Ordinal).ToArray();
                var geometry = new Geometry(origin, subsets.Length);
                for (int slot = 0; slot < subsets.Length; slot++)
                foreach (MeshFilter filter in subsets[slot])
                {
                    Matrix4x4 matrix = filter.transform.localToWorldMatrix;
                    Vector3 p = filter.transform.position;
                    if (p.z > 8f && p.z < 165f)
                    {
                        float dx = Mathf.Clamp((p.x - CenterX) * 3f, -(HalfWidth - 0.35f), HalfWidth - 0.35f);
                        var target = new Vector3(CenterX + dx, p.y, p.z);
                        matrix = Matrix4x4.Translate(target) * Matrix4x4.Rotate(Quaternion.Euler(0f, 180f, 0f)) *
                                 Matrix4x4.Translate(-p) * matrix;
                        flipped++;
                    }

                    Mesh mesh = filter.sharedMesh;
                    Vector3[] positions = mesh.vertices;
                    Vector2[] uv = mesh.uv;
                    var indices = new int[positions.Length];
                    for (int i = 0; i < positions.Length; i++)
                    {
                        Vector3 point = matrix.MultiplyPoint3x4(positions[i]);
                        point.y = Ground(c.Terrain, point) + 0.014f + TrailLift(point);
                        indices[i] = geometry.Vertex(point, Vector3.up, uv[i]);
                    }
                    int[] triangles = mesh.triangles;
                    for (int i = 0; i < triangles.Length; i += 3)
                        geometry.Triangle(slot, indices[triangles[i]], indices[triangles[i + 1]], indices[triangles[i + 2]]);
                }

                Transform node = c.Polish.Find($"Litter_{group.Key:00}");
                if (node == null) continue;
                var batch = geometry.MakeMesh();
                batch.RecalculateTangents();
                node.SetPositionAndRotation(origin, Quaternion.identity);
                node.GetComponent<MeshFilter>().sharedMesh = SaveOwnMesh($"{Folder}/Litter_{group.Key:00}.asset", batch);
                node.GetComponent<MeshRenderer>().sharedMaterials = subsets.Select(s => s.Key).ToArray();
            }
            DecalQuality(c);
            c.Report.Add($"Trail decals: {flipped} flipped 180° and spread to ±{HalfWidth - 0.35f:F2} m; ground offset 0.014 m (+{TrailSurfaceLift} m over the trail surface strip).");
        }

        // ------------------------------------------------------------------ 9. bamboo base litter

        // Подстилка у основания бамбука: якоря — реальные основания стеблей (вершины стеблей ниже 1,2 м над землёй),
        // от них квады сухих листьев и цветов уходят к открытому месту (тропа, поляна, арена) на 0,4–2,5 м.
        // Центр тропы читается: там только редкие мелкие пятна. Свой контейнер Autumn_ScenePolish/BambooLitter.
        const string LitterRoot = "BambooLitter";
        const float BaseHeight = 1.2f, BaseSpacing = 0.4f, TrailClear = 1.2f, LitterGroup = 18f;
        const float SandEdge = 25.6f;
        static readonly Vector3 ClearingCenter = new Vector3(CenterX, 0f, 0f);
        static readonly Vector3 ArenaCenter = new Vector3(CenterX, 0f, 188f);

        struct LitterQuad
        {
            internal Vector3 Center;
            internal float Size, Aspect, Yaw, Lift;
            internal int Slot;
        }

        // Доля якорей с квадом сухих листьев / цветов по зонам: на тропе гуще, за травой арены реже.
        struct LitterZone
        {
            internal float Dried, Flowers, Step;
            internal LitterZone(float dried, float flowers, float step) { Dried = dried; Flowers = flowers; Step = step; }
        }

        static readonly LitterZone TrailZone = new LitterZone(0.50f, 0.38f, 0.52f);
        static readonly LitterZone ClearingZone = new LitterZone(0.55f, 0.42f, 1.6f);
        static readonly LitterZone ArenaZone = new LitterZone(0.36f, 0.30f, 2.0f);

        static void BambooLitter(Context c)
        {
            var dried = AssetDatabase.LoadAssetAtPath<Material>(Location + "/Materials/M_Autumn_Decal_DriedBamboo.mat");
            var flowers = AssetDatabase.LoadAssetAtPath<Material>(Location + "/Materials/M_Autumn_Decal_BambooFlowers.mat");
            if (dried == null || flowers == null) throw new InvalidOperationException("Decal materials are missing.");

            DecalQuality(c);
            var bases = BambooBases(c, out string sources);
            var grid = new Dictionary<Vector2Int, List<Vector3>>();
            foreach (Vector3 p in bases)
            {
                var cell = new Vector2Int(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.z));
                if (!grid.TryGetValue(cell, out var list)) grid[cell] = list = new List<Vector3>();
                list.Add(p);
            }

            var random = new Random(77213);
            var quads = new List<LitterQuad>();
            int anchors = 0, filled = 0;

            // Кромки тропы: шаг вдоль Z, якорь — самый передний стебель в полосе 0,5 м.
            foreach (int side in new[] { -1, 1 })
            for (float z = 8.3f; z < 165f; z += Range(random, TrailZone.Step * 0.8f, TrailZone.Step * 1.2f))
            {
                Vector3 anchor;
                if (FrontBase(grid, side, z, out anchor)) anchors++;
                else
                {
                    anchor = new Vector3(CenterX + side * (HalfWidth + Range(random, 0.25f, 0.6f)), 0f, z);
                    filled++;
                }
                Scatter(anchor, new Vector3(-side, 0f, 0f), TrailZone, 0);
            }

            // Редкие мелкие пятна в центре тропы.
            for (float z = 10f; z < 163f; z += Range(random, 4.5f, 8f))
            {
                var center = new Vector3(CenterX + Range(random, -0.9f, 0.9f), 0f, z);
                Add(center, Range(random, 1.2f, 1.5f), 0);
            }

            // Кольца поляны и арены: по углу, якорь — ближайший к центру стебель в секторе.
            Ring(ClearingCenter, 8f, 26f, -25f, 205f, ClearingZone, Clearing.Radius, 1);
            float ringRadius = c.Greybox.Find("Walls/BambooRing").Cast<Transform>()
                .Average(t => Vector2.Distance(new Vector2(t.position.x, t.position.z), new Vector2(ArenaCenter.x, ArenaCenter.z)));
            Ring(ArenaCenter, 24f, 34f, 0f, 360f, ArenaZone, ringRadius + 0.5f, 2);

            // Батчи по 18 м вдоль Z, по слоту материала на каждый тип.
            var materials = new[] { dried, flowers };
            EnsureFolder($"{Folder}/{LitterRoot}");
            Transform root = Node(c.Polish, LitterRoot, Vector3.zero);
            var keep = new HashSet<string>(StringComparer.Ordinal);
            var meshes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in quads.GroupBy(q => Mathf.FloorToInt(q.Center.z / LitterGroup)).OrderBy(g => g.Key))
            {
                string name = $"{LitterRoot}_{group.Key:00}";
                var origin = new Vector3(CenterX, 0f, group.Key * LitterGroup + LitterGroup * 0.5f);
                int[] slots = group.Select(q => q.Slot).Distinct().OrderBy(s => s).ToArray();
                var geometry = new Geometry(origin, slots.Length);
                foreach (var q in group) LitterGeometry(c, geometry, Array.IndexOf(slots, q.Slot), q);
                var mesh = geometry.MakeMesh();
                mesh.RecalculateTangents();
                Transform node = Node(root, name, origin);
                Render(node, SaveMesh($"{Folder}/{LitterRoot}/{name}.asset", mesh, meshes),
                    slots.Select(s => materials[s]).ToArray(), ShadowCastingMode.Off);
                keep.Add(name);
            }
            int stale = 0;
            for (int i = root.childCount - 1; i >= 0; i--)
                if (!keep.Contains(root.GetChild(i).name)) { Object.DestroyImmediate(root.GetChild(i).gameObject); stale++; }
            stale += PruneMeshes($"{Folder}/{LitterRoot}", LitterRoot + "_", meshes);

            int driedCount = quads.Count(q => q.Slot == 0), flowerCount = quads.Count(q => q.Slot == 1);
            c.Report.Add($"Bamboo litter: {bases.Count} stem bases ({sources}); trail anchors {anchors} + {filled} edge fill; " +
                         $"{driedCount} dried + {flowerCount} flower quads in {keep.Count} batches; stale removed {stale}.");

            void Ring(Vector3 center, float minR, float maxR, float fromDeg, float toDeg, LitterZone zone, float fallbackR, int kind)
            {
                var flat = new Vector2(center.x, center.z);
                int bins = Mathf.CeilToInt((toDeg - fromDeg) / zone.Step * fallbackR * Mathf.Deg2Rad);
                float binDeg = (toDeg - fromDeg) / bins;
                var best = new Vector3?[bins];
                foreach (Vector3 p in bases)
                {
                    Vector2 d = new Vector2(p.x, p.z) - flat;
                    float r = d.magnitude;
                    if (r < minR || r > maxR) continue;
                    float a = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;
                    a = Mathf.Repeat(a - fromDeg, 360f);
                    int bin = Mathf.FloorToInt(a / binDeg);
                    if (bin < 0 || bin >= bins) continue;
                    if (best[bin] == null || r < Vector2.Distance(new Vector2(best[bin].Value.x, best[bin].Value.z), flat)) best[bin] = p;
                }
                for (int b = 0; b < bins; b++)
                {
                    float a = (fromDeg + (b + 0.5f) * binDeg) * Mathf.Deg2Rad;
                    Vector3 anchor = best[b] ?? center + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * fallbackR;
                    if (best[b] != null) anchors++; else filled++;
                    // Устье тропы обрабатывают кромки тропы.
                    if (Mathf.Abs(anchor.x - CenterX) < HalfWidth + 3f && anchor.z > 8f && anchor.z < 170f) continue;
                    if (!InsideBackdrop(anchor, -2f)) continue;
                    Vector3 open = center - anchor;
                    open.y = 0f;
                    Scatter(anchor, open.normalized, zone, kind);
                }
            }

            void Scatter(Vector3 anchor, Vector3 open, LitterZone zone, int kind)
            {
                Vector3 along = Vector3.Cross(Vector3.up, open);
                for (int slot = 0; slot < 2; slot++)
                {
                    if (random.NextDouble() >= (slot == 0 ? zone.Dried : zone.Flowers)) continue;
                    float size = Mathf.Lerp(1.2f, 4.5f, Mathf.Pow((float)random.NextDouble(), 1.3f));
                    Vector3 center = anchor + open * Range(random, -0.8f, 2.5f) + along * Range(random, -0.6f, 0.6f);
                    if (kind == 0)
                    {
                        // Квад не заходит в чистую полосу: мягкий край декали ≈ 0,4 размера от центра.
                        float dx = Mathf.Abs(center.x - CenterX);
                        float allowed = (dx - TrailClear) / 0.4f;
                        if (allowed < 1.2f)
                        {
                            center.x = CenterX + Mathf.Sign(center.x - CenterX) * (TrailClear + 0.48f);
                            allowed = 1.2f;
                        }
                        size = Mathf.Min(size, allowed);
                    }
                    else if (kind == 2)
                    {
                        // Внутри арены только песок: подстилка под травой, к песку — лишь краем.
                        Vector3 d = center - ArenaCenter;
                        d.y = 0f;
                        float min = SandEdge + 0.35f * size;
                        if (d.magnitude < min) center = ArenaCenter + d.normalized * min;
                    }
                    Add(center, size, slot);
                }
            }

            void Add(Vector3 center, float size, int slot)
            {
                var q = new LitterQuad
                {
                    Center = center, Size = size, Aspect = Range(random, 0.8f, 1.25f), Yaw = Range(random, 0f, 360f),
                    Lift = Range(random, 0.012f, 0.02f), Slot = slot
                };
                // Склон насыпи — не земля террейна: туда подстилку не кладём.
                foreach (Vector3 corner in Corners(q))
                    if (MoundY(corner.x, corner.z) > 0.005f) return;
                quads.Add(q);
            }
        }

        static IEnumerable<Vector3> Corners(LitterQuad q)
        {
            Quaternion yaw = Quaternion.Euler(0f, q.Yaw, 0f);
            float hx = q.Size * q.Aspect * 0.5f, hz = q.Size * 0.5f;
            yield return q.Center + yaw * new Vector3(-hx, 0f, -hz);
            yield return q.Center + yaw * new Vector3(hx, 0f, -hz);
            yield return q.Center + yaw * new Vector3(hx, 0f, hz);
            yield return q.Center + yaw * new Vector3(-hx, 0f, hz);
        }

        // Квад 2×2 ячейки: каждая вершина на своей высоте террейна + подъём квада (без висения на перепадах).
        static void LitterGeometry(Context c, Geometry geometry, int slot, LitterQuad q)
        {
            Vector3[] k = Corners(q).ToArray();
            var index = new int[9];
            for (int iz = 0; iz < 3; iz++)
            for (int ix = 0; ix < 3; ix++)
            {
                float u = ix * 0.5f, v = iz * 0.5f;
                Vector3 p = Vector3.Lerp(Vector3.Lerp(k[0], k[1], u), Vector3.Lerp(k[3], k[2], u), v);
                p.y = Ground(c.Terrain, p) + q.Lift + TrailLift(p);
                index[iz * 3 + ix] = geometry.Vertex(p, Vector3.up, new Vector2(u, v));
            }
            for (int iz = 0; iz < 2; iz++)
            for (int ix = 0; ix < 2; ix++)
            {
                int a = index[iz * 3 + ix], b = index[iz * 3 + ix + 1], d = index[(iz + 1) * 3 + ix], e = index[(iz + 1) * 3 + ix + 1];
                geometry.Triangle(slot, a, d, e);
                geometry.Triangle(slot, a, e, b);
            }
        }

        // Самый передний (ближний к тропе) стебель стороны side в полосе z ± 0,5 м, не глубже 2,6 м за кромкой.
        static bool FrontBase(Dictionary<Vector2Int, List<Vector3>> grid, int side, float z, out Vector3 best)
        {
            best = default;
            float bestDepth = float.MaxValue;
            int x0 = Mathf.FloorToInt(CenterX + side * HalfWidth - 1f), x1 = Mathf.FloorToInt(CenterX + side * (HalfWidth + 2.6f));
            for (int x = Mathf.Min(x0, x1); x <= Mathf.Max(x0, x1); x++)
            for (int iz = Mathf.FloorToInt(z - 0.5f); iz <= Mathf.FloorToInt(z + 0.5f); iz++)
            {
                if (!grid.TryGetValue(new Vector2Int(x, iz), out var list)) continue;
                foreach (Vector3 p in list)
                {
                    if (Mathf.Abs(p.z - z) > 0.5f) continue;
                    float depth = side * (p.x - CenterX) - HalfWidth;
                    if (depth < -0.3f || depth > 2.6f || depth >= bestDepth) continue;
                    bestDepth = depth;
                    best = p;
                }
            }
            return bestDepth < float.MaxValue;
        }

        // Основания стеблей из запечённой геометрии (подсетка стеблей): вершины ниже 1,2 м над террейном,
        // прорежены до 0,4 м. Выключенные объекты не учитываются.
        static List<Vector3> BambooBases(Context c, out string summary)
        {
            var points = new List<Vector3>();
            var cells = new Dictionary<Vector2Int, List<Vector3>>();
            var counts = new List<string>();

            void Add(MeshFilter filter, string label)
            {
                if (filter == null || !filter.gameObject.activeInHierarchy || filter.sharedMesh == null) return;
                Mesh mesh = filter.sharedMesh;
                Vector3[] vertices = mesh.vertices;
                Matrix4x4 matrix = filter.transform.localToWorldMatrix;
                var seen = new bool[vertices.Length];
                int before = points.Count;
                foreach (int i in mesh.GetTriangles(0))
                {
                    if (seen[i]) continue;
                    seen[i] = true;
                    Vector3 p = matrix.MultiplyPoint3x4(vertices[i]);
                    float h = p.y - Ground(c.Terrain, p);
                    if (h > BaseHeight || h < -0.6f) continue;
                    p.y = 0f;
                    var cell = new Vector2Int(Mathf.FloorToInt(p.x / BaseSpacing), Mathf.FloorToInt(p.z / BaseSpacing));
                    bool near = false;
                    for (int dx = -1; dx <= 1 && !near; dx++)
                    for (int dz = -1; dz <= 1 && !near; dz++)
                        if (cells.TryGetValue(cell + new Vector2Int(dx, dz), out var list))
                            near = list.Any(q => (q - p).sqrMagnitude < BaseSpacing * BaseSpacing);
                    if (near) continue;
                    if (!cells.TryGetValue(cell, out var own)) cells[cell] = own = new List<Vector3>();
                    own.Add(p);
                    points.Add(p);
                }
                if (points.Count > before) counts.Add($"{label} {points.Count - before}");
            }

            int chunks = 0;
            foreach (Transform chunk in c.Forest)
            {
                if (!chunk.name.StartsWith("ForestBake_Chunk_", StringComparison.Ordinal) || !chunk.gameObject.activeInHierarchy) continue;
                Transform lod = chunk.Find(chunk.name + "_LOD0");
                int before = points.Count;
                Add(lod != null ? lod.GetComponent<MeshFilter>() : null, chunk.name);
                if (points.Count > before) chunks++;
            }
            counts.RemoveAll(s => s.StartsWith("ForestBake_Chunk_", StringComparison.Ordinal));
            counts.Insert(0, $"{chunks} chunks {points.Count}");
            foreach (var name in new[] { "ForestBake_Grove_Left", "ForestBake_Grove_Right" })
                Add(c.Forest.Find(name)?.GetComponent<MeshFilter>(), name);
            Add(c.Clearing.Find("Entrance_ClearingCulm")?.GetComponent<MeshFilter>(), "Entrance_ClearingCulm");
            Add(c.Polish.Find("EntranceUnderstory")?.GetComponent<MeshFilter>(), "EntranceUnderstory");
            for (int i = 0; i < 3; i++) Add(c.Polish.Find($"Canopy_{i}")?.GetComponent<MeshFilter>(), $"Canopy_{i}");
            summary = string.Join(", ", counts);
            return points;
        }

        // ------------------------------------------------------------------ 10. tall grass

        const float GrassHeight = 2f;

        // Каждая карточка растёт от своего корня: высота ×2, ширина ×√2, наклон прежний — та же трава, только выше.
        // Источник — меш до этого шага (тропа — результат ShiftTrailGrass, остальное — исходный DenseGrass),
        // поэтому повторный запуск ничего не накапливает.
        static void TallGrass(Context c)
        {
            float widen = Mathf.Sqrt(GrassHeight);
            int chunks = 0, cards = 0;
            foreach (Transform chunk in c.Grass)
            {
                if (!chunk.name.StartsWith("DenseGrass_Chunk_", StringComparison.Ordinal)) continue;
                bool left = chunk.name.StartsWith("DenseGrass_Chunk_Left_", StringComparison.Ordinal);
                bool right = chunk.name.StartsWith("DenseGrass_Chunk_Right_", StringComparison.Ordinal);
                foreach (var filter in chunk.GetComponentsInChildren<MeshFilter>(true))
                {
                    string sourcePath = left || right
                        ? $"{Folder}/DenseGrass/{filter.name}.asset"
                        : $"{Generated}/DenseGrass/{filter.name}.asset";
                    Mesh source = AssetDatabase.LoadAssetAtPath<Mesh>(sourcePath)
                                  ?? throw new InvalidOperationException($"Source grass mesh {sourcePath} is missing.");
                    Vector3[] vertices = source.vertices;
                    if (vertices.Length % 4 != 0) throw new InvalidOperationException($"{sourcePath} is not made of grass cards.");

                    Transform t = filter.transform;
                    for (int q = 0; q < vertices.Length; q += 4)
                    {
                        // Порядок вершин карточки из Geometry.Quad: низ-лево, низ-право, верх-право, верх-лево.
                        Vector3 bottomLeft = t.TransformPoint(vertices[q]), bottomRight = t.TransformPoint(vertices[q + 1]);
                        Vector3 topRight = t.TransformPoint(vertices[q + 2]), topLeft = t.TransformPoint(vertices[q + 3]);
                        Vector3 root = (bottomLeft + bottomRight) * 0.5f;
                        Vector3 tip = root + ((topLeft + topRight) * 0.5f - root) * GrassHeight;
                        Vector3 bottomHalf = (bottomRight - bottomLeft) * 0.5f * widen;
                        Vector3 topHalf = (topRight - topLeft) * 0.5f * widen;
                        Vector3[] card = { root - bottomHalf, root + bottomHalf, tip + topHalf, tip - topHalf };
                        for (int i = 0; i < 4; i++)
                        {
                            Vector3 world = card[i];
                            if (left) world.x = Mathf.Min(world.x, CenterX - HalfWidth);
                            if (right) world.x = Mathf.Max(world.x, CenterX + HalfWidth);
                            vertices[q + i] = t.InverseTransformPoint(world);
                        }
                        cards++;
                    }

                    var mesh = Object.Instantiate(source);
                    mesh.vertices = vertices;
                    mesh.RecalculateBounds();
                    filter.sharedMesh = SaveOwnMesh($"{Folder}/TallGrass/{filter.name}.asset", mesh);
                }
                chunks++;
            }
            c.Report.Add($"Tall grass: {chunks} chunks, {cards} cards ×{GrassHeight:0.#} height / ×{widen:0.##} width around their roots (lean kept).");
        }

        // ------------------------------------------------------------------ 11. forest shadows + decal quality

        // Что было. Тень рощи отбрасывал только прокси `_Shadow`, и только в LOD0 (≈24 м от камеры): в LOD1/LOD2 тени нет совсем,
        // а тени более далёких чанков в зону у камеры не попадали (при солнце под 32° они ложатся на 20-25 м) — полосы обрывались.
        // Дальность задавал локальный volume тропы: 35 м, один каскад, границы 0 (резкий обрыв), при входе на тропу число
        // каскадов менялось скачком. Разрешение Sun — 512, потолок качества Performant — 1024.
        // Что стало. У каждого чанка один прокси (стебли без листьев из LOD1, 6 граней) и он стоит во всех трёх LOD: до отсечения
        // чанка (LOD2 — сотни метров) тень не пропадает и не меняет форму. Отдельный дальний прокси из 4 граней и 2 колец
        // ломал изгиб стебля на ≈7 см, и тонкие полосы тени смещались при смене LOD. Все прокси вместе — ≈120 тыс. треугольников.
        // Настройки теней — в глобальном PP_Autumn_Gameplay_Warm: 120 м, 4 каскада, мягкие границы, затухание у дальнего края.
        const float ShadowDistance = 120f;
        const int SunShadowResolution = 2048;
        const string PostPath = Generated + "/Post/PP_Autumn_Gameplay_Warm.asset";
        const string TrailAtmospherePath = ForestFolder + "/ForestBake_TrailAtmosphere.asset";

        // Густота и толщина теневых стеблей. Все стебли — почти сплошная тень (при солнце под 32° плотная стена даёт полную
        // тень и тонкие щели света; доля 67 % тропу почти не освещала), поэтому берётся пятая часть стеблей, утолщённых в 1,5
        // раза: полосы света остаются широкими, как раньше у камеры, но теперь идут по всей тропе. Подбор по доле света на
        // полу тропы в ближней/средней/дальней полосе кадра с камеры на z=10: было 34/56/81 % (дальше тени нет), стало ≈39/34/40 %.
        // Поля internal static (не const), чтобы подбирать значения в редакторе без перекомпиляции.
        internal static float ShadowStemKeep = 0.2f;
        internal static float ShadowStemWidth = 1.5f;

        static void ForestShadows(Context c)
        {
            int chunks = ShadowProxies(c, out long tris, out int kept, out int total);
            ShadowSettings(c);
            PropLods(c);
            c.Report.Add($"Forest shadows: one proxy per chunk in all 3 LODs for {chunks} chunks; {kept}/{total} stems ({ShadowStemKeep:P0}) ×{ShadowStemWidth:0.#} wide, {tris:N0} tris.");
        }

        // Пропсы Tripo (брёвна, камни, обломки, пучки соломы): LOD0 держался всего 7-14 м, а отсечение шло на 35-70 м
        // (пучки соломы на кромке арены — на 20 м), при этом контактные пятна под ними (`TripoProp_ContactPatches`, один
        // меш без LOD) оставались висеть сами по себе. Пороги подняты: детальность дольше, отсечение — за пределами тропы.
        // Пороги абсолютные, повторный запуск ничего не накапливает.
        static readonly float[] SolidPropLods = { 0.40f, 0.16f, 0.04f };
        static readonly float[] StrawPropLods = { 0.22f, 0.12f, 0.03f };

        static void PropLods(Context c)
        {
            Transform root = c.Find(c.Props, "TripoProp_Root");
            int groups = 0;
            foreach (Transform batch in root)
            {
                if (!batch.name.StartsWith("TripoProp_Batch_", StringComparison.Ordinal)) continue;
                var group = batch.GetComponent<LODGroup>();
                if (group == null) continue;
                float[] heights = batch.name.Contains("_Straw_") ? StrawPropLods : SolidPropLods;
                var lods = group.GetLODs();
                if (lods.Length != heights.Length) continue;
                for (int i = 0; i < lods.Length; i++) lods[i].screenRelativeTransitionHeight = heights[i];
                group.SetLODs(lods);
                groups++;
            }
            c.Report.Add($"Tripo prop LODs: {groups} batches, solid {string.Join("/", SolidPropLods)}, straw {string.Join("/", StrawPropLods)} " +
                         "(was 0.71/0.28/0.135 and 0.35/0.22/0.09).");
        }

        // Сетка стебля в мешах чанка: подряд идущие вершины, кольцо за кольцом (sides + 1 вершин в кольце, последняя — шов).
        readonly struct StemGrid
        {
            internal readonly int Vertices, Indices, Ring;
            internal StemGrid(int vertices, int indices, int ring) { Vertices = vertices; Indices = indices; Ring = ring; }
        }

        static readonly StemGrid NearGrid = new StemGrid(42, 180, 7); // LOD1: 6 граней × 5 колец

        const string ShadowCasterSuffix = "_ShadowCaster";

        static int ShadowProxies(Context c, out long tris, out int keptStems, out int allStems)
        {
            EnsureFolder($"{Folder}/Shadow");
            tris = 0;
            keptStems = allStems = 0;
            int chunks = 0;
            var keep = new HashSet<string>(StringComparer.Ordinal);
            foreach (Transform chunk in c.Forest)
            {
                if (!chunk.name.StartsWith("ForestBake_Chunk_", StringComparison.Ordinal)) continue;
                var group = chunk.GetComponent<LODGroup>();
                Transform[] lod = { chunk.Find(chunk.name + "_LOD0"), chunk.Find(chunk.name + "_LOD1"), chunk.Find(chunk.name + "_LOD2") };
                if (group == null || lod.Any(t => t == null)) continue;
                var renderers = lod.Select(t => t.GetComponent<MeshRenderer>()).ToArray();

                // Прежние прокси (LOD0-прокси сборщика, ближний/дальний первой версии шага) заменяются одним общим.
                foreach (string stale in new[] { "_Shadow", "_ShadowNear", "_ShadowFar" })
                {
                    Transform old = chunk.Find(chunk.name + stale);
                    if (old != null) Object.DestroyImmediate(old.gameObject);
                }

                string name = chunk.name + ShadowCasterSuffix;
                string path = $"{Folder}/Shadow/{name}.asset";
                keep.Add(path);
                Mesh mesh = SaveOwnMesh(path, StemProxy(lod[1].GetComponent<MeshFilter>().sharedMesh, NearGrid, ShadowStemWidth, out int kept, out int total));
                var proxy = Render(Node(chunk, name, lod[1].position), mesh, new[] { renderers[1].sharedMaterials[0] }, ShadowCastingMode.ShadowsOnly);
                proxy.receiveShadows = false;
                tris += mesh.triangles.Length / 3;
                keptStems += kept;
                allStems += total;

                var lods = group.GetLODs();
                for (int i = 0; i < lods.Length && i < renderers.Length; i++)
                    lods[i].renderers = new Renderer[] { renderers[i], proxy };
                group.SetLODs(lods);
                group.RecalculateBounds();
                chunks++;
            }

            foreach (string guid in AssetDatabase.FindAssets("t:Mesh", new[] { $"{Folder}/Shadow" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!keep.Contains(path)) AssetDatabase.DeleteAsset(path);
            }
            return chunks;
        }

        // Стебли LOD-меша без листьев (подсетка 0; подсетка 1 — карточки листьев): отбор доли ShadowStemKeep по положению
        // основания и расширение стебля вокруг его оси.
        // Меш нестандартной формы берётся как есть.
        static Mesh StemProxy(Mesh source, StemGrid grid, float width, out int kept, out int total)
        {
            int[] triangles = source.GetTriangles(0);
            Vector3[] vertices = source.vertices, normals = source.normals;
            Vector2[] uv = source.uv;
            var used = new bool[vertices.Length];
            foreach (int v in triangles) used[v] = true;
            var ascending = new List<int>();
            for (int i = 0; i < used.Length; i++)
                if (used[i]) ascending.Add(i);

            total = ascending.Count / grid.Vertices;
            bool regular = ascending.Count == total * grid.Vertices && triangles.Length == total * grid.Indices;
            var map = new int[vertices.Length];
            var positions = new List<Vector3>();
            var outNormals = new List<Vector3>();
            var outUv = new List<Vector2>();
            var indices = new List<int>();
            kept = 0;

            if (!regular)
            {
                for (int i = 0; i < ascending.Count; i++)
                {
                    int v = ascending[i];
                    map[v] = i;
                    positions.Add(vertices[v]);
                    outNormals.Add(normals[v]);
                    outUv.Add(uv[v]);
                }
                foreach (int v in triangles) indices.Add(map[v]);
                kept = total;
            }
            else
            {
                int rings = grid.Vertices / grid.Ring;
                for (int s = 0; s < total; s++)
                {
                    int first = s * grid.Vertices;
                    Vector2 root = RingCenter(vertices, ascending, first, grid.Ring);
                    if (StemHash(root) >= ShadowStemKeep) continue;
                    kept++;
                    for (int r = 0; r < rings; r++)
                    {
                        int ring = first + r * grid.Ring;
                        Vector3 center = Vector3.zero;
                        for (int k = 0; k < grid.Ring - 1; k++) center += vertices[ascending[ring + k]];
                        center /= grid.Ring - 1;
                        for (int k = 0; k < grid.Ring; k++)
                        {
                            int v = ascending[ring + k];
                            map[v] = positions.Count;
                            positions.Add(center + (vertices[v] - center) * width);
                            outNormals.Add(normals[v]);
                            outUv.Add(uv[v]);
                        }
                    }
                    for (int j = 0; j < grid.Indices; j++) indices.Add(map[triangles[s * grid.Indices + j]]);
                }
            }

            var mesh = new Mesh { indexFormat = positions.Count > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(positions);
            mesh.SetNormals(outNormals);
            mesh.SetUVs(0, outUv);
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        // Центр нижнего кольца стебля (без вершины шва) — точка растения, одна и та же в LOD1 и LOD2.
        static Vector2 RingCenter(Vector3[] vertices, List<int> remap, int start, int ring)
        {
            Vector2 sum = Vector2.zero;
            for (int k = 0; k < ring - 1; k++)
            {
                Vector3 v = vertices[remap[start + k]];
                sum += new Vector2(v.x, v.z);
            }
            return sum / (ring - 1);
        }

        // Число 0..1 по положению основания, округлённому до сантиметра: одинаково для одного стебля в разных LOD.
        static float StemHash(Vector2 p)
        {
            uint h = (uint)(Mathf.RoundToInt(p.x * 100f) * 73856093) ^ (uint)(Mathf.RoundToInt(p.y * 100f) * 19349663);
            h *= 2654435761u;
            h ^= h >> 15;
            h *= 2246822519u;
            return (h >> 8) / 16777216f;
        }

        static void ShadowSettings(Context c)
        {
            var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(PostPath) ?? throw new InvalidOperationException($"Missing {PostPath}.");
            if (!profile.TryGet(out HDShadowSettings shadows))
            {
                shadows = profile.Add<HDShadowSettings>(false);
                AssetDatabase.AddObjectToAsset(shadows, profile);
            }
            shadows.maxShadowDistance.Override(ShadowDistance);
            shadows.cascadeShadowSplitCount.Override(4);
            shadows.cascadeShadowSplit0.Override(0.04f);
            shadows.cascadeShadowSplit1.Override(0.12f);
            shadows.cascadeShadowSplit2.Override(0.30f);
            // Граница — доля каскада: у первых трёх мягкий переход между каскадами, у последнего — затухание у 120 м.
            shadows.cascadeShadowBorder0.Override(0.2f);
            shadows.cascadeShadowBorder1.Override(0.2f);
            shadows.cascadeShadowBorder2.Override(0.2f);
            shadows.cascadeShadowBorder3.Override(0.5f);
            EditorUtility.SetDirty(shadows);
            EditorUtility.SetDirty(profile);

            // Локальный volume тропы больше не переопределяет тени: граница volume меняла число каскадов скачком.
            string local = "none";
            var trail = AssetDatabase.LoadAssetAtPath<VolumeProfile>(TrailAtmospherePath);
            if (trail != null && trail.TryGet(out HDShadowSettings stale))
            {
                trail.components.Remove(stale);
                Object.DestroyImmediate(stale, true);
                EditorUtility.SetDirty(trail);
                local = "removed 35 m / 1 cascade override";
            }

            foreach (var light in Object.FindObjectsByType<Light>(FindObjectsInactive.Include))
            {
                if (light.name != "Sun" || !light.TryGetComponent(out HDAdditionalLightData data)) continue;
                data.SetShadowResolutionOverride(true);
                data.SetShadowResolution(SunShadowResolution);
                EditorUtility.SetDirty(data);
            }

            // Потолок разрешения теней у уровней качества: Performant ограничивал Sun 1024, High Fidelity и Balanced — нет.
            var raised = new List<string>();
            foreach (string guid in AssetDatabase.FindAssets("t:HDRenderPipelineAsset"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var asset = AssetDatabase.LoadAssetAtPath<HDRenderPipelineAsset>(path);
                var so = new SerializedObject(asset);
                var cap = so.FindProperty("m_RenderPipelineSettings.hdShadowInitParams.maxDirectionalShadowMapResolution");
                if (cap == null || cap.intValue >= SunShadowResolution) continue;
                raised.Add($"{Path.GetFileNameWithoutExtension(path)} {cap.intValue}→{SunShadowResolution}");
                cap.intValue = SunShadowResolution;
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(asset);
            }

            c.Report.Add($"Shadow settings (PP_Autumn_Gameplay_Warm): {ShadowDistance} m, 4 cascades 4/12/30 %, borders .2/.2/.2/.5; " +
                         $"trail volume override {local}; Sun {SunShadowResolution} px; HDRP shadow cap raised: " +
                         (raised.Count > 0 ? string.Join(", ", raised) : "none needed") + ".");
        }

        // Текстуры декалей: материал отсекает по альфе (≈0,27), а мипы без сохранения покрытия «худеют» с расстоянием —
        // декали редеют и пропадают; анизотропия 1 и билинейная фильтрация смазывают их под скользящим углом и дают
        // видимые границы мипов на земле. Покрытие альфы сохраняется под порог материала, фильтр трилинейный, анизотропия 16.
        static void DecalQuality(Context c)
        {
            string[][] sets =
            {
                new[] { "M_Autumn_Decal_DriedBamboo", "T_DriedBamboo_Decals_Soft", "T_DriedBamboo_Decals_Soft2" },
                new[] { "M_Autumn_Decal_BambooFlowers", "T_BambooFlowers_Decals_Soft", "T_BambooFlowers_Decals_Soft2" }
            };
            int changed = 0;
            foreach (var set in sets)
            {
                var material = AssetDatabase.LoadAssetAtPath<Material>($"{Location}/Materials/{set[0]}.mat");
                if (material == null) continue;
                float cutoff = material.GetFloat("_AlphaCutoff");
                foreach (string name in set.Skip(1))
                {
                    var importer = AssetImporter.GetAtPath($"{Location}/Textures/{name}.png") as TextureImporter;
                    if (importer == null) continue;
                    if (importer.mipmapEnabled && importer.mipMapsPreserveCoverage && Mathf.Approximately(importer.alphaTestReferenceValue, cutoff) &&
                        importer.anisoLevel == 16 && importer.filterMode == FilterMode.Trilinear) continue;
                    importer.mipmapEnabled = true;
                    importer.mipMapsPreserveCoverage = true;
                    importer.alphaTestReferenceValue = cutoff;
                    importer.anisoLevel = 16;
                    importer.filterMode = FilterMode.Trilinear;
                    importer.SaveAndReimport();
                    changed++;
                }
            }
            c.Report.Add($"Decal textures: alpha coverage preserved at the material cutoff, trilinear, aniso 16 ({changed} reimported).");
        }

        // Поверхность тропы (ForestBake_TrailSurface) — рельеф до 1,7 см в полосе ±1,4 м от оси; декали ниже неё
        // оказывались под землёй. В полосе тропы декали приподнимаются плавно.
        const float TrailSurfaceLift = 0.018f;

        static float TrailLift(Vector3 p) =>
            p.z > 8f && p.z < 165f ? TrailSurfaceLift * (1f - Fade(1.15f, 1.55f, Mathf.Abs(p.x - CenterX))) : 0f;

        // ------------------------------------------------------------------ 7. arena grass streaming

        static void GrassStreaming(Context c)
        {
            // LODGroup.size травы был 0.9 м вместо ~9 м: чанки отсекались уже на ~30 м, со входа дальнее кольцо пропадало.
            int grass = 0;
            foreach (Transform chunk in c.Grass)
            {
                var group = chunk.GetComponent<LODGroup>();
                if (group == null) continue;
                group.RecalculateBounds();
                var lods = group.GetLODs();
                if (lods.Length == 3)
                {
                    lods[0].screenRelativeTransitionHeight = 0.50f;
                    lods[1].screenRelativeTransitionHeight = 0.20f;
                    lods[2].screenRelativeTransitionHeight = 0.012f;
                    group.SetLODs(lods);
                }
                grass++;
            }

            int arena = 0;
            foreach (Transform chunk in c.Forest)
            {
                if (!chunk.name.StartsWith("ForestBake_Chunk_Arena_", StringComparison.Ordinal)) continue;
                var group = chunk.GetComponent<LODGroup>();
                var lods = group.GetLODs();
                lods[lods.Length - 1].screenRelativeTransitionHeight = 0.05f;
                group.SetLODs(lods);
                arena++;
            }
            c.Report.Add($"Grass streaming: {grass} grass LODGroups recalculated (LOD0 <~16 m, LOD1 <~40 m, cull >~650 m); " +
                         $"{arena} arena bamboo chunks cull at 0.05 instead of 0.195.");
        }

        // ------------------------------------------------------------------ 8. palette

        static void Palette(Context c)
        {
            AutumnFixPalette.Apply(c.Scene, c.Report);
        }

        // ------------------------------------------------------------------ mesh helpers

        static Mesh SaveOwnMesh(string path, Mesh mesh)
        {
            EnsureFolder(Path.GetDirectoryName(path).Replace('\\', '/'));
            mesh.name = Path.GetFileNameWithoutExtension(path);
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (existing == null)
            {
                AssetDatabase.CreateAsset(mesh, path);
                return mesh;
            }
            EditorUtility.CopySerialized(mesh, existing);
            EditorUtility.SetDirty(existing);
            Object.DestroyImmediate(mesh);
            return existing;
        }

        // Исходный меш: если фильтр уже смотрит на результат fix pass, берём оригинал по известному пути.
        static Mesh Original(MeshFilter filter, string originalPath)
        {
            string current = AssetDatabase.GetAssetPath(filter.sharedMesh);
            if (!current.StartsWith(Folder, StringComparison.Ordinal)) return filter.sharedMesh;
            var original = AssetDatabase.LoadAssetAtPath<Mesh>(originalPath);
            if (original == null) throw new InvalidOperationException($"Original mesh {originalPath} is missing.");
            return original;
        }

        sealed class Parts
        {
            internal Mesh Mesh;
            internal Transform Transform;
            internal Vector3[] World;
            internal int[] Component;
            internal int Count;
            internal int[] Size;
            internal Vector3[] Foot, Centroid;
            internal int[][] Triangles;
            internal List<int>[] Members;

            internal Parts(Mesh mesh, Transform transform)
            {
                Mesh = mesh;
                Transform = transform;
                Vector3[] local = mesh.vertices;
                World = local.Select(transform.TransformPoint).ToArray();
                Triangles = Enumerable.Range(0, mesh.subMeshCount).Select(mesh.GetTriangles).ToArray();
                var parent = Enumerable.Range(0, local.Length).ToArray();
                int Find(int a)
                {
                    while (parent[a] != a) { parent[a] = parent[parent[a]]; a = parent[a]; }
                    return a;
                }
                foreach (int[] t in Triangles)
                for (int i = 0; i < t.Length; i += 3)
                {
                    int a = Find(t[i]), b = Find(t[i + 1]), d = Find(t[i + 2]);
                    parent[b] = a;
                    parent[Find(d)] = a;
                }
                var ids = new Dictionary<int, int>();
                Component = new int[local.Length];
                for (int i = 0; i < local.Length; i++)
                {
                    int r = Find(i);
                    if (!ids.TryGetValue(r, out int id)) { id = ids.Count; ids[r] = id; }
                    Component[i] = id;
                }
                Count = ids.Count;
                Size = new int[Count];
                Foot = Enumerable.Repeat(new Vector3(0f, float.MaxValue, 0f), Count).ToArray();
                Centroid = new Vector3[Count];
                Members = new List<int>[Count];
                for (int i = 0; i < Count; i++) Members[i] = new List<int>();
                for (int i = 0; i < local.Length; i++)
                {
                    int id = Component[i];
                    Members[id].Add(i);
                    Size[id]++;
                    Centroid[id] += World[i];
                    if (World[i].y < Foot[id].y) Foot[id] = World[i];
                }
                for (int i = 0; i < Count; i++) Centroid[i] /= Mathf.Max(1, Size[i]);
            }

            internal Mesh Without(bool[] remove)
            {
                var map = new int[World.Length];
                for (int i = 0; i < map.Length; i++) map[i] = -1;
                var keep = new List<int>();
                var subs = new List<int>[Triangles.Length];
                for (int s = 0; s < Triangles.Length; s++)
                {
                    subs[s] = new List<int>();
                    int[] t = Triangles[s];
                    for (int i = 0; i < t.Length; i += 3)
                    {
                        if (remove[Component[t[i]]]) continue;
                        for (int k = 0; k < 3; k++)
                        {
                            int v = t[i + k];
                            if (map[v] < 0) { map[v] = keep.Count; keep.Add(v); }
                            subs[s].Add(map[v]);
                        }
                    }
                }

                var mesh = new Mesh { indexFormat = keep.Count > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16 };
                T[] Pick<T>(T[] array) => array != null && array.Length == World.Length ? keep.Select(i => array[i]).ToArray() : null;
                mesh.vertices = Pick(Mesh.vertices);
                var normals = Pick(Mesh.normals); if (normals != null) mesh.normals = normals;
                var tangents = Pick(Mesh.tangents); if (tangents != null) mesh.tangents = tangents;
                var colors = Pick(Mesh.colors32); if (colors != null) mesh.colors32 = colors;
                var uv = Pick(Mesh.uv); if (uv != null) mesh.uv = uv;
                var uv2 = Pick(Mesh.uv2); if (uv2 != null) mesh.uv2 = uv2;
                mesh.subMeshCount = subs.Length;
                for (int s = 0; s < subs.Length; s++) mesh.SetTriangles(subs[s], s, false);
                mesh.RecalculateBounds();
                return mesh;
            }
        }

        // Удаляет стебли (связные трубки с основанием, где removeFoot) вместе с их листьями и шапками:
        // мелкие части приписываются ближайшему стеблю, чтобы не оставалось парящих листьев.
        static int CutPlants(Transform culmNode, string culmOriginal, int culmSub, Transform leafNode, string leafOriginal, int leafSub,
            Func<Vector3, bool> removeFoot)
        {
            var culmFilter = culmNode.GetComponent<MeshFilter>();
            var culms = new Parts(Original(culmFilter, $"{Generated}/{culmOriginal}"), culmNode);
            Parts leaves = null;
            MeshFilter leafFilter = null;
            if (leafNode != null)
            {
                leafFilter = leafNode.GetComponent<MeshFilter>();
                leaves = new Parts(Original(leafFilter, $"{Generated}/{leafOriginal}"), leafNode);
            }

            var inSub = new bool[culms.Count];
            foreach (int v in culms.Triangles[culmSub]) inSub[culms.Component[v]] = true;
            bool IsStem(int id) => inSub[id] && culms.Size[id] >= 20;

            var removeCulm = new bool[culms.Count];
            var grid = new Dictionary<Vector3Int, List<int>>();
            for (int i = 0; i < culms.World.Length; i += 2)
            {
                int id = culms.Component[i];
                if (!IsStem(id)) continue;
                var cell = Vector3Int.FloorToInt(culms.World[i]);
                if (!grid.TryGetValue(cell, out var list)) grid[cell] = list = new List<int>();
                list.Add(i);
            }
            int removed = 0;
            for (int id = 0; id < culms.Count; id++)
                if (IsStem(id) && removeFoot(culms.Foot[id])) { removeCulm[id] = true; removed++; }

            int Owner(Parts parts, int id)
            {
                int best = -1;
                float bestDistance = 2.5f;
                foreach (int v in parts.Members[id])
                {
                    Vector3 p = parts.World[v];
                    var cell = Vector3Int.FloorToInt(p);
                    for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        if (!grid.TryGetValue(cell + new Vector3Int(dx, dy, dz), out var list)) continue;
                        foreach (int i in list)
                        {
                            float d = (culms.World[i] - p).sqrMagnitude;
                            if (d < bestDistance * bestDistance) { bestDistance = Mathf.Sqrt(d); best = culms.Component[i]; }
                        }
                    }
                }
                return best;
            }

            for (int id = 0; id < culms.Count; id++)
            {
                if (IsStem(id)) continue;
                int owner = Owner(culms, id);
                removeCulm[id] = owner >= 0 ? removeCulm[owner] : removeFoot(culms.Centroid[id]);
                if (owner < 0 && removeCulm[id]) removed++;
            }
            culmFilter.sharedMesh = SaveOwnMesh($"{Folder}/{Path.GetFileName(culmOriginal)}", culms.Without(removeCulm));

            if (leaves != null)
            {
                var removeLeaf = new bool[leaves.Count];
                for (int id = 0; id < leaves.Count; id++)
                {
                    int owner = Owner(leaves, id);
                    removeLeaf[id] = owner >= 0 ? removeCulm[owner] : removeFoot(leaves.Centroid[id]);
                }
                leafFilter.sharedMesh = SaveOwnMesh($"{Folder}/{Path.GetFileName(leafOriginal)}", leaves.Without(removeLeaf));
            }
            return removed;
        }

        // Мелкие пучки (солома, папоротник, Tripo-пучки): удаляются целиком, если центр внутри заданной зоны.
        static int CutSmall(Transform node, string original, Func<Vector3, bool> remove, string subFolder = "")
        {
            var filter = node.GetComponent<MeshFilter>();
            var parts = new Parts(Original(filter, $"{Generated}/{original}"), node);
            var mask = new bool[parts.Count];
            int removed = 0;
            for (int id = 0; id < parts.Count; id++)
                if (remove(parts.Centroid[id])) { mask[id] = true; removed++; }
            var mesh = parts.Without(mask);
            filter.sharedMesh = SaveOwnMesh($"{Folder}/{subFolder}{Path.GetFileName(original)}", mesh);
            return removed;
        }
    }
}
