using System;
using System.Collections.Generic;
using UnityEngine;

[PreferBinarySerialization]
public sealed class QinglongGrassTileSet : ScriptableObject
{
    [Serializable]
    public struct Clump
    {
        public Vector3 root;
        public float coverage;
        public int seed;
    }

    [Serializable]
    public struct Tile
    {
        public Vector2Int key;
        public Clump[] clumps;
    }

    [SerializeField] private Tile[] tiles;
    public IReadOnlyList<Tile> Tiles => tiles;
    public Mesh groundMesh;
    public int tileSize;
    public Matrix4x4 groundTransform;
    public float hillStrength, hillSize;
#if UNITY_EDITOR
    public void SetTiles(Tile[] value) => tiles = value;
#endif
}
