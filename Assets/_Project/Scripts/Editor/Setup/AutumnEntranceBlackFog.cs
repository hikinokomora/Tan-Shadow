using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.SceneManagement;

namespace ShadowTan.EditorTools
{
    // Чёрный Local Volumetric Fog в углублённом проходе за порталом Entrance_Fix: видно через проём за спиной спавна.
    // Зона заканчивается на плоскости портала, поэтому камера входа (SeasonEntranceView, у самого портала) и обзор вперёд
    // в неё не попадают. Поле Floor совпадает с AutumnEntranceFix.Floor.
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
        // Минимум HDRP. При таком значении проход за порталом непрозрачен уже на 0,25 м.
        const float MeanFreePath = 0.05f;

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
            zone.localPosition = new Vector3(0f, Floor + Height * 0.5f - 0.2f, (PassageBack + PortalZ) * 0.5f);

            var fog = zone.GetComponent<LocalVolumetricFog>();
            if (fog == null) fog = zone.gameObject.AddComponent<LocalVolumetricFog>();
            var parameters = new LocalVolumetricFogArtistParameters(Color.black, MeanFreePath, 0f);
            parameters.blendingMode = LocalVolumetricFogBlendingMode.Overwrite;
            parameters.size = new Vector3(Width, Height, PortalZ - PassageBack);
            fog.parameters = parameters;

            EditorUtility.SetDirty(zone.gameObject);
            EditorUtility.SetDirty(fog);
            EditorSceneManager.MarkSceneDirty(scene);
            Debug.Log($"Autumn entrance: black local volumetric fog {parameters.size} at {zone.localPosition} (passage behind the portal).");
        }

        static Transform RequireRoot(Scene scene, string name) =>
            Array.Find(scene.GetRootGameObjects(), go => go.name == name)?.transform ??
            throw new InvalidOperationException($"Missing scene root {name}.");

        static Transform Require(Transform parent, string name) =>
            parent.Find(name) ?? throw new InvalidOperationException($"Missing {parent.name}/{name}.");
    }
}
