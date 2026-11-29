using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

public static class WinterNew1Pass
{
    private const string ScenePath = "Assets/_Game/Scenes/Winter_new 1.unity";
    private const string AuditPath = "Temp/WinterNew1";

    [MenuItem("Tools/Winter New 1/Audit")]
    public static void Audit()
    {
        Directory.CreateDirectory(AuditPath);
        var scene = SceneManager.GetActiveScene();
        if (scene.path != ScenePath || scene.isDirty) throw new InvalidOperationException("Open and save Winter_new 1 first.");
        XuanwuTools.SceneAuditor.Audit();
        using var log = new StreamWriter(AuditPath + "/audit.txt");
        log.WriteLine(Application.unityVersion + " pipeline=" + GraphicsSettings.currentRenderPipeline);
        foreach (var terrain in Terrain.activeTerrains)
        {
            var d = terrain.terrainData;
            var n = d.heightmapResolution;
            var h = d.GetHeights(0, 0, n, n);
            var p = terrain.transform.position;
            var s = d.size;
            log.WriteLine($"{terrain.name} {p} {s} n={n} alpha={d.alphamapResolution} layers={string.Join(",", d.terrainLayers.Select(l => l ? l.name : "null"))} shader={terrain.materialTemplate?.shader?.name} path={AssetDatabase.GetAssetPath(terrain.materialTemplate)}");
            using var file = new BinaryWriter(File.Create(AuditPath + "/terrain" + (int)p.x + ".bin"));
            file.Write(n);
            foreach (float v in new[] { p.x, p.y, p.z, s.x, s.y, s.z }) file.Write(v);
            foreach (float v in h) file.Write(v);
        }

        foreach (var root in scene.GetRootGameObjects())
        {
            log.WriteLine($"root {root.name} {root.transform.position}");
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                log.WriteLine($"  {renderer.name} {renderer.bounds} {string.Join(",", renderer.sharedMaterials.Select(m => m ? m.name + "/" + m.shader.name : "null"))}");
        }
        var snake = scene.GetRootGameObjects().Single(o => o.name == "WinterSnake");
        var surface = snake.GetComponentsInChildren<SkinnedMeshRenderer>().Single(r => r.name == "WinterSnake_Mesh");
        var mesh = new Mesh();
        surface.BakeMesh(mesh);
        var vertices = mesh.vertices.Select(surface.transform.TransformPoint).ToArray();
        var triangles = mesh.triangles;
        using var output = new BinaryWriter(File.Create(AuditPath + "/snake.bin"));
        output.Write(vertices.Length);
        output.Write(triangles.Length);
        foreach (var v in vertices) { output.Write(v.x); output.Write(v.y); output.Write(v.z); }
        foreach (int i in triangles) output.Write(i);
        log.WriteLine($"snake geometry: {vertices.Length} vertices, {triangles.Length / 3} triangles");
        foreach (var bone in surface.bones)
            log.WriteLine($"bone {bone.name} {bone.position}");
    }
}

