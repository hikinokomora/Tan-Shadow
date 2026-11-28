using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

// Старая МКС — грейбокс из примитивов в реальном масштабе (ферма ≈109 м), какой она была до модели NASA
// (коммит 412f63d). Собирается в префаб Prefabs/Space/ISS_Greybox_Old со своими материалами
// (Art/Space/ISS_Greybox_Old) и ставится в открытую сцену как декорация: подлёт к ней не засчитывается
// (SpaceHub считает подлёт только к МКС NASA), коллайдеров нет.
public static class OldIssGreybox
{
    const string PrefabDir = "Assets/_Game/Prefabs/Space";
    const string PrefabPath = PrefabDir + "/ISS_Greybox_Old.prefab";
    const string ArtDir = "Assets/_Game/Art/Space/ISS_Greybox_Old";
    const string InstanceName = "ISS (old greybox)";
    // Где стоит в сцене: справа-сзади от МКС NASA, если смотреть с востока, чтобы не мешать подлёту.
    static readonly Vector3 DefaultPosition = new Vector3(80f, 25f, 140f);
    static readonly Vector3 SunEuler = new Vector3(62f, 20f, 0f);   // батареи развёрнуты к этому солнцу
    const float StationYaw = 45f;

    static Material hull, russianHull, truss, joint, radiator, solar, mast;

    [MenuItem("Tools/Tan Shadow/Space/Add old greybox ISS to open scene")]
    public static void AddToOpenScene()
    {
        if (EditorApplication.isPlaying) throw new System.InvalidOperationException("Выйди из Play Mode.");
        var prefab = BuildPrefab();
        var scene = EditorSceneManager.GetActiveScene();
        foreach (var go in scene.GetRootGameObjects())
            if (go.name == InstanceName) Object.DestroyImmediate(go);
        var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
        instance.name = InstanceName;
        instance.transform.position = DefaultPosition;
        EditorSceneManager.MarkSceneDirty(scene);
        Debug.Log("Old ISS: поставлена в " + scene.name + " на " + DefaultPosition);
    }

    static GameObject BuildPrefab()
    {
        Directory.CreateDirectory(PrefabDir);
        Directory.CreateDirectory(ArtDir);
        AssetDatabase.Refresh();
        Materials();
        var root = new GameObject("ISS_Greybox_Old");
        Iss(root.transform);
        foreach (var c in root.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(c);
        var prefab = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        Object.DestroyImmediate(root);
        return prefab;
    }

    // ---------------- Материалы ----------------

    static void Materials()
    {
        float s = UnifySmoothness.Value;
        hull = Mat("ISS hull MLI", new Color(0.80f, 0.78f, 0.72f), 0f, s);
        russianHull = Mat("ISS hull Russian segment", new Color(0.70f, 0.72f, 0.66f), 0f, s);
        truss = Mat("ISS truss", new Color(0.56f, 0.57f, 0.59f), 0.8f, s);
        joint = Mat("ISS joints", new Color(0.18f, 0.18f, 0.19f), 0.6f, s);
        radiator = Mat("ISS radiator", new Color(0.92f, 0.92f, 0.90f), 0f, s);
        mast = Mat("ISS array mast", new Color(0.35f, 0.33f, 0.30f), 0.7f, s);
        solar = Mat("ISS solar blanket", Color.white, 0.6f, s);
        solar.SetTexture("_BaseColorMap", SolarTexture());
        solar.SetTextureScale("_BaseColorMap", new Vector2(2f, 14f));
        EditorUtility.SetDirty(solar);
    }

    static Material Mat(string name, Color color, float metallic, float smoothness)
    {
        string path = ArtDir + "/" + name + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            m = new Material(Shader.Find("HDRP/Lit"));
            AssetDatabase.CreateAsset(m, path);
        }
        m.SetColor("_BaseColor", color);
        m.SetFloat("_Metallic", metallic);
        m.SetFloat("_Smoothness", smoothness);
        HDMaterial.ValidateMaterial(m);
        EditorUtility.SetDirty(m);
        return m;
    }

    // Ячейки солнечной батареи: тёмно-янтарные, со светлыми швами.
    static Texture2D SolarTexture()
    {
        string path = ArtDir + "/ISS solar cells.png";
        if (!File.Exists(path))
        {
            const int size = 256, cell = 32;
            var t = new Texture2D(size, size, TextureFormat.RGBA32, true);
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                bool seam = x % cell < 2 || y % cell < 2;
                float n = Mathf.PerlinNoise(x * 0.05f, y * 0.05f) * 0.06f;
                t.SetPixel(x, y, seam ? new Color(0.62f, 0.52f, 0.36f) : new Color(0.30f + n, 0.17f + n * 0.6f, 0.06f));
            }
            File.WriteAllBytes(path, t.EncodeToPNG());
            Object.DestroyImmediate(t);
            AssetDatabase.ImportAsset(path);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.wrapMode = TextureWrapMode.Repeat;
            importer.anisoLevel = 8;
            importer.SaveAndReimport();
        }
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    // ---------------- МКС ----------------
    // Ферма — вдоль X, модули — вдоль Z под фермой. Размеры — по реальной станции, округлённо.

    static void Iss(Transform iss)
    {
        iss.localRotation = Quaternion.Euler(0f, StationYaw, 0f);
        // Поворот блоков батарей вокруг фермы (альфа-шарнир), чтобы полотна смотрели на солнце.
        Vector3 toSun = Quaternion.Inverse(iss.localRotation) * (Quaternion.Euler(SunEuler) * Vector3.back);
        float alpha = Mathf.Atan2(toSun.z, toSun.y) * Mathf.Rad2Deg;
        const float y = -4.4f;   // ось модулей под фермой

        var modules = Group("Pressurized modules", iss);
        ModuleZ("PMA-2", modules, 1.0f, 2.0f, new Vector3(0, y, 15.45f), joint);
        ModuleZ("Harmony", modules, 2.2f, 7.2f, new Vector3(0, y, 10.85f), hull);
        ModuleZ("Destiny", modules, 2.15f, 8.5f, new Vector3(0, y, 3.0f), hull);
        ModuleZ("Unity", modules, 2.25f, 5.5f, new Vector3(0, y, -4.0f), hull);
        ModuleZ("PMA-1", modules, 1.4f, 2.0f, new Vector3(0, y, -7.75f), joint);
        ModuleZ("Zarya", modules, 2.05f, 12.6f, new Vector3(0, y, -15.05f), russianHull);
        ModuleZ("Zvezda", modules, 2.1f, 9.1f, new Vector3(0, y, -25.9f), russianHull);
        ModuleZ("Zvezda aft", modules, 2.7f, 4.0f, new Vector3(0, y, -32.45f), russianHull);
        ModuleZ("Progress", modules, 1.35f, 7.0f, new Vector3(0, y, -37.95f), russianHull);
        ModuleX("Columbus", modules, 2.2f, 7.0f, new Vector3(5.7f, y, 10.85f), hull);
        ModuleX("Kibo", modules, 2.2f, 11.2f, new Vector3(-7.8f, y, 10.85f), hull);
        Box("Kibo exposed facility", modules, new Vector3(-16f, y, 10.85f), new Vector3(5f, 1f, 5.6f), truss);
        ModuleX("Quest airlock", modules, 2.0f, 5.5f, new Vector3(5.0f, y, -4.0f), hull);
        ModuleX("Tranquility", modules, 2.25f, 6.7f, new Vector3(-5.6f, y, -4.0f), hull);
        ModuleX("Cupola", modules, 1.5f, 1.5f, new Vector3(-9.7f, y, -4.0f), joint);
        ModuleY("Nauka", modules, 2.1f, 13f, new Vector3(0, y - 8.6f, -22f), russianHull);
        // Батареи «Звезды».
        Wing("Zvezda array +X", modules, new Vector3(2.3f, y, -25f), Vector3.right, 13f, 3.3f);
        Wing("Zvezda array -X", modules, new Vector3(-2.3f, y, -25f), Vector3.left, 13f, 3.3f);

        Truss(Group("Integrated truss", iss), 109f, 4.5f);

        // Радиаторы: два больших крыла вниз от фермы.
        var radiators = Group("Radiators", iss);
        for (int s = -1; s <= 1; s += 2)
        {
            Box("Radiator wing " + (s > 0 ? "S1" : "P1"), radiators, new Vector3(22f * s, -14.3f, 0f), new Vector3(11f, 23f, 0.15f), radiator);
            Box("Radiator boom " + (s > 0 ? "S1" : "P1"), radiators, new Vector3(22f * s, -2.8f, 0f), new Vector3(0.5f, 1.5f, 0.5f), joint);
        }

        // Четыре блока солнечных батарей: на каждом два крыла в разные стороны, блок повёрнут к солнцу.
        var arrays = Group("Solar arrays", iss);
        foreach (float x in new[] { -49.5f, -37.5f, 37.5f, 49.5f })
        {
            var pvm = Group("Solar module " + (x > 0 ? "S" : "P") + Mathf.Abs(x).ToString("0"), arrays);
            pvm.localPosition = new Vector3(x, 0, 0);
            pvm.localRotation = Quaternion.Euler(alpha, 0, 0);
            Box("Beta gimbal", pvm, Vector3.zero, new Vector3(1.6f, 1.6f, 6f), joint);
            Wing("Wing +Z", pvm, new Vector3(0, 0, 3f), Vector3.forward, 35f, 11.6f);
            Wing("Wing -Z", pvm, new Vector3(0, 0, -3f), Vector3.back, 35f, 11.6f);
            Box("PV radiator", pvm, new Vector3(0, 8.5f, 0), new Vector3(2.6f, 13f, 0.15f), radiator);
        }

        // Манипулятор Canadarm2 на ферме.
        var arm = Group("Canadarm2", iss);
        arm.localPosition = new Vector3(8f, 2.6f, 0.5f);
        Cylinder("Boom 1", arm, new Vector3(0, 3.2f, 1.2f), Quaternion.Euler(-20, 0, 0), 0.2f, 8.5f, truss);
        Cylinder("Boom 2", arm, new Vector3(0, 6.5f, 5.8f), Quaternion.Euler(-75, 0, 0), 0.2f, 8.5f, truss);
    }

    static void Truss(Transform group, float length, float side)
    {
        // Решётчатая ферма: четыре пояса, рамы через секцию и диагонали в боковых гранях.
        float h = side * 0.5f;
        foreach (var c in new[] { new Vector2(h, h), new Vector2(-h, h), new Vector2(h, -h), new Vector2(-h, -h) })
            Box("Longeron", group, new Vector3(0, c.x, c.y), new Vector3(length, 0.3f, 0.3f), truss);
        int bays = Mathf.RoundToInt(length / side);
        float step = length / bays;
        for (int i = 0; i <= bays; i++)
        {
            float x = -length * 0.5f + i * step;
            Box("Frame", group, new Vector3(x, h, 0), new Vector3(0.25f, 0.25f, side), truss);
            Box("Frame", group, new Vector3(x, -h, 0), new Vector3(0.25f, 0.25f, side), truss);
            Box("Frame", group, new Vector3(x, 0, h), new Vector3(0.25f, side, 0.25f), truss);
            Box("Frame", group, new Vector3(x, 0, -h), new Vector3(0.25f, side, 0.25f), truss);
            if (i == bays) break;
            float mid = x + step * 0.5f;
            float diag = Mathf.Sqrt(step * step + side * side);
            float angle = Mathf.Atan2(side, step) * Mathf.Rad2Deg * (i % 2 == 0 ? 1 : -1);
            Box("Diagonal", group, new Vector3(mid, 0, h), new Vector3(diag, 0.18f, 0.18f), truss, Quaternion.Euler(0, 0, angle));
            Box("Diagonal", group, new Vector3(mid, 0, -h), new Vector3(diag, 0.18f, 0.18f), truss, Quaternion.Euler(0, 0, -angle));
        }
        // Сердцевина с кабелями и оборудованием — чтобы ферма читалась издалека.
        Box("Core", group, Vector3.zero, new Vector3(length * 0.96f, side * 0.55f, side * 0.55f), joint);
        foreach (float x in new[] { -30f, 30f })
            Box("Alpha joint", group, new Vector3(x, 0, 0), new Vector3(2.2f, side + 0.6f, side + 0.6f), joint);
    }

    // Крыло батареи: мачта и два полотна по бокам. along — куда крыло растёт от основания.
    static void Wing(string name, Transform parent, Vector3 basePos, Vector3 along, float length, float width)
    {
        var w = Group(name, parent);
        w.localPosition = basePos;
        w.localRotation = Quaternion.LookRotation(along, Mathf.Abs(along.y) > 0.9f ? Vector3.forward : Vector3.up);
        float blanket = width * 0.4f;
        Box("Canister", w, new Vector3(0, 0, 0.6f), new Vector3(width, 0.5f, 1.2f), mast);
        Box("Mast", w, new Vector3(0, 0, length * 0.5f), new Vector3(0.35f, 0.35f, length), mast);
        Box("Blanket L", w, new Vector3(-width * 0.5f + blanket * 0.5f, 0, length * 0.5f + 0.6f), new Vector3(blanket, 0.05f, length - 1.2f), solar);
        Box("Blanket R", w, new Vector3(width * 0.5f - blanket * 0.5f, 0, length * 0.5f + 0.6f), new Vector3(blanket, 0.05f, length - 1.2f), solar);
        Box("Tip", w, new Vector3(0, 0, length), new Vector3(width, 0.3f, 0.4f), mast);
    }

    static Transform ModuleZ(string n, Transform p, float r, float len, Vector3 pos, Material m) =>
        Cylinder(n, p, pos, Quaternion.Euler(90, 0, 0), r, len, m);
    static Transform ModuleX(string n, Transform p, float r, float len, Vector3 pos, Material m) =>
        Cylinder(n, p, pos, Quaternion.Euler(0, 0, 90), r, len, m);
    static Transform ModuleY(string n, Transform p, float r, float len, Vector3 pos, Material m) =>
        Cylinder(n, p, pos, Quaternion.identity, r, len, m);

    static Transform Cylinder(string name, Transform parent, Vector3 pos, Quaternion rot, float radius, float length, Material m)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localRotation = rot;
        go.transform.localScale = new Vector3(radius * 2f, length * 0.5f, radius * 2f);
        go.GetComponent<Renderer>().sharedMaterial = m;
        return go.transform;
    }

    static Transform Box(string name, Transform parent, Vector3 pos, Vector3 size, Material m, Quaternion? rot = null)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localRotation = rot ?? Quaternion.identity;
        go.transform.localScale = size;
        go.GetComponent<Renderer>().sharedMaterial = m;
        return go.transform;
    }

    static Transform Group(string name, Transform parent)
    {
        var t = new GameObject(name).transform;
        t.SetParent(parent, false);
        return t;
    }
}
