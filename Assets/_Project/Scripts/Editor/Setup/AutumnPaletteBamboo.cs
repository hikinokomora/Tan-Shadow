using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.SceneManagement;
using static ShadowTan.EditorTools.AutumnVegetationBake;

namespace ShadowTan.EditorTools
{
    // Палитра B «Бамбук, монолит и один красный глаз» (Palette_Autumn_Bamboo.html): тёплая палитра по референсу.
    // Вариант A (GDD-AU, AutumnFixPalette) не меняем: его возвращает шаг «8 Palette» из Fix Pass.
    // Все значения абсолютные (тинт считается от среднего карты), поэтому повторный запуск даёт тот же результат.
    static class AutumnPaletteBamboo
    {
        const string ScenePath = "Assets/_Project/Scenes/Seasons/Autumn/Autumn_Gameplay.unity";
        const string Folder = Generated + "/FixPass";
        const string Wind = "Assets/_Project/Art/Environment/Autumn/Wind";
        const string Materials = Location + "/Materials";
        const string Post = Generated + "/Post/PP_Autumn_Gameplay_Warm.asset";

        const string Sand = "#C89A63", Trail = "#C89A63", Haze = "#EFCF9C", Sun = "#FFE4B8", Stone = "#6B4A33";
        // Доля «глубины» тона в тенях и светах: «очень деликатно», HDRP множит каналы SMH на эти значения.
        const float ToneStrength = 0.15f;

        // Колонки атласа стеблей: 0–3 основная масса (тень → mid), 4–7 освещённые и контровой край #B07A4A.
        static readonly string[] CulmVariants = { "#5A3A26", "#4C301F", "#6A4530", "#342117", "#7E5133", "#6E4A2D", "#B07A4A", "#7E5133" };
        // Листва: масса темнее, свет #E0924A.
        static readonly string[] LeafVariants = { "#B85C28", "#A8512A", "#E0924A", "#C96A34" };

        [MenuItem("ShadowTan/Setup/Art/Autumn Fix Pass/Palette B (Bamboo reference)")]
        static void Run()
        {
            var scene = SceneManager.GetActiveScene();
            if (EditorApplication.isPlayingOrWillChangePlaymode || scene.path != ScenePath)
                throw new System.InvalidOperationException("Open Autumn_Gameplay in Edit Mode.");

            EnsureFolder(Folder);
            var report = new List<string>();
            Apply(scene, report);
            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene)) throw new IOException($"Could not save {scene.path}.");
            foreach (var line in report) Debug.Log(line);
        }

        static void Apply(Scene scene, List<string> report)
        {
            var notes = new List<string>();

            var culms = Load(Wind + "/BambooCulms_Wind.mat");
            var leaves = Load(Wind + "/BambooLeaves_Wind.mat");
            culms.SetTexture("_BaseColorMap", Recolor(Generated + "/Pass2/T_Autumn_CulmAtlas_Gold.png", "T_Autumn_CulmAtlas_PaletteB", CulmVariants));
            culms.SetColor("_BaseColor", Color.white);
            leaves.SetTexture("_BaseColorMap", Recolor(Generated + "/Pass2/T_Autumn_LeafAtlas_Gold.png", "T_Autumn_LeafAtlas_PaletteB", LeafVariants));
            leaves.SetColor("_BaseColor", Color.white);
            leaves.SetColor("_EmissiveColor", new Color(6f, 6f, 6f, 1f));
            Dirty(culms, leaves);

            // Легаси Bamboo_Giant_* (поляна и рощи у входа).
            AutumnFixPalette.Tint(Wind + "/M_Bamboo_Culm_Dark_Wind.mat", "#342117", notes);
            AutumnFixPalette.Tint(Wind + "/M_Bamboo_Culm_Light_Wind.mat", "#7E5133", notes);
            AutumnFixPalette.Tint(Wind + "/M_Bamboo_Leaf_Green_Wind.mat", "#B85C28", notes);
            AutumnFixPalette.Tint(Wind + "/M_Bamboo_Leaf_Yellow_Wind.mat", "#E0924A", notes);
            AutumnFixPalette.Tint(Wind + "/M_Bamboo_Leaf_Olive_Wind.mat", "#C06430", notes);
            AutumnFixPalette.Tint(Materials + "/ForestBake_Culm.mat", "#5A3A26", notes);
            AutumnFixPalette.Tint(Materials + "/ForestBake_Leaves.mat", "#B85C28", notes, emission: 0f);
            AutumnFixPalette.Tint(Generated + "/Tripo/M_Autumn_BambooLog.mat", "#5A3A26", notes);

            // Сухая трава: средний тон #8A5533, колосья на свету #B87A45, низ #5C3824.
            AutumnFixPalette.Tint(Wind + "/DryGrass_Wind.mat", "#8A5533", notes, emission: 1.2f);
            AutumnFixPalette.Tint(Wind + "/DenseGrass_Straw_Wind.mat", "#8A5533", notes, emission: 1.2f);
            foreach (string guid in AssetDatabase.FindAssets("DenseGrass_Straw_Wind t:Material"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (Path.GetFileNameWithoutExtension(path) == "DenseGrass_Straw_Wind") AutumnFixPalette.Tint(path, "#8A5533", notes, emission: 1.2f);
            }
            AutumnFixPalette.Tint(Wind + "/M_Autumn_WheatGrass_Wind.mat", "#8A5533", notes);
            AutumnFixPalette.Tint(Wind + "/M_Autumn_WheatGrass_Gold_Wind.mat", "#B87A45", notes);
            AutumnFixPalette.Tint(Wind + "/M_Autumn_WheatGrass_Pale_Wind.mat", "#A86E42", notes);
            AutumnFixPalette.Tint(Wind + "/M_Autumn_WheatGrass_Dry_Wind.mat", "#7A4A2C", notes);
            AutumnFixPalette.Tint(Wind + "/M_Autumn_WheatGrass_Brown_Wind.mat", "#5C3824", notes);
            AutumnFixPalette.Tint(Wind + "/M_Autumn_WheatGrass_Green_Wind.mat", "#7A5232", notes);

            // Подстилка: сухие листья — колосья, цветы — тёмная трава.
            AutumnFixPalette.Tint(Materials + "/M_Autumn_Decal_DriedBamboo.mat", "#B87A45", notes);
            AutumnFixPalette.Tint(Materials + "/M_Autumn_Decal_BambooFlowers.mat", "#5C3824", notes);

            // Земля: песок и тропа — средний тон #C89A63, поляна — трава.
            Layer("ArenaSand", Sand, notes);
            Layer("TroddenEarth", Trail, notes);
            Layer("WildGrassDetail", "#8A5533", notes);
            Layer("WildGrassMacro", "#6E4A2E", notes);
            AutumnFixPalette.Tint(Materials + "/ForestBake_TrailSurface.mat", Trail, notes, emission: 0f);
            AutumnFixPalette.Tint(Materials + "/Entrance_Sand.mat", Sand, notes);

            // Камни: тёплые, тёмнее песка. Гравий — «песок, тень».
            AutumnFixPalette.Tint(Generated + "/Tripo/M_Autumn_Boulder.mat", Stone, notes);
            AutumnFixPalette.Tint(Materials + "/EntranceFix_Gravel.mat", "#9C7348", notes);
            AutumnFixPalette.Tint(Materials + "/EntranceFix_Curb.mat", Stone, notes);
            AutumnFixPalette.Tint(Generated + "/ArenaPort/M_Arena_Pebble_warm.mat", Stone, notes);

            // Монолит — единственный большой холодный объект; кромка и блик — #566668.
            AutumnFixPalette.Tint(Materials + "/M_Autumn_Metal.mat", "#2E3A3C", notes);
            for (int i = 0; i < 4; i++) AutumnFixPalette.Tint($"{Generated}/ArenaPort/M_Autumn_ArtMonument_{i}.mat", "#2E3A3C", notes);
            AutumnFixPalette.Tint(Generated + "/VFX/M_Autumn_MonumentChips.mat", "#566668", notes);

            // Шерсть Байху — фарфор, не кремовый.
            AutumnFixPalette.Tint("Assets/_Game/Art/AutumnBlockout/Porcelain pelt.mat", "#D9D3C4", notes);

            foreach (var light in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Include))
            {
                if (light.name == "Sun") light.color = Gamma(Sun);
                if (light.name == "FillLight") light.color = Gamma(Haze);
                EditorUtility.SetDirty(light);
            }

            var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(Post);
            if (profile == null) throw new System.InvalidOperationException($"Missing {Post}.");
            if (profile.TryGet(out ColorAdjustments color))
            {
                color.colorFilter.Override(Color.white);
                color.hueShift.Override(0f);
                color.saturation.Override(0f);
                color.contrast.Override(5f);
                color.postExposure.Override(0f);
            }
            if (profile.TryGet(out WhiteBalance balance))
            {
                balance.temperature.Override(11f);
                balance.tint.Override(2f);
            }
            if (profile.TryGet(out ShadowsMidtonesHighlights smh))
            {
                smh.shadows.Override(Toned("#3A2418"));
                smh.midtones.Override(new Vector4(1f, 1f, 1f, 0f));
                smh.highlights.Override(Toned("#F2D5A1"));
            }
            if (profile.TryGet(out Fog fog))
            {
                var haze = Linear(Haze);
                fog.colorMode.Override(FogColorMode.ConstantColor);
                fog.color.Override(haze * 1.2f);
                fog.tint.Override(Color.white);
                fog.albedo.Override(haze);
                fog.meanFreePath.Override(190f);
            }
            foreach (var component in profile.components) EditorUtility.SetDirty(component);
            EditorUtility.SetDirty(profile);

            report.Add($"Palette B (Bamboo reference): culm {string.Join(" ", CulmVariants)}; leaf {string.Join(" ", LeafVariants)}; " +
                       $"sun {Sun}, fill {Haze}; WB +11 / tint +2, sat 0, contrast 5; SMH shadows {Toned("#3A2418")} highlights {Toned("#F2D5A1")}; " +
                       $"fog {Haze} ×1.2 mfp 190; exposure and sky unchanged.\n  " + string.Join("\n  ", notes));
        }

        // Тени и света: HEX, нормированный по яркому каналу, слабо подмешанный к белому (w = 0, не сдвиг).
        static Vector4 Toned(string hex)
        {
            Color c = Linear(hex);
            float max = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
            Color n = new Color(c.r / max, c.g / max, c.b / max, 1f);
            Color t = Color.Lerp(Color.white, n, ToneStrength);
            return new Vector4(t.r, t.g, t.b, 0f);
        }

        static Color Gamma(string hex)
        {
            ColorUtility.TryParseHtmlString(hex, out Color color);
            return color;
        }

        static Material Load(string path) =>
            AssetDatabase.LoadAssetAtPath<Material>(path) ?? throw new System.InvalidOperationException($"Missing {path}.");

        static void Dirty(params Material[] materials)
        {
            foreach (var m in materials) EditorUtility.SetDirty(m);
        }

        static void Layer(string name, string hex, List<string> notes)
        {
            var layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(Generated + "/ScenePolish/" + name + ".terrainlayer");
            if (layer == null) { notes.Add($"{name}: missing layer."); return; }
            Color mean = AutumnFixPalette.MeanLinear(layer.diffuseTexture);
            Color target = Linear(hex);
            layer.diffuseRemapMin = Vector4.zero;
            layer.diffuseRemapMax = new Vector4(target.r / mean.r, target.g / mean.g, target.b / mean.b, 1f);
            EditorUtility.SetDirty(layer);
            notes.Add($"Terrain {name}: {hex} → remap {(Vector3)(Vector4)layer.diffuseRemapMax:F2}");
        }

        // Перекрашивает колонки атласа в целевые цвета, сохраняя рисунок (яркость пикселя относительно среднего колонки).
        static Texture2D Recolor(string sourcePath, string name, string[] targets)
        {
            var source = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            source.LoadImage(File.ReadAllBytes(sourcePath));
            int width = source.width, height = source.height, columns = targets.Length, step = width / columns;
            var pixels = source.GetPixels();
            for (int c = 0; c < columns; c++)
            {
                double sum = 0; int count = 0;
                for (int y = 0; y < height; y++)
                for (int x = c * step; x < (c + 1) * step; x++)
                {
                    Color p = pixels[y * width + x];
                    if (p.a < 0.5f) continue;
                    sum += p.r * 0.2126 + p.g * 0.7152 + p.b * 0.0722;
                    count++;
                }
                float mean = count > 0 ? (float)(sum / count) : 1f;
                ColorUtility.TryParseHtmlString(targets[c], out Color target);
                for (int y = 0; y < height; y++)
                for (int x = c * step; x < (c + 1) * step; x++)
                {
                    int i = y * width + x;
                    Color p = pixels[i];
                    float ratio = Mathf.Clamp((p.r * 0.2126f + p.g * 0.7152f + p.b * 0.0722f) / Mathf.Max(0.001f, mean), 0f, 1.6f);
                    pixels[i] = new Color(Mathf.Clamp01(target.r * ratio), Mathf.Clamp01(target.g * ratio), Mathf.Clamp01(target.b * ratio), p.a);
                }
            }

            var output = new Texture2D(width, height, TextureFormat.RGBA32, false);
            output.SetPixels(pixels);
            output.Apply();
            string path = $"{Folder}/{name}.png";
            File.WriteAllBytes(path, output.EncodeToPNG());
            Object.DestroyImmediate(source);
            Object.DestroyImmediate(output);
            AssetDatabase.ImportAsset(path);

            var original = (TextureImporter)AssetImporter.GetAtPath(sourcePath);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureType = original.textureType;
            importer.sRGBTexture = original.sRGBTexture;
            importer.alphaIsTransparency = original.alphaIsTransparency;
            importer.alphaSource = original.alphaSource;
            importer.mipmapEnabled = original.mipmapEnabled;
            importer.mipMapsPreserveCoverage = original.mipMapsPreserveCoverage;
            importer.alphaTestReferenceValue = original.alphaTestReferenceValue;
            importer.wrapMode = original.wrapMode;
            importer.filterMode = original.filterMode;
            importer.anisoLevel = original.anisoLevel;
            importer.maxTextureSize = original.maxTextureSize;
            importer.textureCompression = original.textureCompression;
            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }
    }
}
