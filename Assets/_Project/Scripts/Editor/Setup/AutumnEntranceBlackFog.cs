using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.SceneManagement;

namespace ShadowTan.EditorTools
{
    // Legacy menu/name retained for existing scenes. A black opaque lining replaces the
    // near-opaque volumetric box: froxel sampling/reprojection was visible as moving flakes.
    // The portal stays open; only the inside of its return passage is blackened.
    public static class AutumnEntranceBlackFog
    {
        const string ScenePath = "Assets/_Project/Scenes/Seasons/Autumn/Autumn_Gameplay.unity";
        const string RootName = "Entrance_Fix";
        const string ZoneName = "Entrance_BlackFog";
        const float Floor = 1.2f;
        const float Width = 5f;
        const float Height = 5f;
        const float PassageBack = -6.6f;
        const float PortalZ = 0f;
        const string Folder = AutumnVegetationBake.Generated + "/EntranceBlackout";

        [MenuItem("ShadowTan/Setup/Art/Autumn Entrance Black Fog")]
        public static void Apply()
        {
            Scene scene = SceneManager.GetActiveScene();
            if (scene.path != ScenePath || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Open Autumn_Gameplay in Edit Mode before adding the entrance black fog.");

            Transform root = Require(Require(RequireRoot(scene, "[Level]"), "Greybox"), RootName);
            Transform zone = root.Find(ZoneName);
            if (zone == null)
            {
                zone = new GameObject(ZoneName).transform;
                zone.SetParent(root, false);
            }
            zone.localRotation = Quaternion.identity;
            zone.localScale = Vector3.one;
            zone.localPosition = Vector3.zero;

            var fog = zone.GetComponent<LocalVolumetricFog>();
            if (fog)
            {
                Undo.RecordObject(fog, "Disable unstable entrance volumetric fog");
                fog.enabled = false; // Keep the old setup for inspection/rollback, do not delete it.
                EditorUtility.SetDirty(fog);
            }
            AutumnVegetationBake.EnsureFolder(Folder);
            var shader = Shader.Find("HDRP/Unlit");
            if (!shader) throw new InvalidOperationException("HDRP/Unlit shader unavailable.");
            string materialPath = Folder + "/M_Entrance_StableBlack.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
            if (!material)
            {
                material = new Material(shader) { name = "M_Entrance_StableBlack" };
                AssetDatabase.CreateAsset(material, materialPath);
            }
            material.shader = shader;
            material.SetColor("_UnlitColor", Color.black);
            material.SetColor("_EmissiveColor", Color.black);
            material.SetFloat("_SurfaceType", 0f);
            material.SetFloat("_DoubleSidedEnable", 1f);
            HDMaterial.ValidateMaterial(material);
            EditorUtility.SetDirty(material);

            // Sit just inside existing masonry, avoiding coplanar faces. No front face:
            // the camera can look out of / enter the passage without crossing a black screen.
            float half = Width * 0.5f - 0.015f;
            float bottom = Floor + 0.015f, top = Floor + Height - 0.015f;
            float back = PassageBack + 0.12f, front = PortalZ - 0.10f;
            Vector3 P(float x, float y, float z) => new Vector3(x, y, z);
            var geometry = new AutumnVegetationBake.Geometry(Vector3.zero, 1);
            var uv = new Rect(0, 0, 1, 1);
            geometry.Quad(0, P(-half, bottom, back), P(half, bottom, back), P(half, top, back), P(-half, top, back), uv);
            geometry.Quad(0, P(-half, bottom, front), P(-half, bottom, back), P(-half, top, back), P(-half, top, front), uv);
            geometry.Quad(0, P(half, bottom, back), P(half, bottom, front), P(half, top, front), P(half, top, back), uv);
            geometry.Quad(0, P(-half, top, back), P(half, top, back), P(half, top, front), P(-half, top, front), uv);
            geometry.Quad(0, P(-half, bottom, front), P(half, bottom, front), P(half, bottom, back), P(-half, bottom, back), uv);
            var mesh = AutumnVegetationBake.SaveMesh(Folder + "/SM_Entrance_StableBlack.asset", geometry.MakeMesh(), new HashSet<string>());
            var lining = zone.Find("StableBlackout");
            if (!lining)
            {
                lining = new GameObject("StableBlackout").transform;
                lining.SetParent(zone, false);
            }
            lining.localPosition = Vector3.zero;
            lining.localRotation = Quaternion.identity;
            lining.localScale = Vector3.one;
            var filter = lining.GetComponent<MeshFilter>();
            if (!filter) filter = lining.gameObject.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            var renderer = lining.GetComponent<MeshRenderer>();
            if (!renderer) renderer = lining.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;

            EditorUtility.SetDirty(zone.gameObject);
            EditorUtility.SetDirty(filter);
            EditorUtility.SetDirty(renderer);
            EditorSceneManager.MarkSceneDirty(scene);
            AssetDatabase.SaveAssets();
            Debug.Log("Autumn entrance: stable opaque black passage lining (10 triangles), old volumetric fog disabled. Global forest fog/settings unchanged.");
        }

        static Transform RequireRoot(Scene scene, string name) =>
            Array.Find(scene.GetRootGameObjects(), go => go.name == name)?.transform ??
            throw new InvalidOperationException($"Missing scene root {name}.");

        [MenuItem("ShadowTan/Setup/Art/Capture Autumn Entrance Black Fog")]
        public static void CaptureReview()
        {
            var scene = SceneManager.GetActiveScene();
            if (scene.path != ScenePath || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Open Autumn_Gameplay in Edit Mode before capturing.");
            var root = Require(Require(RequireRoot(scene, "[Level]"), "Greybox"), RootName);
            var go = new GameObject("BlackFog_ReviewCamera") { hideFlags = HideFlags.HideAndDontSave };
            var previous = RenderTexture.active;
            var rt = RenderTexture.GetTemporary(1280, 720, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var image = new Texture2D(1280, 720, TextureFormat.RGB24, false);
            try
            {
                var camera = go.AddComponent<Camera>();
                camera.enabled = false;
                camera.fieldOfView = 61f;
                camera.nearClipPlane = 0.06f;
                camera.farClipPlane = 350f;
                var hd = go.AddComponent<HDAdditionalCameraData>();
                hd.volumeLayerMask = -1;
                camera.targetTexture = rt;
                go.transform.position = root.TransformPoint(new Vector3(0f, Floor + 1.6f, 1.9f));
                Directory.CreateDirectory("Assets/Screenshots");
                foreach (bool backward in new[] { true, false })
                {
                    go.transform.rotation = root.rotation * Quaternion.Euler(0f, backward ? 180f : 0f, 0f);
                    for (int frame = 0; frame < 8; frame++) camera.Render();
                    RenderTexture.active = rt;
                    image.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
                    image.Apply();
                    File.WriteAllBytes($"Assets/Screenshots/autumn_blackfog_{(backward ? "back" : "forward")}.png", image.EncodeToPNG());
                }
            }
            finally
            {
                RenderTexture.active = previous;
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(image);
                RenderTexture.ReleaseTemporary(rt);
            }
            AssetDatabase.Refresh();
        }

        static Transform Require(Transform parent, string name) =>
            parent.Find(name) ?? throw new InvalidOperationException($"Missing {parent.name}/{name}.");
    }
}
