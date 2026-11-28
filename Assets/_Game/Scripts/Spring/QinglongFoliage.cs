using System;
using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;

[DisallowMultipleComponent]
public sealed class QinglongFoliage : MonoBehaviour
{
    [Serializable]
    public sealed class Species
    {
        public string name;
        public GameObject[] variants;
    }

    private const float CellSize = 10f;
    private const float GrowthWidth = 9f;
    private const float ActivationMargin = 7f;
    private const float DeactivationMargin = 10f;
    private const int RendererChangesPerFrame = 96;
    private const float CellRefreshDistance = 1f;
    private static readonly ProfilerMarker UpdateVisibility = new("Qinglong Foliage Visibility");
    private static readonly int Visibility = Shader.PropertyToID("_QinglongFoliageVisibility");

    [SerializeField] private MeshCollider paintSurface;
    [SerializeField] private Transform instances;
    [SerializeField] private Species[] palette;
    [SerializeField, Min(15f)] private float viewDistance = 51f;

    private sealed class Cell
    {
        public readonly List<Renderer> renderers = new();
        public Bounds bounds;
        public bool targetHidden;
        public bool queued;
        public int nextRenderer;
    }

    private readonly Dictionary<Vector2Int, Cell> cells = new();
    private readonly Queue<Cell> pendingCells = new();
    private Camera viewCamera;
    private Vector2 previousView;
    private float previousRange;
    private bool hasView;

    public MeshCollider PaintSurface => paintSurface;
    public Transform Instances => instances;
    public Species[] Palette => palette;

    private void Start()
    {
        if (!instances)
            return;

        var renderers = new List<Renderer>(4);
        foreach (Transform plant in instances)
        {
            Vector3 position = plant.position;
            var key = new Vector2Int(Mathf.FloorToInt(position.x / CellSize), Mathf.FloorToInt(position.z / CellSize));
            if (!cells.TryGetValue(key, out Cell cell))
            {
                cell = new Cell { bounds = new Bounds(position, Vector3.zero) };
                cells.Add(key, cell);
            }

            cell.bounds.Encapsulate(position);
            plant.GetComponentsInChildren<Renderer>(true, renderers);
            foreach (Renderer renderer in renderers)
            {
                if (renderer.forceRenderingOff)
                    continue;

                cell.bounds.Encapsulate(renderer.bounds);
                cell.renderers.Add(renderer);
            }
        }
    }

    private void LateUpdate()
    {
        if (!viewCamera || !viewCamera.isActiveAndEnabled)
        {
            viewCamera = Camera.main;
            if (!viewCamera)
            {
                Shader.SetGlobalVector(Visibility, Vector4.zero);
                RestoreVisibility();
                return;
            }
        }

        Vector3 position = viewCamera.transform.position;
        Shader.SetGlobalVector(Visibility, new Vector4(position.x, position.z, viewDistance - GrowthWidth, viewDistance));
        using var sample = UpdateVisibility.Auto();
        var focus = new Vector2(position.x, position.z);
        if (!hasView || previousRange != viewDistance ||
            (focus - previousView).sqrMagnitude >= CellRefreshDistance * CellRefreshDistance)
        {
            UpdateCells(position);
            previousView = focus;
            previousRange = viewDistance;
            hasView = true;
        }

        ApplyPendingVisibility();
    }

    private void UpdateCells(Vector3 position)
    {
        foreach (Cell cell in cells.Values)
        {
            Vector3 closest = cell.bounds.ClosestPoint(position);
            float x = closest.x - position.x;
            float z = closest.z - position.z;
            float distanceSquared = x * x + z * z;
            float cutoff = viewDistance + (cell.targetHidden ? ActivationMargin : DeactivationMargin);
            bool hide = distanceSquared > cutoff * cutoff;
            if (cell.targetHidden != hide)
            {
                cell.targetHidden = hide;
                cell.nextRenderer = 0;
                if (!cell.queued)
                {
                    cell.queued = true;
                    pendingCells.Enqueue(cell);
                }
            }

            // A camera cut or teleport can skip the prefetch band.
            float immediateRadius = viewDistance + CellRefreshDistance;
            if (cell.queued && !hide && distanceSquared <= immediateRadius * immediateRadius)
                ApplyCell(cell, int.MaxValue);
        }
    }

    private void ApplyPendingVisibility()
    {
        int budget = RendererChangesPerFrame;
        while (pendingCells.Count > 0 && budget > 0)
        {
            Cell cell = pendingCells.Peek();
            budget -= ApplyCell(cell, budget);
            if (cell.nextRenderer < cell.renderers.Count)
                break;

            pendingCells.Dequeue();
            cell.queued = false;
        }
    }

    private static int ApplyCell(Cell cell, int budget)
    {
        int end = cell.nextRenderer + Mathf.Min(budget, cell.renderers.Count - cell.nextRenderer);
        int count = end - cell.nextRenderer;
        while (cell.nextRenderer < end)
        {
            Renderer renderer = cell.renderers[cell.nextRenderer++];
            if (renderer && renderer.forceRenderingOff != cell.targetHidden)
                renderer.forceRenderingOff = cell.targetHidden;
        }
        return count;
    }

    private void OnDisable()
    {
        Shader.SetGlobalVector(Visibility, Vector4.zero);
        RestoreVisibility();
    }

    private void RestoreVisibility()
    {
        pendingCells.Clear();
        hasView = false;
        foreach (Cell cell in cells.Values)
        {
            if (cell.targetHidden || cell.queued)
            {
                cell.targetHidden = false;
                cell.nextRenderer = 0;
                ApplyCell(cell, int.MaxValue);
            }
            cell.queued = false;
        }
    }
}
