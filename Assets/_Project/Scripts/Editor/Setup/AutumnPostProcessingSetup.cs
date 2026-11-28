using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using static ShadowTan.EditorTools.AutumnVegetationBake;

namespace ShadowTan.EditorTools
{
    // Осенний пост-процессинг по PostProcessing_Autumn.html (§07 профили, §08 настройки HDRP).
    // Alive — PP_Autumn_Gameplay_Warm, глобальный: нейтральная база (белый фильтр, WB 0, SMH (1,1,1,0)).
    // Stalking и Dead — оверлеи: переопределяют только перечисленные в документе параметры.
    public static class AutumnPostProcessingSetup
    {
        const string Generated = "Assets/_Project/Art/Environment/Autumn/Location/Generated";
        const string Folder = Generated + "/Post";
        const string NeutralPath = Folder + "/PP_Autumn_Gameplay_Neutral.asset";
        const string WarmPath = Folder + "/PP_Autumn_Gameplay_Warm.asset";
        const string AcesPath = Folder + "/PP_Autumn_Gameplay_ACES.asset";
        const string StalkingPath = Folder + "/PP_Autumn_Stalking.asset";
        const string DeadPath = Folder + "/PP_Autumn_Dead.asset";
        const string StalkingVolumeName = "PP_Autumn_Stalking";

        [MenuItem("ShadowTan/Setup/Art/Setup Autumn Post Processing")]
        public static void Apply()
        {
            EnsureFolder();
            RemoveTrailFogOverride();
            Build(NeutralPath, TonemappingMode.Neutral);
            var warm = Build(WarmPath, TonemappingMode.Neutral);
            Build(AcesPath, TonemappingMode.ACES);
            var stalking = BuildStalking(StalkingPath);
            BuildDead(DeadPath);

            var global = FindVolume("GlobalVolume");
            if (global != null) global.sharedProfile = warm;

            var tripo = FindVolume("TripoProp_Finish");
            if (tripo != null) tripo.weight = 0f;

            EnsureStalkingVolume(stalking);

            EditorSceneManager.MarkAllScenesDirty();
            EditorSceneManager.SaveOpenScenes();
            AssetDatabase.SaveAssets();
            Debug.Log("Autumn PP: Alive (PP_Autumn_Gameplay_Warm) global; PP_Autumn_Stalking local at weight 0; PP_Autumn_Dead built; TripoProp_Finish vignette disabled.");
        }

        [MenuItem("ShadowTan/Setup/Art/Capture Autumn PP Comparison")]
        public static void CaptureComparison()
        {
            var global = FindVolume("GlobalVolume");
            var tripo = FindVolume("TripoProp_Finish");
            if (global == null)
            {
                Debug.LogError("Autumn PP: GlobalVolume not found.");
                return;
            }

            var original = global.sharedProfile;
            var tripoWeight = tripo != null ? tripo.weight : 0f;

            global.sharedProfile = original;
            if (tripo != null) tripo.weight = tripoWeight;
            Capture("pp_before_arena.png", ArenaPosition, ArenaTarget);
            Capture("pp_before_trail.png", TrailPosition, ArenaTarget);

            RemoveTrailFogOverride();
            EnsureFolder();
            var neutral = Build(NeutralPath, TonemappingMode.Neutral);
            if (tripo != null) tripo.weight = 0f;
            global.sharedProfile = neutral;
            Capture("pp_neutral_arena.png", ArenaPosition, ArenaTarget);
            Capture("pp_neutral_trail.png", TrailPosition, ArenaTarget);

            var aces = Build(AcesPath, TonemappingMode.ACES);
            global.sharedProfile = aces;
            Capture("pp_aces_arena.png", ArenaPosition, ArenaTarget);

            var warm = Build(WarmPath, TonemappingMode.Neutral);
            global.sharedProfile = warm;
            Capture("pp_warm_arena.png", ArenaPosition, ArenaTarget);
            Capture("pp_warm_trail.png", TrailPosition, ArenaTarget);

            global.sharedProfile = warm;
            if (tripo != null) tripo.weight = 0f;

            EditorSceneManager.MarkAllScenesDirty();
            EditorSceneManager.SaveOpenScenes();
            AssetDatabase.SaveAssets();
            Debug.Log("Autumn PP: captured before / neutral / aces / warm.");
        }

        static readonly Vector3 ArenaPosition = new Vector3(70f, 2.0f, 166f);
        static readonly Vector3 TrailPosition = new Vector3(70f, 2.4f, 152f);
        static readonly Vector3 ArenaTarget = new Vector3(70f, 1.2f, 188f);

        // Локальный объём охватывает тропу и арену; в покое вес 0, включает gameplay.
        static readonly Vector3 StalkingCenter = new Vector3(70f, 10f, 120f);
        static readonly Vector3 StalkingSize = new Vector3(120f, 40f, 200f);

        static Volume FindVolume(string name)
        {
            var volumes = Object.FindObjectsByType<Volume>(FindObjectsSortMode.None);
            foreach (var volume in volumes)
                if (volume != null && volume.gameObject.name == name)
                    return volume;
            return null;
        }

        static void EnsureFolder()
        {
            if (!AssetDatabase.IsValidFolder(Generated)) return;
            if (!AssetDatabase.IsValidFolder(Folder))
                AssetDatabase.CreateFolder(Generated, "Post");
        }

        static VolumeProfile Open(string path)
        {
            var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
            if (profile == null)
            {
                profile = ScriptableObject.CreateInstance<VolumeProfile>();
                AssetDatabase.CreateAsset(profile, path);
            }
            else
            {
                for (int i = profile.components.Count - 1; i >= 0; i--)
                {
                    var component = profile.components[i];
                    if (component != null) Object.DestroyImmediate(component, true);
                }
                profile.components.Clear();
            }
            return profile;
        }

        static VolumeProfile Build(string path, TonemappingMode tonemapping)
        {
            var profile = Open(path);

            var exposure = Add<Exposure>(profile);
            exposure.mode.Override(ExposureMode.Fixed);
            exposure.fixedExposure.Override(AutumnFixPalette.FixedExposure);
            exposure.compensation.Override(0f);

            var whiteBalance = Add<WhiteBalance>(profile);
            whiteBalance.temperature.Override(0f);
            whiteBalance.tint.Override(0f);

            var tone = Add<Tonemapping>(profile);
            tone.mode.Override(tonemapping);

            var color = Add<ColorAdjustments>(profile);
            color.postExposure.Override(0f);
            color.contrast.Override(7f);
            color.colorFilter.Override(Color.white);
            color.hueShift.Override(0f);
            color.saturation.Override(0f);

            var smh = Add<ShadowsMidtonesHighlights>(profile);
            var neutral = new Vector4(1f, 1f, 1f, 0f);
            smh.shadows.Override(neutral);
            smh.midtones.Override(neutral);
            smh.highlights.Override(neutral);
            smh.shadowsStart.Override(0f);
            smh.shadowsEnd.Override(0.25f);
            smh.highlightsStart.Override(0.75f);
            smh.highlightsEnd.Override(1f);

            var splitToning = Add<SplitToning>(profile);
            splitToning.shadows.Override(SplitColor("#2A2E27", 0.07f));
            splitToning.highlights.Override(SplitColor("#E8DCC2", 0.06f));
            splitToning.balance.Override(-5f);

            var curves = Add<ColorCurves>(profile);
            curves.master.Override(new TextureCurve(new[]
            {
                new Keyframe(0f, 0.02f, 0f, 0.88f),
                new Keyframe(0.25f, 0.24f, 0.96f, 0.96f),
                new Keyframe(0.5f, 0.50f, 1.04f, 1.04f),
                new Keyframe(0.75f, 0.76f, 0.96f, 0.96f),
                new Keyframe(1f, 0.98f, 0.88f, 0f),
            }, 0f, false, new Vector2(0f, 1f)));

            var bloom = Add<Bloom>(profile);
            bloom.threshold.Override(1.25f);
            bloom.intensity.Override(0.10f);
            bloom.scatter.Override(0.55f);
            bloom.tint.Override(Linear("#FFF6E4"));
            bloom.dirtIntensity.Override(0f);

            var vignette = Add<Vignette>(profile);
            vignette.intensity.Override(0.12f);
            vignette.smoothness.Override(0.55f);
            vignette.color.Override(Linear("#0A0B09"));
            vignette.rounded.Override(true);

            var grain = Add<FilmGrain>(profile);
            grain.type.Override(FilmGrainLookup.Thin1);
            grain.intensity.Override(0.035f);
            grain.response.Override(0.7f);

            var dof = Add<DepthOfField>(profile);
            dof.focusMode.Override(DepthOfFieldMode.Off);

            var motion = Add<MotionBlur>(profile);
            motion.intensity.Override(0f);
            motion.cameraMotionBlur.Override(false);

            var aberration = Add<ChromaticAberration>(profile);
            aberration.intensity.Override(0.03f);

            var fog = Add<Fog>(profile);
            fog.enabled.Override(true);
            fog.colorMode.Override(FogColorMode.ConstantColor);
            fog.color.Override(Linear("#D6C6A6") * 1.2f);
            fog.tint.Override(Color.white);
            fog.maxFogDistance.Override(300f);
            fog.baseHeight.Override(-0.5f);
            fog.maximumHeight.Override(22f);
            fog.meanFreePath.Override(210f);
            fog.enableVolumetricFog.Override(true);
            fog.albedo.Override(Linear("#C9B99E"));
            fog.depthExtent.Override(110f);
            fog.anisotropy.Override(0.12f);
            fog.directionalLightsOnly.Override(true);

            var ssao = Add<ScreenSpaceAmbientOcclusion>(profile);
            ssao.intensity.Override(0.40f);
            ssao.directLightingStrength.Override(0.15f);
            ssao.radius.Override(1.2f);
            ssao.spatialBilateralAggressiveness.Override(0.65f);
            ssao.temporalAccumulation.Override(true);
            ssao.ghostingReduction.Override(0.5f);
            ssao.blurSharpness.Override(0.5f);
            ssao.specularOcclusion.Override(0.5f);
            ssao.occluderMotionRejection.Override(true);
            ssao.receiverMotionRejection.Override(true);

            AutumnFixPalette.SetSky(profile);

            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            return profile;
        }

        static VolumeProfile BuildStalking(string path)
        {
            var profile = Open(path);

            var exposure = Add<Exposure>(profile);
            exposure.compensation.Override(0.15f);

            var color = Add<ColorAdjustments>(profile);
            color.contrast.Override(6f);

            // HDRP умножает тени на 1 + 4·w: w = 0.005 даёт подъём теней на 2 %.
            var smh = Add<ShadowsMidtonesHighlights>(profile);
            smh.shadows.Override(new Vector4(1f, 1f, 1f, 0.005f));

            var bloom = Add<Bloom>(profile);
            bloom.threshold.Override(1.15f);

            var vignette = Add<Vignette>(profile);
            vignette.intensity.Override(0.10f);

            var fog = Add<Fog>(profile);
            fog.meanFreePath.Override(240f);

            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            return profile;
        }

        static VolumeProfile BuildDead(string path)
        {
            var profile = Open(path);
            var gray = Linear("#777A80");

            var color = Add<ColorAdjustments>(profile);
            color.saturation.Override(-100f);
            color.contrast.Override(4f);

            var bloom = Add<Bloom>(profile);
            bloom.intensity.Override(0f);

            var grain = Add<FilmGrain>(profile);
            grain.intensity.Override(0.05f);

            var fog = Add<Fog>(profile);
            fog.colorMode.Override(FogColorMode.ConstantColor);
            fog.color.Override(gray);
            fog.albedo.Override(gray);
            fog.meanFreePath.Override(120f);

            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            return profile;
        }

        static void EnsureStalkingVolume(VolumeProfile profile)
        {
            var volume = FindVolume(StalkingVolumeName);
            if (volume == null)
            {
                var go = new GameObject(StalkingVolumeName);
                go.transform.position = StalkingCenter;
                var box = go.AddComponent<BoxCollider>();
                box.isTrigger = true;
                box.size = StalkingSize;
                volume = go.AddComponent<Volume>();
                volume.isGlobal = false;
                volume.priority = 1f;
            }
            volume.sharedProfile = profile;
            volume.weight = 0f;
            EditorUtility.SetDirty(volume.gameObject);
        }

        // Цвет разделения тонов работает в гамма-пространстве и нейтрален при 0.5; сила — доля отклонения от серого.
        static Color SplitColor(string hex, float strength)
        {
            ColorUtility.TryParseHtmlString(hex, out Color target);
            return Color.Lerp(Color.grey, target, strength);
        }

        static void RemoveTrailFogOverride()
        {
            const string path = "Assets/_Project/Art/Environment/Autumn/Location/Generated/Forest/ForestBake_TrailAtmosphere.asset";
            var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
            if (profile == null) return;

            Fog fog;
            if (!profile.TryGet(out fog) || fog == null) return;

            profile.components.Remove(fog);
            Object.DestroyImmediate(fog, true);
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
        }

        static T Add<T>(VolumeProfile profile) where T : VolumeComponent
        {
            var component = profile.Add<T>(true);
            component.hideFlags = HideFlags.HideInHierarchy;
            AssetDatabase.AddObjectToAsset(component, profile);
            return component;
        }

        static void Capture(string fileName, Vector3 position, Vector3 target)
        {
            var go = new GameObject("PP_CompareCamera");
            var cam = go.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 800f;
            cam.fieldOfView = 55f;
            cam.transform.position = position;
            cam.transform.LookAt(target, Vector3.up);
            go.AddComponent<HDAdditionalCameraData>();

            const int width = 1280;
            const int height = 720;
            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            rt.Create();
            var tex = new Texture2D(width, height, TextureFormat.RGB24, false);

            cam.targetTexture = rt;
            cam.Render();
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            tex.Apply();
            RenderTexture.active = null;
            cam.targetTexture = null;

            File.WriteAllBytes("Assets/Screenshots/" + fileName, tex.EncodeToPNG());
            Object.DestroyImmediate(rt);
            Object.DestroyImmediate(tex);
            Object.DestroyImmediate(go);
            AssetDatabase.Refresh();
        }
    }
}
