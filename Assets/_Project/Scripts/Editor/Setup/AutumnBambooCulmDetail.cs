using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace ShadowTan.EditorTools
{
    // Replaces the flat culm look (one repeating internode tile, constant smoothness) with the
    // procedural AutumnCulmSurface: per-internode tone, node rings, fibres, lichen, sheaths and
    // screen-space relief. Vertex wind and the material's palette atlas stay exactly as they were.
    public static class AutumnBambooCulmDetail
    {
        const string Wind = "Assets/_Project/Art/Environment/Autumn/Wind";
        const string Template = Wind + "/ForestCulmWind.shadergraph";
        const string GraphPath = Wind + "/ForestCulmDetail.shadergraph";
        const string MaterialPath = Wind + "/BambooCulms_Wind.mat";
        const string Hlsl = Wind + "/AutumnBambooCulm.hlsl";

        // Fixed IDs keep the generated graph byte-identical across rebuilds.
        const string PositionNode = "5c0f3a1e8b2d4c6fa1e2b3c4d5e6f701";
        const string PositionSlot = "5c0f3a1e8b2d4c6fa1e2b3c4d5e6f702";
        const string NormalNode = "5c0f3a1e8b2d4c6fa1e2b3c4d5e6f703";
        const string NormalSlot = "5c0f3a1e8b2d4c6fa1e2b3c4d5e6f704";
        const string PositionInput = "5c0f3a1e8b2d4c6fa1e2b3c4d5e6f705";
        const string NormalInput = "5c0f3a1e8b2d4c6fa1e2b3c4d5e6f706";

        [MenuItem("ShadowTan/Setup/Art/Autumn Fix Pass/Bamboo Culm Detail")]
        public static void Apply()
        {
            try
            {
                string guid = AssetDatabase.AssetPathToGUID(Hlsl);
                if (string.IsNullOrEmpty(guid)) throw new InvalidOperationException($"Import {Hlsl} first.");
                string graph = BuildGraph(File.ReadAllText(Template), guid);
                if (!File.Exists(GraphPath) || File.ReadAllText(GraphPath) != graph) File.WriteAllText(GraphPath, graph);
                AssetDatabase.ImportAsset(GraphPath, ImportAssetOptions.ForceSynchronousImport);
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(GraphPath);
                if (!shader) throw new InvalidOperationException("ForestCulmDetail shader failed to import.");
                if (ShaderUtil.ShaderHasError(shader))
                    throw new InvalidOperationException("ForestCulmDetail has compile errors; culm material left unchanged.");

                var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath) ??
                    throw new InvalidOperationException($"Missing {MaterialPath}.");
                material.shader = shader;
                HDMaterial.ValidateMaterial(material);
                EditorUtility.SetDirty(material);
                AssetDatabase.SaveAssets();
                Debug.Log($"ShadowTan / Bamboo Culm Detail: {MaterialPath} → {shader.name}. Atlas and tint kept.");
            }
            catch (Exception error)
            {
                Debug.LogError($"ShadowTan / Bamboo Culm Detail: {error}");
            }
        }

        [MenuItem("ShadowTan/Setup/Art/Autumn Fix Pass/Bamboo Culm Detail (Revert)")]
        public static void Revert()
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(Template);
            if (!material || !shader) throw new InvalidOperationException("Culm material or ForestCulmWind is missing.");
            material.shader = shader;
            HDMaterial.ValidateMaterial(material);
            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssets();
        }

        static string BuildGraph(string template, string hlslGuid)
        {
            var objects = Regex.Split(template.Trim(), @"\r?\n\s*\r?\n").ToList();
            string Id(string obj) => Regex.Match(obj, "\"m_ObjectId\": \"([^\"]+)\"").Groups[1].Value;
            int Find(Func<string, bool> match)
            {
                int index = objects.FindIndex(o => match(o));
                if (index < 0) throw new InvalidDataException("ForestCulmWind layout changed; update AutumnBambooCulmDetail.");
                return index;
            }
            int Block(string descriptor) => Find(o => o.Contains($"\"m_SerializedDescriptor\": \"{descriptor}\""));
            string SlotOf(string node, int slot)
            {
                var ids = Regex.Matches(node, "\"m_Id\": \"([0-9a-f]{32})\"").Select(m => m.Groups[1].Value);
                return ids.First(id => objects.Any(o => Id(o) == id && o.Contains($"\"m_Id\": {slot},")));
            }

            int surfaceIndex = Find(o => o.Contains("\"m_FunctionName\": \"AutumnBakedFoliage\""));
            string surfaceId = Id(objects[surfaceIndex]);
            string smoothnessBlock = Id(objects[Block("SurfaceDescription.Smoothness")]);
            string emissionBlock = Id(objects[Block("SurfaceDescription.Emission")]);
            int normalIndex = Block("SurfaceDescription.NormalTS");
            string normalBlock = Id(objects[normalIndex]);

            // Surface function: new source, two new inputs, outputs 5/6 become smoothness and world normal.
            string surface = objects[surfaceIndex]
                .Replace("\"m_Name\": \"AutumnBakedFoliage (Custom Function)\"", "\"m_Name\": \"AutumnCulmSurface (Custom Function)\"")
                .Replace("\"m_FunctionName\": \"AutumnBakedFoliage\"", "\"m_FunctionName\": \"AutumnCulmSurface\"");
            surface = Regex.Replace(surface, "\"m_FunctionSource\": \"[0-9a-f]+\"", $"\"m_FunctionSource\": \"{hlslGuid}\"");
            surface = Regex.Replace(surface, "(\"m_Slots\": \\[)([\\s\\S]*?)(\\s*\\])",
                m => m.Groups[1].Value + m.Groups[2].Value +
                     $",\n        {{\n            \"m_Id\": \"{PositionInput}\"\n        }},\n        {{\n            \"m_Id\": \"{NormalInput}\"\n        }}" +
                     m.Groups[3].Value);
            Rename(objects, SlotOf(objects[surfaceIndex], 5), "Alpha", "Smoothness");
            Rename(objects, SlotOf(objects[surfaceIndex], 6), "Emission", "NormalWS");
            objects[surfaceIndex] = surface;

            // World-space normal output.
            objects[normalIndex] = objects[normalIndex].Replace("SurfaceDescription.NormalTS", "SurfaceDescription.NormalWS");
            int normalSlotIndex = objects.FindIndex(o => Id(o) == SlotOf(objects[normalIndex], 0));
            objects[normalSlotIndex] = objects[normalSlotIndex]
                .Replace("\"m_DisplayName\": \"Normal (Tangent Space)\"", "\"m_DisplayName\": \"Normal (World Space)\"")
                .Replace("\"m_ShaderOutputName\": \"NormalTS\"", "\"m_ShaderOutputName\": \"NormalWS\"")
                .Replace("\"m_Space\": 3", "\"m_Space\": 2");
            int lighting = Find(o => o.Contains("\"m_NormalDropOffSpace\""));
            objects[lighting] = objects[lighting]
                .Replace("\"m_NormalDropOffSpace\": 0", "\"m_NormalDropOffSpace\": 2")
                .Replace("\"m_SpecularAA\": false", "\"m_SpecularAA\": true");

            // Fragment inputs: absolute world position and world normal.
            objects.Add(Input(PositionInput, 7, "PositionWS"));
            objects.Add(Input(NormalInput, 8, "NormalWS"));
            objects.Add(Clone(objects[Find(o => o.Contains("\"m_Type\": \"UnityEditor.ShaderGraph.PositionNode\""))],
                PositionNode, PositionSlot, 4, objects));
            objects.Add(Clone(objects[Find(o => o.Contains("\"m_Type\": \"UnityEditor.ShaderGraph.NormalVectorNode\""))],
                NormalNode, NormalSlot, 2, objects));

            string graph = objects[0];
            graph = graph.Replace("\"m_Nodes\": [",
                $"\"m_Nodes\": [\n        {{\n            \"m_Id\": \"{PositionNode}\"\n        }},\n        {{\n            \"m_Id\": \"{NormalNode}\"\n        }},");
            // Retarget: _Smoothness property → Smoothness becomes surface.5 → Smoothness;
            // surface.6 → Emission becomes surface.6 → NormalWS.
            graph = Retarget(graph, "[0-9a-f]{32}", "0", smoothnessBlock, surfaceId, "5", smoothnessBlock);
            graph = Retarget(graph, surfaceId, "6", emissionBlock, surfaceId, "6", normalBlock);
            graph = graph.Replace("\"m_Edges\": [", "\"m_Edges\": [" + Edge(PositionNode, 0, surfaceId, 7) + Edge(NormalNode, 0, surfaceId, 8));
            objects[0] = graph;
            return string.Join("\n\n", objects) + "\n";
        }

        static void Rename(System.Collections.Generic.List<string> objects, string slotId, string from, string to)
        {
            int index = objects.FindIndex(o => o.Contains($"\"m_ObjectId\": \"{slotId}\""));
            objects[index] = objects[index]
                .Replace($"\"m_DisplayName\": \"{from}\"", $"\"m_DisplayName\": \"{to}\"")
                .Replace($"\"m_ShaderOutputName\": \"{from}\"", $"\"m_ShaderOutputName\": \"{to}\"");
        }

        static string Retarget(string graph, string outNode, string outSlot, string inNode,
            string newOutNode, string newOutSlot, string newInNode)
        {
            var pattern = new Regex("(\"m_OutputSlot\": \\{\\s*\"m_Node\": \\{\\s*\"m_Id\": \")(" + outNode +
                ")(\"\\s*\\},\\s*\"m_SlotId\": )(" + outSlot + ")(\\s*\\},\\s*\"m_InputSlot\": \\{\\s*\"m_Node\": \\{\\s*\"m_Id\": \")(" +
                inNode + ")(\")");
            if (!pattern.IsMatch(graph)) throw new InvalidDataException($"Edge into {inNode} not found in ForestCulmWind.");
            return pattern.Replace(graph, m => m.Groups[1].Value + newOutNode + m.Groups[3].Value + newOutSlot +
                                              m.Groups[5].Value + newInNode + m.Groups[7].Value, 1);
        }

        static string Edge(string outNode, int outSlot, string inNode, int inSlot) =>
            $"\n        {{\n            \"m_OutputSlot\": {{\n                \"m_Node\": {{\n                    \"m_Id\": \"{outNode}\"\n                }},\n                \"m_SlotId\": {outSlot}\n            }},\n" +
            $"            \"m_InputSlot\": {{\n                \"m_Node\": {{\n                    \"m_Id\": \"{inNode}\"\n                }},\n                \"m_SlotId\": {inSlot}\n            }}\n        }},";

        static string Input(string id, int slot, string name) =>
            "{\n    \"m_SGVersion\": 0,\n    \"m_Type\": \"UnityEditor.ShaderGraph.Vector3MaterialSlot\",\n" +
            $"    \"m_ObjectId\": \"{id}\",\n    \"m_Id\": {slot},\n    \"m_DisplayName\": \"{name}\",\n    \"m_SlotType\": 0,\n" +
            $"    \"m_Hidden\": false,\n    \"m_ShaderOutputName\": \"{name}\",\n    \"m_StageCapability\": 2,\n" +
            "    \"m_Value\": {\n        \"x\": 0.0,\n        \"y\": 0.0,\n        \"z\": 0.0\n    },\n" +
            "    \"m_DefaultValue\": {\n        \"x\": 0.0,\n        \"y\": 0.0,\n        \"z\": 0.0\n    },\n    \"m_Labels\": []\n}";

        // Copies a vertex-stage node with its output slot under new IDs and another coordinate space.
        static string Clone(string node, string nodeId, string slotId, int space,
            System.Collections.Generic.List<string> objects)
        {
            string oldNode = Regex.Match(node, "\"m_ObjectId\": \"([^\"]+)\"").Groups[1].Value;
            string oldSlot = Regex.Match(node, "\"m_Slots\": \\[\\s*\\{\\s*\"m_Id\": \"([^\"]+)\"").Groups[1].Value;
            string slot = objects.Single(o => o.Contains($"\"m_ObjectId\": \"{oldSlot}\"")).Replace(oldSlot, slotId);
            objects.Add(slot);
            return Regex.Replace(node.Replace(oldNode, nodeId).Replace(oldSlot, slotId), "\"m_Space\": \\d", $"\"m_Space\": {space}");
        }
    }
}
