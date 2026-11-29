using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace ShadowTan.EditorTools
{
    // Слой «как в HDRP Sample Scene» поверх PP_Autumn_Gameplay_Warm: физическое небо, объёмные облака,
    // плотный объёмный туман с лучами, контактные и микро-тени, SSGI/SSR, адаптация экспозиции.
    // Отдельный глобальный Volume (priority 1): выключил объект — вернулся к базовому виду.
    public static class AutumnHdrpShowcase
    {
        const string ScenePath = "Assets/_Project/Scenes/Seasons/Autumn/Autumn_Gameplay.unity";
        const string ProfilePath = AutumnVegetationBake.Generated + "/Post/VP_Autumn_Showcase.asset";
        const string VolumeName = "GlobalVolume_Showcase";
        const string FogRootName = "Showcase_LocalFog";
        const string ArenaProfilePath = AutumnVegetationBake.Generated + "/Post/VP_Autumn_Showcase_Arena.asset";
        const string ArenaVolumeName = "Volume_ArenaHaze";
        static readonly Vector3 ArenaCenter = new Vector3(70f, 10f, 188f);
        static readonly Vector3 ArenaSize = new Vector3(70f, 30f, 70f);

        static readonly (string name, Vector3 center, Vector3 size, float meanFreePath)[] FogZones =
        {
            ("Fog_Clearing", new Vector3(70f, 3f, 8f), new Vector3(46f, 6f, 34f), 130f),
            ("Fog_Trail", new Vector3(70f, 3f, 85f), new Vector3(26f, 6f, 130f), 120f),
        };

        static readonly (string name, Vector3 position, Vector3 target)[] Views =
        {
            ("clearing", new Vector3(70f, 1.7f, 2f), new Vector3(72f, 3f, 30f)),
            ("trail", new Vector3(70f, 2.2f, 40f), new Vector3(70f, 3f, 90f)),
            ("arena", new Vector3(70f, 1.7f, 162f), new Vector3(72f, 2.5f, 200f)),
            ("arena_sun", new Vector3(58f, 1.7f, 170f), new Vector3(90f, 8f, 205f)),
        };

        [MenuItem("ShadowTan/Setup/Art/Autumn HDRP Showcase")]
        public static void Apply()
        {
            var scene = RequireScene();
            EnablePipelineFeatures();
            var profile = BuildProfile();
            EnsureVolume(scene, profile);
            TuneSun();
            EnsureLocalFog(scene);
            EnsureArenaVolume(BuildArenaProfile());

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            Debug.Log("Autumn HDRP Showcase: VP_Autumn_Showcase on GlobalVolume_Showcase, local fog zones, sun contact shadows.");
        }

        [MenuItem("ShadowTan/Setup/Art/Capture Autumn HDRP Showcase")]
        public static void CaptureComparison()
        {
            RequireScene();
            var volume = FindVolume(VolumeName);
            var fogRoot = GameObject.Find(FogRootName);
            if (volume == null) throw new InvalidOperationException("Run Autumn HDRP Showcase first.");

            foreach (bool on in new[] { false, true })
            {
                volume.gameObject.SetActive(on);
                if (fogRoot != null) fogRoot.SetActive(on);
                foreach (var view in Views)
                    Capture($"autumn_showcase_{(on ? "after" : "before")}_{view.name}.png", view.position, view.target);
            }
            volume.gameObject.SetActive(true);
            if (fogRoot != null) fogRoot.SetActive(true);
            AssetDatabase.Refresh();
        }

        static Scene RequireScene()
        {
            var scene = SceneManager.GetActiveScene();
            if (scene.path != ScenePath || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Open Autumn_Gameplay in Edit Mode first.");
            return scene;
        }

        // Флаги поддержки в активном HDRP-ассете: без них переопределения Volume не работают.
        // Фильтрацию теней High (PCSS) не включаем: +12 мс на 1920×1080 (M4) при тени 4096.
        static void EnablePipelineFeatures()
        {
            var asset = QualitySettings.renderPipeline as HDRenderPipelineAsset;
            if (asset == null) asset = GraphicsSettings.defaultRenderPipeline as HDRenderPipelineAsset;
            if (asset == null) throw new InvalidOperationException("Active render pipeline is not HDRP.");
            var so = new SerializedObject(asset);
            const string s = "m_RenderPipelineSettings.";
            so.FindProperty(s + "supportVolumetrics").boolValue = true;
            so.FindProperty(s + "supportVolumetricClouds").boolValue = true;
            so.FindProperty(s + "supportSSR").boolValue = true;
            so.FindProperty(s + "supportSSGI").boolValue = true;
            so.FindProperty(s + "hdShadowInitParams.supportContactShadows").boolValue = true;
            var dirRes = so.FindProperty(s + "hdShadowInitParams.maxDirectionalShadowMapResolution");
            dirRes.intValue = Mathf.Max(dirRes.intValue, 4096);
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(asset);
        }

        static VolumeProfile OpenEmpty(string path)
        {
            var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
            if (profile == null)
            {
                profile = ScriptableObject.CreateInstance<VolumeProfile>();
                AssetDatabase.CreateAsset(profile, path);
            }
            for (int i = profile.components.Count - 1; i >= 0; i--)
                if (profile.components[i] != null) Object.DestroyImmediate(profile.components[i], true);
            profile.components.Clear();
            return profile;
        }

        static VolumeProfile BuildProfile()
        {
            var profile = OpenEmpty(ProfilePath);

            var env = Add<VisualEnvironment>(profile);
            env.skyType.Override((int)SkyType.PhysicallyBased);
            env.cloudType.Override(0);
            env.skyAmbientMode.Override(SkyAmbientMode.Dynamic);

            var sky = Add<PhysicallyBasedSky>(profile);
            sky.type.Override(PhysicallyBasedSkyModel.EarthAdvanced);
            sky.aerosolDensity.Override(0.012f);
            // Нейтральные оттенки: тёплый горизонт и коричневая земля неба грели эмбиент и пересыщали листву.
            sky.aerosolTint.Override(Linear("#E6E2D8"));
            sky.aerosolAnisotropy.Override(0.65f);
            sky.horizonTint.Override(Color.white);
            sky.zenithTint.Override(Linear("#CFE0FF"));
            sky.groundTint.Override(Linear("#5E5A52"));
            sky.exposure.Override(1f);
            sky.multiplier.Override(1f);

            var clouds = Add<VolumetricClouds>(profile);
            clouds.enable.Override(true);
            clouds.cloudPreset = VolumetricClouds.CloudPresets.Sparse;
            clouds.shadows.Override(true);
            clouds.shadowOpacity.Override(0.55f);
            clouds.shadowDistance.Override(2000f);
            clouds.globalWindSpeed.Override(new WindParameter.WindParamaterValue { mode = WindParameter.WindOverrideMode.Custom, customValue = 18f });

            // Плотнее и с рассеянием вперёд: на контровом солнце в бамбуке читаются лучи.
            var fog = Add<Fog>(profile);
            fog.meanFreePath.Override(190f);
            fog.depthExtent.Override(120f);
            fog.anisotropy.Override(0.45f);
            fog.directionalLightsOnly.Override(false);
            fog.multipleScatteringIntensity.Override(0.4f);
            fog.denoisingMode.Override(FogDenoisingMode.Both);
            fog.sliceDistributionUniformity.Override(0.6f);
            // Замер 1920×1080 на M4 (вид trail): High +3 мс к Medium без заметной разницы.
            fog.quality.Override((int)ScalableSettingLevelParameter.Level.Medium);

            var exposure = Add<Exposure>(profile);
            exposure.mode.Override(ExposureMode.AutomaticHistogram);
            exposure.meteringMode.Override(MeteringMode.CenterWeighted);
            exposure.limitMin.Override(AutumnFixPalette.FixedExposure - 0.9f);
            exposure.limitMax.Override(AutumnFixPalette.FixedExposure + 0.6f);
            exposure.compensation.Override(0f);
            exposure.histogramPercentages.Override(new Vector2(45f, 92f));
            exposure.adaptationMode.Override(AdaptationMode.Progressive);
            exposure.adaptationSpeedDarkToLight.Override(2.5f);
            exposure.adaptationSpeedLightToDark.Override(1.2f);

            var contact = Add<ContactShadows>(profile);
            contact.enable.Override(true);
            contact.length.Override(0.15f);
            contact.distanceScaleFactor.Override(0.5f);
            contact.maxDistance.Override(60f);
            contact.fadeDistance.Override(10f);
            contact.opacity.Override(1f);
            contact.quality.Override((int)ScalableSettingLevelParameter.Level.High);

            var micro = Add<MicroShadowing>(profile);
            micro.enable.Override(true);
            micro.opacity.Override(0.85f);

            var ssgi = Add<GlobalIllumination>(profile);
            ssgi.enable.Override(true);
            ssgi.quality.Override((int)ScalableSettingLevelParameter.Level.Low); // Medium дороже на ~6 мс
            ssgi.fullResolutionSS.Override(false);

            var ssr = Add<ScreenSpaceReflection>(profile);
            ssr.enabled.Override(true);
            ssr.quality.Override((int)ScalableSettingLevelParameter.Level.Medium);

            var bloom = Add<Bloom>(profile);
            bloom.threshold.Override(0.9f);
            bloom.intensity.Override(0.2f);
            bloom.scatter.Override(0.7f);

            // Небо и SSGI поднимают насыщенность листвы с 59 до ~73 % (замер на виде trail); −12 даёт ~65 %:
            // −20 возвращало точно к базе, но выбеливало песок.
            var color = Add<ColorAdjustments>(profile);
            color.saturation.Override(-12f);

            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            return profile;
        }

        // Арена открыта солнцу: рассеяние вперёд глобального тумана засвечивало вид против солнца.
        static VolumeProfile BuildArenaProfile()
        {
            var profile = OpenEmpty(ArenaProfilePath);
            var fog = Add<Fog>(profile);
            fog.anisotropy.Override(0.2f);
            fog.meanFreePath.Override(280f);
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            return profile;
        }

        static void EnsureArenaVolume(VolumeProfile profile)
        {
            var root = GameObject.Find(FogRootName).transform;
            var t = root.Find(ArenaVolumeName);
            if (t == null)
            {
                t = new GameObject(ArenaVolumeName).transform;
                t.SetParent(root, false);
            }
            t.position = ArenaCenter;
            t.rotation = Quaternion.identity;
            var box = t.GetComponent<BoxCollider>();
            if (box == null) box = t.gameObject.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.size = ArenaSize;
            var volume = t.GetComponent<Volume>();
            if (volume == null) volume = t.gameObject.AddComponent<Volume>();
            volume.isGlobal = false;
            volume.priority = 2f;
            volume.blendDistance = 12f;
            volume.weight = 1f;
            volume.sharedProfile = profile;
            EditorUtility.SetDirty(volume);
        }

        static void EnsureVolume(Scene scene, VolumeProfile profile)
        {
            var volume = FindVolume(VolumeName);
            if (volume == null)
            {
                var go = new GameObject(VolumeName);
                SceneManager.MoveGameObjectToScene(go, scene);
                volume = go.AddComponent<Volume>();
            }
            volume.isGlobal = true;
            volume.priority = 1f;
            volume.weight = 1f;
            volume.sharedProfile = profile;
            EditorUtility.SetDirty(volume);
        }

        static void TuneSun()
        {
            var sun = GameObject.Find("[Atmosphere]/Sun");
            if (sun == null) throw new InvalidOperationException("Missing [Atmosphere]/Sun.");
            var data = sun.GetComponent<HDAdditionalLightData>();
            Undo.RecordObject(data, "Showcase sun");
            data.useContactShadow.useOverride = true;
            data.useContactShadow.@override = true;
            data.shadowResolution.useOverride = true;
            data.shadowResolution.@override = 4096;
            data.affectsVolumetric = true;
            data.volumetricDimmer = 1f;
            data.volumetricShadowDimmer = 1f;
            data.flareMultiplier = 0.5f;
            EditorUtility.SetDirty(data);
        }

        // Низкий плотный туман у земли: в нём солнце сквозь бамбук даёт видимые столбы света.
        static void EnsureLocalFog(Scene scene)
        {
            var root = GameObject.Find(FogRootName);
            if (root == null)
            {
                root = new GameObject(FogRootName);
                SceneManager.MoveGameObjectToScene(root, scene);
                var atmosphere = Array.Find(scene.GetRootGameObjects(), g => g.name == "[Atmosphere]");
                if (atmosphere != null) root.transform.SetParent(atmosphere.transform, false);
            }
            // Арена открыта солнцу: там хватает глобального тумана, локальный давал сплошную пелену.
            for (int i = root.transform.childCount - 1; i >= 0; i--)
            {
                var child = root.transform.GetChild(i).gameObject;
                if (child.name != ArenaVolumeName && Array.FindIndex(FogZones, z => z.name == child.name) < 0)
                    Object.DestroyImmediate(child);
            }
            foreach (var zone in FogZones)
            {
                var t = root.transform.Find(zone.name);
                if (t == null)
                {
                    t = new GameObject(zone.name).transform;
                    t.SetParent(root.transform, false);
                }
                t.position = zone.center;
                t.rotation = Quaternion.identity;
                var fog = t.GetComponent<LocalVolumetricFog>();
                if (fog == null) fog = t.gameObject.AddComponent<LocalVolumetricFog>();
                var p = fog.parameters;
                p.albedo = Linear("#D9C9A6");
                p.meanFreePath = zone.meanFreePath;
                p.blendingMode = LocalVolumetricFogBlendingMode.Additive;
                p.size = zone.size;
                p.anisotropy = 0.5f;
                p.positiveFade = new Vector3(0.15f, 0.6f, 0.15f);
                p.negativeFade = new Vector3(0.15f, 0.05f, 0.15f);
                p.falloffMode = LocalVolumetricFogFalloffMode.Exponential;
                p.distanceFadeStart = 120f;
                p.distanceFadeEnd = 160f;
                fog.parameters = p;
                EditorUtility.SetDirty(fog);
            }
        }

        static Volume FindVolume(string name)
        {
            foreach (var volume in Object.FindObjectsByType<Volume>(FindObjectsInactive.Include))
                if (volume.gameObject.name == name) return volume;
            return null;
        }

        static T Add<T>(VolumeProfile profile) where T : VolumeComponent
        {
            var component = profile.Add<T>(false);
            component.hideFlags = HideFlags.HideInHierarchy;
            AssetDatabase.AddObjectToAsset(component, profile);
            return component;
        }

        static Color Linear(string hex)
        {
            ColorUtility.TryParseHtmlString(hex, out var c);
            return c.linear;
        }

        // Объёмный туман и облака накапливаются во времени: несколько кадров до снимка.
        static void Capture(string fileName, Vector3 position, Vector3 target)
        {
            var go = new GameObject("Showcase_CaptureCamera") { hideFlags = HideFlags.HideAndDontSave };
            var rt = RenderTexture.GetTemporary(1600, 900, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var image = new Texture2D(1600, 900, TextureFormat.RGB24, false);
            var previous = RenderTexture.active;
            bool async = ShaderUtil.allowAsyncCompilation;
            ShaderUtil.allowAsyncCompilation = false; // иначе на снимок попадают голубые заглушки шейдеров
            try
            {
                var camera = go.AddComponent<Camera>();
                camera.enabled = false;
                camera.fieldOfView = 55f;
                camera.nearClipPlane = 0.05f;
                camera.farClipPlane = 800f;
                var hd = go.AddComponent<HDAdditionalCameraData>();
                hd.antialiasing = HDAdditionalCameraData.AntialiasingMode.TemporalAntialiasing;
                hd.volumeLayerMask = -1;
                camera.targetTexture = rt;
                go.transform.position = position;
                go.transform.LookAt(target, Vector3.up);
                for (int frame = 0; frame < 24; frame++) camera.Render();
                RenderTexture.active = rt;
                image.ReadPixels(new Rect(0, 0, 1600, 900), 0, 0);
                image.Apply();
                Directory.CreateDirectory("Assets/Screenshots");
                File.WriteAllBytes("Assets/Screenshots/" + fileName, image.EncodeToPNG());
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation = async;
                RenderTexture.active = previous;
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(image);
                RenderTexture.ReleaseTemporary(rt);
            }
        }
    }
}
