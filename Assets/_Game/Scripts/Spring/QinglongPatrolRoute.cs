using System;
using UnityEngine;

namespace TanShadow.Spring
{
    public sealed class QinglongPatrolRoute : MonoBehaviour
    {
        [Serializable]
        public struct Shelter
        {
            public Transform anchor;
            public Collider stone;
            public Vector2 roofOrigin;
            public int roofWidth;
            public float roofStep;
            public float[] roofHeights;

            public bool UnderRoof(Vector3 eye)
            {
                if (roofWidth == 0) return false;
                int x = Mathf.RoundToInt((eye.x - roofOrigin.x) / roofStep);
                int z = Mathf.RoundToInt((eye.z - roofOrigin.y) / roofStep);
                if (x < 0 || x >= roofWidth || z < 0 || z >= roofHeights.Length / roofWidth) return false;
                float height = roofHeights[z * roofWidth + x];
                return height > eye.y + .2f && height < eye.y + 18f;
            }

            public bool BehindStone(Vector3 eye, Vector3 head)
            {
                if (!stone || !stone.enabled) return false;
                Vector3 toward = Vector3.ProjectOnPlane(head - eye, Vector3.up);
                float length = Mathf.Min(toward.magnitude, 11f);
                return length > .05f && stone.Raycast(new Ray(eye, toward.normalized), out _, length);
            }
        }

        public Transform[] turnMarkers;
        public Transform[] departureMarkers;
        public Transform shelterMarkers;
        public Transform referencePath;
        public Collider ground;
        public Transform pearl;

        [SerializeField, HideInInspector] Vector3[] pearlCenters;
        [SerializeField, HideInInspector] float[] distance;
        [SerializeField, HideInInspector] float[] checkpoints;
        [SerializeField, HideInInspector] float[] crests;
        [SerializeField, HideInInspector] Vector2[] flightClearance;
        [SerializeField, HideInInspector] float[] flightCeiling;
        [SerializeField, HideInInspector] float[] departureOffsets;
        [SerializeField, HideInInspector] Shelter[] shelters;

        public bool Ready => pearlCenters != null && pearlCenters.Length > 1 && distance?.Length == pearlCenters.Length &&
            checkpoints != null && checkpoints.Length > 2 && crests?.Length == checkpoints.Length;
        public float Length => Ready ? distance[^1] : 0f;
        public int CheckpointCount => checkpoints.Length;
        public float Checkpoint(int i) => checkpoints[i];
        public float Crest(int i) => crests[i];
        public float DepartureOffset(int i) => departureOffsets?.Length == checkpoints.Length ? departureOffsets[i] : 32f;

        public static Vector3 DepartureArc(Vector3 start, Vector3 forward, float crest, float offset, int direction, float t, float span = 22f)
        {
            float outside = Ease((t - .11f) / .23f) * Ease((.89f - t) / .23f);
            bool largeDragon = span > 30f;
            float rise = Ease(t / (largeDragon ? .19f : .27f)) * Ease((1f - t) / (largeDragon ? .23f : .27f));
            float along = Mathf.Sin(2f * Mathf.PI * t) * Mathf.Lerp(3f, span, outside);
            Vector3 side = Vector3.Cross(Vector3.up, forward);
            Vector3 point = start + forward * (direction * along) + side * (offset * outside);
            point.y = Mathf.Lerp(start.y, crest + (largeDragon ? 24f : 7f), rise);
            return point;
        }

        public static Vector3 BlendReentry(Vector3 from, Vector3 fromDirection, Vector3 entry, Vector3 entryForward, float t)
        {
            float u = 1f - t;
            Vector3 b = from + fromDirection * 23f;
            Vector3 c = entry - entryForward * 18f + Vector3.up * 16f;
            return u * u * u * from + 3f * u * u * t * b + 3f * u * t * t * c + t * t * t * entry;
        }

        static float Ease(float value)
        {
            float t = Mathf.Clamp01(value);
            return t * t * t * (t * (6f * t - 15f) + 10f);
        }
        public int ShelterCount => shelters?.Length ?? 0;
        public Shelter GetShelter(int index) => shelters[index];

        public Vector3 PearlAt(float station)
        {
            station = Mathf.Clamp(station, 0f, Length);
            int i = Array.BinarySearch(distance, station);
            if (i >= 0) return pearlCenters[i];
            i = ~i;
            return Vector3.Lerp(pearlCenters[i - 1], pearlCenters[i], Mathf.InverseLerp(distance[i - 1], distance[i], station));
        }

        public Vector3 Forward(float station)
        {
            Vector3 tangent = PearlAt(station + 2.5f) - PearlAt(station - 2.5f);
            tangent.y = 0f;
            return tangent.normalized;
        }

        public Vector2 FlightClearance(float station)
        {
            if (flightClearance?.Length != distance.Length) return Vector2.zero;
            station = Mathf.Clamp(station, 0f, Length);
            int i = Array.BinarySearch(distance, station);
            if (i >= 0) return flightClearance[i];
            i = ~i;
            return Vector2.Lerp(flightClearance[i - 1], flightClearance[i], Mathf.InverseLerp(distance[i - 1], distance[i], station));
        }

        public float FlightCeiling(float station)
        {
            if (flightCeiling?.Length != distance.Length) return 42f;
            station = Mathf.Clamp(station, 0f, Length);
            int i = Array.BinarySearch(distance, station);
            if (i >= 0) return flightCeiling[i];
            i = ~i;
            return Mathf.Lerp(flightCeiling[i - 1], flightCeiling[i], Mathf.InverseLerp(distance[i - 1], distance[i], station));
        }

        public float NearestStation(Vector3 point)
        {
            float best = float.PositiveInfinity, result = 0f;
            point.y = 0f;
            for (int i = 1; i < pearlCenters.Length; i++)
            {
                Vector3 start = pearlCenters[i - 1], finish = pearlCenters[i];
                start.y = finish.y = 0f;
                Vector3 segment = finish - start;
                float t = Mathf.Clamp01(Vector3.Dot(point - start, segment) / Mathf.Max(.0001f, segment.sqrMagnitude));
                float delta = (point - start - segment * t).sqrMagnitude;
                if (delta >= best) continue;
                best = delta;
                result = Mathf.Lerp(distance[i - 1], distance[i], t);
            }
            return result;
        }

#if UNITY_EDITOR
        public void SetBakedPath(Vector3[] centers, float[] boundaries, float[] rim, Vector2[] clearance, float[] ceiling, float[] exits, Shelter[] cover)
        {
            pearlCenters = centers;
            distance = new float[centers.Length];
            for (int i = 1; i < centers.Length; i++)
                distance[i] = distance[i - 1] + Vector3.Distance(centers[i - 1], centers[i]);
            checkpoints = boundaries;
            crests = rim;
            flightClearance = clearance;
            flightCeiling = ceiling;
            departureOffsets = exits;
            shelters = cover;
        }
#endif

        void OnDrawGizmosSelected()
        {
            if (!Ready) return;
            Gizmos.color = new Color(1f, .8f, .2f);
            for (int i = 1; i < pearlCenters.Length; i++) Gizmos.DrawLine(pearlCenters[i - 1], pearlCenters[i]);
        }
    }
}
