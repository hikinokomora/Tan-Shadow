using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;

public sealed partial class QinglongHillGrass
{
    private const int InstanceBatchSize = 500;
    private const int InstanceTileLimit = 145;
    private const int InstanceBuildsPerFrame = 3;
    private const float NearDensity = 16f;
    private const float FarGeometry = 24f;
    private static readonly ProfilerMarker DrawGrass = new("Qinglong Grass Instances");

    private sealed class InstanceTile
    {
        public Bounds bounds;
        public Matrix4x4[] matrices;
    }

    private readonly Dictionary<Vector2Int, InstanceTile> instanceTiles = new();
    private readonly Queue<InstanceTile> instancePool = new();
    private readonly List<Vector2Int> evictInstances = new();
    private readonly Plane[] grassFrustum = new Plane[6];
    private Mesh clumpMesh;
    private Mesh distantClumpMesh;
    private Material instancedMaterial;

    private void RenderInstancedGrass(Camera view)
    {
        using var sample = DrawGrass.Auto();
        if (!clumpMesh)
        {
            clumpMesh = CreateClumpMesh(false);
            distantClumpMesh = CreateClumpMesh(true);
            instancedMaterial = new Material(grassMaterial) { enableInstancing = true, hideFlags = HideFlags.HideAndDontSave };
        }

        Vector3 cameraPosition = view.transform.position;
        GeometryUtility.CalculateFrustumPlanes(view, grassFrustum);
        int radius = Mathf.CeilToInt(drawDistance / TileSize);
        int centerX = Mathf.FloorToInt(cameraPosition.x / TileSize);
        int centerZ = Mathf.FloorToInt(cameraPosition.z / TileSize);
        float renderLimit = drawDistance + TileSize * .72f;
        float cacheLimit = renderLimit + TileSize * 2f;
        evictInstances.Clear();
        foreach (var entry in instanceTiles)
            if (DistanceSquared(entry.Key, cameraPosition) > cacheLimit * cacheLimit) evictInstances.Add(entry.Key);
        foreach (var key in evictInstances)
        {
            if (!instanceTiles.Remove(key, out var old)) continue;
            if (instancePool.Count < 32) instancePool.Enqueue(old);
        }

        int remainingBuilds = InstanceBuildsPerFrame;
        for (int z = centerZ - radius - 1; z <= centerZ + radius + 1; z++)
        for (int x = centerX - radius - 1; x <= centerX + radius + 1; x++)
        {
            var key = new Vector2Int(x, z);
            float distanceSquared = DistanceSquared(key, cameraPosition);
            if (distanceSquared > renderLimit * renderLimit || !bakedClumps.TryGetValue(key, out var clumps)) continue;
            float distance = Mathf.Sqrt(distanceSquared);
            var bounds = new Bounds(new Vector3((x + .5f) * TileSize, 2f, (z + .5f) * TileSize),
                new Vector3(TileSize + 1.7f, 8f, TileSize + 1.7f));
            if (!GeometryUtility.TestPlanesAABB(grassFrustum, bounds)) continue;

            if (!instanceTiles.TryGetValue(key, out var tile))
            {
                if (remainingBuilds == 0 || instanceTiles.Count >= InstanceTileLimit) continue;
                remainingBuilds--;
                tile = BuildInstanceTile(key, bounds, clumps);
                instanceTiles.Add(key, tile);
            }

            var parameters = new RenderParams(instancedMaterial)
            {
                camera = view,
                layer = gameObject.layer,
                worldBounds = tile.bounds,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = true,
                lightProbeUsage = LightProbeUsage.Off,
                reflectionProbeUsage = ReflectionProbeUsage.Off,
                motionVectorMode = MotionVectorGenerationMode.ForceNoMotion
            };
            // Keep dense, curved blades around the player and use the simpler mesh at distance.
            bool far = distance > FarGeometry;
            var mesh = far ? distantClumpMesh : clumpMesh;
            float density = Mathf.Lerp(1f, .38f, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(NearDensity, drawDistance, distance)));
            int count = Mathf.CeilToInt(clumps.Length * density);
            for (int offset = 0; offset < count; offset += InstanceBatchSize)
                Graphics.RenderMeshInstanced(parameters, mesh, 0, tile.matrices, Mathf.Min(InstanceBatchSize, count - offset), offset);
        }
    }

    private InstanceTile BuildInstanceTile(Vector2Int key, Bounds bounds, QinglongGrassTileSet.Clump[] clumps)
    {
        var tile = instancePool.Count > 0 ? instancePool.Dequeue() : new InstanceTile();
        tile.bounds = bounds;
        if (tile.matrices == null || tile.matrices.Length < clumps.Length)
            tile.matrices = new Matrix4x4[Mathf.NextPowerOfTwo(clumps.Length)];
        Vector3 origin = new(key.x * TileSize, 0f, key.y * TileSize);
        // A stride coprime with the count keeps a prefix evenly spread over the tile.
        int step = clumps.Length / 2 + 1;
        while (GreatestCommonDivisor(step, clumps.Length) != 1) step++;
        int index = 0;
        for (int i = 0; i < clumps.Length; i++)
        {
            var clump = clumps[index];
            uint seed = unchecked((uint)clump.seed);
            float height = Mathf.Lerp(.48f, 1.39f, Random01(ref seed)) * Mathf.Lerp(.69f, 1f, clump.coverage);
            float yaw = Random01(ref seed) * 360f;
            float sine = Mathf.Sin(yaw * Mathf.Deg2Rad);
            float cosine = Mathf.Cos(yaw * Mathf.Deg2Rad);
            Vector3 center = origin + clump.root;
            var matrix = Matrix4x4.identity;
            matrix.m00 = cosine;
            matrix.m02 = sine;
            matrix.m11 = height;
            matrix.m20 = -sine;
            matrix.m22 = cosine;
            matrix.SetColumn(3, new Vector4(center.x, center.y, center.z, 1f));
            tile.matrices[i] = matrix;
            index = (index + step) % clumps.Length;
        }
        return tile;
    }

    private static int GreatestCommonDivisor(int a, int b)
    {
        while (b != 0)
        {
            int remainder = a % b;
            a = b;
            b = remainder;
        }
        return a;
    }

    private Mesh CreateClumpMesh(bool distant)
    {
        vertices.Clear();
        normals.Clear();
        tangents.Clear();
        uv.Clear();
        triangles.Clear();
        AddClump(new QinglongGrassTileSet.Clump { coverage = 1f, seed = 18251391 }, .58f, 3);
        if (distant)
        {
            triangles.Clear();
            for (int i = 0; i < vertices.Count; i += 5)
            {
                triangles.Add(i);
                triangles.Add(i + 1);
                triangles.Add(i + 4);
            }
        }
        var mesh = new Mesh { name = "Qinglong grass clump", hideFlags = HideFlags.HideAndDontSave };
        mesh.SetVertices(vertices);
        mesh.SetNormals(normals);
        mesh.SetTangents(tangents);
        mesh.SetUVs(0, uv);
        mesh.SetTriangles(triangles, 0);
        mesh.UploadMeshData(true);
        return mesh;
    }

    private void ReleaseInstancing()
    {
        instanceTiles.Clear();
        instancePool.Clear();
        DestroyGrassMesh(clumpMesh);
        DestroyGrassMesh(distantClumpMesh);
        if (instancedMaterial)
        {
            if (Application.isPlaying) Destroy(instancedMaterial);
            else DestroyImmediate(instancedMaterial);
        }
        clumpMesh = null;
        distantClumpMesh = null;
        instancedMaterial = null;
    }
}
