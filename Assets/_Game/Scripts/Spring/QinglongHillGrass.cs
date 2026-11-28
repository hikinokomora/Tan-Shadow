using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;

[ExecuteAlways, DisallowMultipleComponent]
[RequireComponent(typeof(QinglongGroundRelief), typeof(MeshRenderer))]
public sealed class QinglongHillGrass : MonoBehaviour
{
    private const int TileSize = 12;
    private const int SamplesX = 55;
    private const int SamplesZ = 56;
    private static readonly long BuildBudget = System.Math.Max(1, Stopwatch.Frequency * 85 / 100000);
    private static readonly ProfilerMarker StreamTile = new("Qinglong Grass Tile Step");
    private static readonly int MossFade = Shader.PropertyToID("_QinglongMossFade");
    private static readonly int ActorPosition = Shader.PropertyToID("_QinglongGrassActor");
    private static readonly int ActorMotion = Shader.PropertyToID("_QinglongGrassActorMotion");
    private static readonly int ViewPosition = Shader.PropertyToID("_QinglongGrassView");

    [SerializeField] private Material grassMaterial;
    [SerializeField] private Transform player;
    [SerializeField] private Camera gameCamera;
    [SerializeField, Range(24f, 90f)] private float drawDistance = 53f;

    private readonly Dictionary<Vector2Int, GameObject> tiles = new();
    private readonly List<Vector2Int> visible = new();
    private readonly List<Vector2Int> expired = new();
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
        needsTiles = true;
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

        Shader.SetGlobalVector(ViewPosition, new Vector4(position.x, position.y, position.z, drawDistance));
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
            groundRenderer.GetPropertyBlock(groundProperties);
            groundProperties.SetVector(MossFade, new Vector4(start, end, 0f, 0f));
            groundRenderer.SetPropertyBlock(groundProperties);
            lastStrength = relief.Strength;
            lastHillSize = relief.HillSize;
            lastMesh = ground.sharedMesh;
            ClearTiles();
            needsTiles = true;
        }

        if (relief.Strength <= .12f)
            return groundChanged;

        var center = new Vector2Int(Mathf.FloorToInt(position.x / TileSize), Mathf.FloorToInt(position.z / TileSize));
        if (center != previousCenter || previousDistance != drawDistance)
        {
            previousCenter = center;
            previousDistance = drawDistance;
            needsTiles = true;
        }
        Bounds bounds = ground.bounds;
        bool changed = groundChanged;
        if (needsTiles)
        {
            RebuildTileQueue(position, center, bounds);
            needsTiles = false;
            changed = true;
        }

        return AdvanceTile(bounds, start, end) || changed;
    }

    private void RebuildTileQueue(Vector3 position, Vector2Int center, Bounds bounds)
    {
        int radius = Mathf.CeilToInt(drawDistance / TileSize);
        float limit = drawDistance + TileSize;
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
            if (!tiles.ContainsKey(key) && DistanceSquared(key, position) < limit * limit)
                visible.Add(key);
        }

        expired.Clear();
        float unload = limit + TileSize;
        foreach (var pair in tiles)
            if (DistanceSquared(pair.Key, position) > unload * unload)
                expired.Add(pair.Key);
        foreach (var key in expired)
        {
            ReleaseTile(tiles[key]);
            tiles.Remove(key);
        }

        if (tileBuild != null && DistanceSquared(buildingKey, position) > unload * unload)
            CancelTile();

        visible.Sort((a, b) => DistanceSquared(a, position).CompareTo(DistanceSquared(b, position)));
        nextTile = 0;
    }

    private bool AdvanceTile(Bounds bounds, float lower, float upper)
    {
        if (tileBuild == null)
        {
            while (nextTile < visible.Count && tiles.ContainsKey(visible[nextTile]))
                nextTile++;
            if (nextTile == visible.Count)
                return false;

            buildingKey = visible[nextTile++];
            tileBuild = BuildTile(buildingKey, bounds, lower, upper);
        }

        using var sample = StreamTile.Auto();
        long until = Stopwatch.GetTimestamp() + BuildBudget;
        do
        {
            if (!tileBuild.MoveNext())
            {
                tiles.Add(buildingKey, builtTile);
                builtTile = null;
                CancelTile();
                return true;
            }

            // The final yield leaves mesh creation and upload for a separate update.
            if (tileBuild.Current is bool)
                break;
        } while (Stopwatch.GetTimestamp() < until);
        return false;
    }

    private void CancelTile()
    {
        (tileBuild as System.IDisposable)?.Dispose();
        tileBuild = null;
    }

    private static float DistanceSquared(Vector2Int tile, Vector3 position)
    {
        float x = (tile.x + .5f) * TileSize - position.x;
        float z = (tile.y + .5f) * TileSize - position.z;
        return x * x + z * z;
    }

    private IEnumerator BuildTile(Vector2Int key, Bounds groundBounds, float lower, float upper)
    {
        var random = new System.Random(unchecked(key.x * 73856093 ^ key.y * 19349663 ^ 392419));
        float Random01() => (float)random.NextDouble();

        var origin = new Vector3(key.x * TileSize, 0f, key.y * TileSize);
        float rayHeight = groundBounds.max.y + .5f;
        float rayLength = groundBounds.size.y + 1f;
        float spacingX = (float)TileSize / SamplesX;
        float spacingZ = (float)TileSize / SamplesZ;
        vertices.Clear();
        normals.Clear();
        tangents.Clear();
        uv.Clear();
        triangles.Clear();

        for (int z = 0; z < SamplesZ; z++)
        {
            for (int x = 0; x < SamplesX; x++)
            {
                var from = origin + new Vector3((x + Random01()) * spacingX, rayHeight, (z + Random01()) * spacingZ);
                if (!ground.Raycast(new Ray(from, Vector3.down), out RaycastHit hit, rayLength))
                    continue;

                float green = Mathf.InverseLerp(lower, upper, hit.point.y);
                float coverage = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.42f, .9f, green));
                coverage *= Mathf.InverseLerp(.72f, .9f, hit.normal.y);
                if (Random01() >= coverage || IsObstructed(hit.point))
                    continue;

                Vector3 root = hit.point - origin - Vector3.up * .017f;
                float clumpHeight = Mathf.Lerp(.26f, .79f, Random01()) * Mathf.Lerp(.69f, 1f, coverage);
                float azimuth = Random01() * Mathf.PI * 2f;
                int bladeCount = Random01() > .57f ? 3 : 2;

                for (int blade = 0; blade < bladeCount; blade++)
                {
                    float angle = azimuth + blade * 2.39996f + Random01() * .55f;
                    var wide = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                    var lean = new Vector3(-wide.z, 0f, wide.x);
                    Vector3 basePoint = root + wide * Mathf.Lerp(-.047f, .047f, Random01());
                    float height = clumpHeight * Mathf.Lerp(.55f, 1.04f, Random01());
                    float halfWidth = Mathf.Lerp(.024f, .054f, Random01());
                    float arc = Mathf.Lerp(.08f, .44f, Random01()) * height;
                    float tone = Random01();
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

                    for (int ring = 0; ring < 3; ring++)
                    {
                        float t = ring * .36f;
                        float width = halfWidth * (ring == 0 ? .78f : ring == 1 ? 1f : .57f);
                        Vector3 bend = basePoint + Vector3.up * (height * t) + lean * (arc * t * t);
                        Point(bend - wide * width, t);
                        Point(bend + wide * width, t);
                    }
                    Point(basePoint + Vector3.up * height + lean * arc, 1f);
                    for (int ring = 0; ring < 2; ring++)
                    {
                        int i = first + ring * 2;
                        triangles.Add(i); triangles.Add(i + 1); triangles.Add(i + 2);
                        triangles.Add(i + 1); triangles.Add(i + 3); triangles.Add(i + 2);
                    }
                    triangles.Add(first + 4); triangles.Add(first + 5); triangles.Add(first + 6);
                }
            }
            yield return null;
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
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateBounds();
        Bounds meshBounds = mesh.bounds;
        meshBounds.Expand(1.7f);
        mesh.bounds = meshBounds;
        mesh.UploadMeshData(true);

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
        builtTile = tile;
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
        nextTile = 0;
        foreach (var tile in tiles.Values)
            ReleaseTile(tile);
        tiles.Clear();
    }

    private static void ReleaseTile(GameObject tile)
    {
        if (!tile)
            return;
        Mesh mesh = tile.GetComponent<MeshFilter>().sharedMesh;
        if (Application.isPlaying)
        {
            Destroy(tile);
            Destroy(mesh);
        }
        else
        {
            DestroyImmediate(tile);
            DestroyImmediate(mesh);
        }
    }
}

