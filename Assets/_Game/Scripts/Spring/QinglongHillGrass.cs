using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;

[ExecuteAlways, DisallowMultipleComponent]
[RequireComponent(typeof(QinglongGroundRelief), typeof(MeshRenderer))]
public sealed partial class QinglongHillGrass : MonoBehaviour
{
    private const int TileSize = 8;
    private const int SamplesX = 37;
    private const int SamplesZ = 37;
    private const float EditorPreviewDistance = 27f;
    private const int MeshCacheCapacity = 20;
    private const float UploadInterval = .036f;
    private static readonly long BuildBudget = System.Math.Max(1, Stopwatch.Frequency * 38 / 100000);
    private static readonly ProfilerMarker StreamTile = new("Qinglong Grass Tile Step");
    private static readonly int MossFade = Shader.PropertyToID("_QinglongMossFade");
    private static readonly int ActorPosition = Shader.PropertyToID("_QinglongGrassActor");
    private static readonly int ActorMotion = Shader.PropertyToID("_QinglongGrassActorMotion");
    private static readonly int ViewPosition = Shader.PropertyToID("_QinglongGrassView");

    [SerializeField] private Material grassMaterial;
    [SerializeField] private Transform player;
    [SerializeField] private Camera gameCamera;
    [SerializeField, Range(24f, 90f)] private float drawDistance = 53f;
    [SerializeField] private QinglongGrassTileSet bakedTiles;

    private readonly Dictionary<Vector2Int, GameObject> tiles = new();
    private readonly List<Vector2Int> visible = new();
    private readonly List<Vector2Int> expired = new();
    private readonly Stack<GameObject> tilePool = new();
    private readonly Dictionary<Vector2Int, Mesh> cachedMeshes = new();
    private readonly LinkedList<Vector2Int> cachedOrder = new();
    private readonly Dictionary<Vector2Int, QinglongGrassTileSet.Clump[]> bakedClumps = new();
    private readonly RaycastHit[] blockers = new RaycastHit[12];
    private readonly List<Vector3> vertices = new(26000);
    private readonly List<Vector3> normals = new(26000);
    private readonly List<Vector4> tangents = new(26000);
    private readonly List<Vector2> uv = new(26000);
    private readonly List<int> triangles = new(56000);
    private int nextTile;
    private IEnumerator tileBuild;
    private Vector2Int buildingKey;
    private GameObject builtTile;
    private bool awaitingUpload;
    private float nextUpload;

    private MeshCollider ground;
    private Vector3 lastPlayerPosition;
    private bool hasPlayerPosition;
    private Vector2 movement;
    private float walkWeight;
    private QinglongGroundRelief relief;
    private MeshRenderer groundRenderer;
    private MaterialPropertyBlock groundProperties;
    private float lastStrength = -1f;
    private float lastHillSize;
    private Mesh lastMesh;
    private Vector2Int previousCenter;
    private float previousDistance;
    private bool needsTiles = true;
    private bool useBake;

    public int LoadedTileCount => tiles.Count;

    private void OnEnable()
    {
        ground = GetComponent<MeshCollider>();
        hasPlayerPosition = false;
        movement = Vector2.zero;
        walkWeight = 0f;
        relief = GetComponent<QinglongGroundRelief>();
        groundRenderer = GetComponent<MeshRenderer>();
        groundProperties = new MaterialPropertyBlock();
        lastStrength = -1f;
        nextUpload = 0f;
        needsTiles = true;
        bakedClumps.Clear();
        if (bakedTiles && bakedTiles.Tiles != null)
            foreach (var item in bakedTiles.Tiles)
                if (item.clumps is { Length: > 0 }) bakedClumps.Add(item.key, item.clumps);
#if UNITY_EDITOR
        UnityEditor.EditorApplication.update += TickEditor;
#endif
    }

    private void OnDisable()
    {
#if UNITY_EDITOR
        UnityEditor.EditorApplication.update -= TickEditor;
#endif
        ClearTiles();
        ReleaseInstancing();
        while (tilePool.Count > 0) ReleaseTile(tilePool.Pop(), false);
        Shader.SetGlobalVector(ActorPosition, Vector4.zero);
        Shader.SetGlobalVector(ActorMotion, Vector4.zero);
    }

#if UNITY_EDITOR
    private void TickEditor()
    {
        if (Application.isPlaying || UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode)
            return;

        var view = UnityEditor.SceneView.lastActiveSceneView;
        if (!view || !view.camera)
            return;

        Vector3 position = view.camera.transform.position;
        if (position.y > 28f)
            position = view.pivot;
        if (UpdateField(position))
            view.Repaint();
    }
#endif

    private void LateUpdate()
    {
        if (!Application.isPlaying || !gameCamera)
            return;

        TrackPlayerMotion(Time.deltaTime);
        UpdateField(gameCamera.transform.position);
        if (useBake && SystemInfo.supportsInstancing) RenderInstancedGrass(gameCamera);
    }

    private void TrackPlayerMotion(float dt)
    {
        bool active = player && player.gameObject.activeInHierarchy;
        Vector3 position = active ? player.position : Vector3.zero;
        Vector3 offset = active && hasPlayerPosition ? position - lastPlayerPosition : Vector3.zero;
        hasPlayerPosition = active;
        lastPlayerPosition = position;

        // Sample the whole frame's motion. Controller velocity only describes its last Move call.
        var planar = new Vector2(offset.x, offset.z);
        bool teleported = offset.sqrMagnitude > 2.25f;
        float speed = dt > 0f && !teleported ? planar.magnitude / dt : 0f;
        if (speed > .10f)
        {
            Vector2 heading = planar.normalized;
            movement = movement == Vector2.zero || Vector2.Dot(movement, heading) < -.2f
                ? heading
                : Vector2.Lerp(movement, heading, 1f - Mathf.Exp(-24f * dt)).normalized;
        }
        float target = Mathf.InverseLerp(.10f, 1.05f, speed);
        walkWeight = teleported ? 0f : Mathf.MoveTowards(walkWeight, target, dt * (target > walkWeight ? 19f : 5f));
    }

    private bool UpdateField(Vector3 position)
    {
        if (!ground || !relief || !ground.sharedMesh || !grassMaterial)
            return false;

        float distance = Application.isPlaying ? drawDistance : Mathf.Min(drawDistance, EditorPreviewDistance);
        Shader.SetGlobalVector(ViewPosition, new Vector4(position.x, position.y, position.z, distance));
        Vector3 actor = player ? player.position : Vector3.zero;
        Shader.SetGlobalVector(ActorPosition, new Vector4(actor.x, actor.y, actor.z,
            player && player.gameObject.activeInHierarchy ? 1f : 0f));

        Vector2 heading = movement.normalized;
        Shader.SetGlobalVector(ActorMotion, new Vector4(heading.x, heading.y, walkWeight, 0f));

        float start = Mathf.Max(.15f, relief.Strength * .12f);
        float end = Mathf.Max(start + .11f, relief.Strength * .44f);
        bool groundChanged = lastStrength != relief.Strength || lastHillSize != relief.HillSize ||
            lastMesh != ground.sharedMesh;
        if (groundChanged)
        {
            ReleaseInstancing();
            groundRenderer.GetPropertyBlock(groundProperties);
            groundProperties.SetVector(MossFade, new Vector4(start, end, 0f, 0f));
            groundRenderer.SetPropertyBlock(groundProperties);
            lastStrength = relief.Strength;
            lastHillSize = relief.HillSize;
            lastMesh = ground.sharedMesh;
            ClearTiles();
            useBake = bakedClumps.Count > 0 && bakedTiles && bakedTiles.tileSize == TileSize && bakedTiles.groundMesh == ground.sharedMesh &&
                bakedTiles.hillStrength == relief.Strength && bakedTiles.hillSize == relief.HillSize &&
                bakedTiles.groundTransform == transform.localToWorldMatrix;
            needsTiles = true;
        }

        if (relief.Strength <= .12f)
            return groundChanged;

        if (Application.isPlaying && useBake && SystemInfo.supportsInstancing)
            return groundChanged;

        var center = new Vector2Int(Mathf.FloorToInt(position.x / TileSize), Mathf.FloorToInt(position.z / TileSize));
        if (center != previousCenter || previousDistance != distance)
        {
            previousCenter = center;
            previousDistance = distance;
            needsTiles = true;
        }
        Bounds bounds = ground.bounds;
        bool changed = groundChanged;
        if (needsTiles)
        {
            RebuildTileQueue(position, center, bounds, distance);
            needsTiles = false;
            changed = true;
        }

        for (int i = 0; i < 6 && expired.Count > 0; i++)
        {
            int index = expired.Count - 1;
            var key = expired[index];
            expired.RemoveAt(index);
            if (!tiles.Remove(key, out var retired)) continue;
            RetireTile(key, retired, Application.isPlaying);
            changed = true;
        }
        return AdvanceTile(bounds, start, end) || changed;
    }

    private void RebuildTileQueue(Vector3 position, Vector2Int center, Bounds bounds, float distance)
    {
        int radius = Mathf.CeilToInt(distance / TileSize);
        float limit = distance + TileSize;
        visible.Clear();
        for (int z = center.y - radius; z <= center.y + radius; z++)
        for (int x = center.x - radius; x <= center.x + radius; x++)
        {
            float cornerX = x * TileSize;
            float cornerZ = z * TileSize;
            if (cornerX > bounds.max.x || cornerX + TileSize < bounds.min.x ||
                cornerZ > bounds.max.z || cornerZ + TileSize < bounds.min.z)
                continue;
            var key = new Vector2Int(x, z);
            if (!tiles.ContainsKey(key) && (!useBake || bakedClumps.ContainsKey(key)) && DistanceSquared(key, position) < limit * limit)
                visible.Add(key);
        }

        expired.Clear();
        float unload = limit + TileSize;
        foreach (var pair in tiles)
            if (DistanceSquared(pair.Key, position) > unload * unload)
                expired.Add(pair.Key);
        if (tileBuild != null && DistanceSquared(buildingKey, position) > unload * unload)
            CancelTile();

        visible.Sort((a, b) => DistanceSquared(a, position).CompareTo(DistanceSquared(b, position)));
        nextTile = 0;
    }

    private bool AdvanceTile(Bounds bounds, float lower, float upper)
    {
        using var sample = StreamTile.Auto();
        if (tileBuild == null)
        {
            while (nextTile < visible.Count && tiles.ContainsKey(visible[nextTile]))
                nextTile++;
            if (nextTile == visible.Count)
                return false;

            buildingKey = visible[nextTile++];
            if (cachedMeshes.Remove(buildingKey, out var cached))
            {
                cachedOrder.Remove(buildingKey);
                tiles.Add(buildingKey, CreateTile(buildingKey, cached));
                return true;
            }
            tileBuild = BuildTile(buildingKey, bounds, lower, upper,
                useBake ? bakedClumps[buildingKey] : null);
        }

        float now = Time.realtimeSinceStartup;
        if (awaitingUpload && Application.isPlaying && now < nextUpload)
            return false;
        long until = Stopwatch.GetTimestamp() + BuildBudget;
        do
        {
            if (!tileBuild.MoveNext())
            {
                tiles.Add(buildingKey, builtTile);
                if (builtTile) nextUpload = now + UploadInterval;
                builtTile = null;
                CancelTile();
                return true;
            }

            // The final yield leaves mesh creation and upload for a separate update.
            if (tileBuild.Current is bool)
            {
                awaitingUpload = true;
                break;
            }
        } while (Stopwatch.GetTimestamp() < until);
        return false;
    }

    private void CancelTile()
    {
        (tileBuild as System.IDisposable)?.Dispose();
        tileBuild = null;
        awaitingUpload = false;
    }

    private static float DistanceSquared(Vector2Int tile, Vector3 position)
    {
        float x = (tile.x + .5f) * TileSize - position.x;
        float z = (tile.y + .5f) * TileSize - position.z;
        return x * x + z * z;
    }

    private static float Random01(ref uint seed)
    {
        seed ^= seed << 13;
        seed ^= seed >> 17;
        seed ^= seed << 5;
        return (seed >> 8) * (1f / 16777216f);
    }

    private bool TrySample(Vector3 origin, Bounds bounds, float lower, float upper, int x, int z,
        ref uint seed, out QinglongGrassTileSet.Clump clump)
    {
        var from = origin + new Vector3((x + Random01(ref seed)) * TileSize / SamplesX, bounds.max.y + .5f,
            (z + Random01(ref seed)) * TileSize / SamplesZ);
        clump = default;
        if (!ground.Raycast(new Ray(from, Vector3.down), out RaycastHit hit, bounds.size.y + 1f)) return false;
        float green = Mathf.InverseLerp(lower, upper, hit.point.y);
        float coverage = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.42f, .9f, green)) *
            Mathf.InverseLerp(.72f, .9f, hit.normal.y);
        if (Random01(ref seed) >= coverage || IsObstructed(hit.point)) return false;
        Random01(ref seed);
        clump = new QinglongGrassTileSet.Clump
        {
            root = hit.point - origin - Vector3.up * .017f,
            coverage = coverage,
            seed = unchecked((int)seed)
        };
        return true;
    }

    private static uint TileSeed(Vector2Int key) =>
        unchecked((uint)(key.x * 73856093 ^ key.y * 19349663 ^ 392419)) | 1u;

    private void AddClump(QinglongGrassTileSet.Clump clump, float fixedHeight = 0f, int fixedBladeCount = 0)
    {
        uint seed = unchecked((uint)clump.seed);
        Vector3 root = clump.root;
        float coverage = clump.coverage;
        float clumpHeight = Mathf.Lerp(.26f, .79f, Random01(ref seed)) * Mathf.Lerp(.69f, 1f, coverage);
        float azimuth = Random01(ref seed) * Mathf.PI * 2f;
        int bladeCount = Random01(ref seed) > .57f ? 3 : 2;
        if (fixedHeight > 0f) clumpHeight = fixedHeight;
        if (fixedBladeCount > 0) bladeCount = fixedBladeCount;

        for (int blade = 0; blade < bladeCount; blade++)
        {
            float angle = azimuth + blade * 2.39996f + Random01(ref seed) * .55f;
            var wide = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
            var lean = new Vector3(-wide.z, 0f, wide.x);
            Vector3 basePoint = root + wide * Mathf.Lerp(-.047f, .047f, Random01(ref seed));
            float height = clumpHeight * Mathf.Lerp(.55f, 1.04f, Random01(ref seed));
            float halfWidth = Mathf.Lerp(.024f, .054f, Random01(ref seed));
            float arc = Mathf.Lerp(.08f, .44f, Random01(ref seed)) * height;
            float tone = Random01(ref seed);
            Vector3 normal = (lean * .46f + Vector3.up).normalized;
            var tangent = new Vector4(wide.x, 0f, wide.z, 1f);
            int first = vertices.Count;

            void Point(Vector3 p, float t)
            {
                vertices.Add(p);
                normals.Add(normal);
                tangents.Add(tangent);
                uv.Add(new Vector2(t, tone));
            }

            for (int ring = 0; ring < 2; ring++)
            {
                float t = ring * .50f;
                float width = halfWidth * (ring == 0 ? .78f : .81f);
                Vector3 bend = basePoint + Vector3.up * (height * t) + lean * (arc * t * t);
                Point(bend - wide * width, t);
                Point(bend + wide * width, t);
            }
            Point(basePoint + Vector3.up * height + lean * arc, 1f);
            triangles.Add(first); triangles.Add(first + 1); triangles.Add(first + 2);
            triangles.Add(first + 1); triangles.Add(first + 3); triangles.Add(first + 2);
            triangles.Add(first + 2); triangles.Add(first + 3); triangles.Add(first + 4);
        }
    }

    private IEnumerator BuildTile(Vector2Int key, Bounds bounds, float lower, float upper, QinglongGrassTileSet.Clump[] clumps)
    {
        vertices.Clear();
        normals.Clear();
        tangents.Clear();
        uv.Clear();
        triangles.Clear();
        if (clumps != null)
        {
            for (int i = 0; i < clumps.Length; i++)
            {
                AddClump(clumps[i]);
                if ((i & 63) == 63) yield return null;
            }
        }
        else
        {
            Vector3 origin = new(key.x * TileSize, 0, key.y * TileSize);
            uint seed = TileSeed(key);
            for (int z = 0; z < SamplesZ; z++)
            {
                for (int x = 0; x < SamplesX; x++)
                    if (TrySample(origin, bounds, lower, upper, x, z, ref seed, out var clump)) AddClump(clump);
                yield return null;
            }
        }

        if (vertices.Count == 0)
            yield break;

        yield return true;
        var mesh = new Mesh { name = "Qinglong grass", hideFlags = HideFlags.HideAndDontSave };
        if (vertices.Count > ushort.MaxValue)
            mesh.indexFormat = IndexFormat.UInt32;
        mesh.SetVertices(vertices);
        mesh.SetNormals(normals);
        mesh.SetTangents(tangents);
        mesh.SetUVs(0, uv);
        mesh.SetTriangles(triangles, 0, false);
        mesh.bounds = new Bounds(new Vector3(TileSize * .5f, bounds.center.y, TileSize * .5f),
            new Vector3(TileSize + 1.7f, bounds.size.y + 3f, TileSize + 1.7f));
        mesh.UploadMeshData(true);
        builtTile = CreateTile(key, mesh);
    }

    private GameObject CreateTile(Vector2Int key, Mesh mesh)
    {
        Vector3 origin = new(key.x * TileSize, 0, key.y * TileSize);
        if (useBake && tilePool.Count > 0)
        {
            var reused = tilePool.Pop();
            reused.name = $"Grass {key.x}, {key.y}";
            reused.transform.position = origin;
            reused.GetComponent<MeshFilter>().sharedMesh = mesh;
            reused.SetActive(true);
            return reused;
        }
        var tile = new GameObject($"Grass {key.x}, {key.y}") { hideFlags = HideFlags.HideAndDontSave, layer = gameObject.layer };
        tile.transform.SetParent(transform, true);
        tile.transform.position = origin;
        tile.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = tile.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = grassMaterial;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        // Keep the procedural field on its own tile visibility and distance fade.
        renderer.allowOcclusionWhenDynamic = false;
        renderer.lightProbeUsage = LightProbeUsage.Off;
        renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        return tile;
    }

    private bool IsObstructed(Vector3 position)
    {
        int count = Physics.RaycastNonAlloc(new Ray(position + Vector3.up * .62f, Vector3.down),
            blockers, .605f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            Collider collider = blockers[i].collider;
            if (collider && collider != ground && !(player && collider.transform.IsChildOf(player)))
                return true;
        }
        return false;
    }

    private void ClearTiles()
    {
        CancelTile();
        visible.Clear();
        expired.Clear();
        nextTile = 0;
        foreach (var pair in tiles)
            RetireTile(pair.Key, pair.Value, false);
        tiles.Clear();
        foreach (var mesh in cachedMeshes.Values) DestroyGrassMesh(mesh);
        cachedMeshes.Clear();
        cachedOrder.Clear();
    }

    private void RetireTile(Vector2Int key, GameObject tile, bool keepMesh)
    {
        if (!tile) return;
        if (useBake && tilePool.Count < 28)
        {
            tile.SetActive(false);
            var filter = tile.GetComponent<MeshFilter>();
            var mesh = filter.sharedMesh;
            filter.sharedMesh = null;
            if (keepMesh && mesh)
            {
                cachedMeshes.Add(key, mesh);
                cachedOrder.AddLast(key);
                if (cachedMeshes.Count > MeshCacheCapacity)
                {
                    Vector2Int oldest = cachedOrder.First.Value;
                    cachedOrder.RemoveFirst();
                    if (cachedMeshes.Remove(oldest, out var discarded)) DestroyGrassMesh(discarded);
                }
            }
            else DestroyGrassMesh(mesh);
            tilePool.Push(tile);
        }
        else ReleaseTile(tile, true);
    }

    private static void DestroyGrassMesh(Mesh mesh)
    {
        if (!mesh) return;
        if (Application.isPlaying) Destroy(mesh);
        else DestroyImmediate(mesh);
    }

    private static void ReleaseTile(GameObject tile, bool destroyMesh)
    {
        if (!tile)
            return;
        Mesh mesh = tile.GetComponent<MeshFilter>().sharedMesh;
        if (Application.isPlaying)
        {
            Destroy(tile);
            if (destroyMesh) Destroy(mesh);
        }
        else
        {
            DestroyImmediate(tile);
            if (destroyMesh) DestroyImmediate(mesh);
        }
    }

#if UNITY_EDITOR
    public void BakeTo(string assetPath)
    {
        var set = UnityEditor.AssetDatabase.LoadAssetAtPath<QinglongGrassTileSet>(assetPath);
        if (!set)
        {
            set = ScriptableObject.CreateInstance<QinglongGrassTileSet>();
            UnityEditor.AssetDatabase.CreateAsset(set, assetPath);
        }
        set.groundMesh = ground.sharedMesh;
        set.tileSize = TileSize;
        set.groundTransform = transform.localToWorldMatrix;
        set.hillStrength = relief.Strength;
        set.hillSize = relief.HillSize;
        var samples = new List<QinglongGrassTileSet.Tile>();
        var bounds = ground.bounds;
        float lower = Mathf.Max(.15f, relief.Strength * .12f);
        float upper = Mathf.Max(lower + .11f, relief.Strength * .44f);
        CancelTile();
        UnityEditor.AssetDatabase.StartAssetEditing();
        try
        {
            for (int z = Mathf.FloorToInt(bounds.min.z / TileSize); z <= Mathf.FloorToInt(bounds.max.z / TileSize); z++)
            for (int x = Mathf.FloorToInt(bounds.min.x / TileSize); x <= Mathf.FloorToInt(bounds.max.x / TileSize); x++)
            {
                var key = new Vector2Int(x, z);
                var clumps = new List<QinglongGrassTileSet.Clump>();
                Vector3 origin = new(x * TileSize, 0, z * TileSize);
                uint seed = TileSeed(key);
                for (int row = 0; row < SamplesZ; row++)
                for (int col = 0; col < SamplesX; col++)
                    if (TrySample(origin, bounds, lower, upper, col, row, ref seed, out var clump)) clumps.Add(clump);
                if (clumps.Count > 0) samples.Add(new QinglongGrassTileSet.Tile { key = key, clumps = clumps.ToArray() });
            }
            set.SetTiles(samples.ToArray());
            UnityEditor.EditorUtility.SetDirty(set);
        }
        finally { UnityEditor.AssetDatabase.StopAssetEditing(); }
        UnityEditor.Undo.RecordObject(this, "Use baked spring grass");
        bakedTiles = set;
        enabled = false;
        enabled = true;
        UnityEditor.EditorUtility.SetDirty(this);
        UnityEditor.AssetDatabase.SaveAssets();
        UnityEngine.Debug.Log($"Baked {samples.Count} Qinglong grass tiles", this);
    }
#endif
}

