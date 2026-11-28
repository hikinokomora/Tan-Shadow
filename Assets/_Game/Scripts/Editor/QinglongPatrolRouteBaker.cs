using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TanShadow.Spring;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace TanShadow.EditorTools
{
    public static class QinglongPatrolRouteBaker
    {
        const float SampleStep = 1.25f, LaneStep = .8f;
        const int LaneHalfCount = 24, Lanes = LaneHalfCount * 2 + 1;
        const float RoofStep = .7f, RoofHalfWidth = 12.6f;
        static readonly Collider[] overlap = new Collider[32];
        static readonly RaycastHit[] sweep = new RaycastHit[32];
        delegate bool MeshRay(Ray ray, Mesh mesh, Matrix4x4 transform, out RaycastHit hit);

        [MenuItem("Tools/Tan Shadow/Spring/Bake Qinglong Patrol")]
        public static void BakeActive()
        {
            var route = UnityEngine.Object.FindFirstObjectByType<QinglongPatrolRoute>();
            if (!route) throw new InvalidOperationException("Qinglong patrol route is missing from the active scene.");
            Debug.Log(Bake(route), route);
        }

        public static string Bake(QinglongPatrolRoute route)
        {
            if (!route.referencePath || !route.ground || !route.pearl || !route.shelterMarkers ||
                route.turnMarkers == null || route.turnMarkers.Length != 2 || route.turnMarkers.Any(t => !t) ||
                route.departureMarkers == null || route.departureMarkers.Length == 0 || route.departureMarkers.Any(t => !t))
                throw new InvalidOperationException("Assign the route, ground, pearl, two yellow markers and the red markers.");

            Physics.SyncTransforms();
            var guide = route.referencePath.Cast<Transform>().OrderBy(QinglongDragon.WaypointOrder).Select(t => t.position).ToArray();
            var guideDistance = Distances(guide, true);
            Vector3 start = route.turnMarkers[0].position;
            var ball = route.pearl.GetComponent<SphereCollider>();
            if (!ball) throw new InvalidOperationException("The pearl needs a SphereCollider to bake its clearance.");
            float radius = ball.bounds.extents.x;
            float first = Closest(guide, guideDistance, start);
            float last = Closest(guide, guideDistance, route.turnMarkers[1].position);
            if (last <= first) throw new InvalidOperationException("The second yellow marker must follow the first.");
            var centers = BuildFloorPath(guide, guideDistance, first, last, start, route.ground, ball, radius);
            var distance = Distances(centers, false);
            var checkpoints = new float[route.departureMarkers.Length + 2];
            checkpoints[^1] = distance[^1];
            for (int i = 0; i < route.departureMarkers.Length; i++)
                checkpoints[i + 1] = Closest(centers, distance, route.departureMarkers[i].position);
            for (int i = 1; i < checkpoints.Length; i++)
                if (checkpoints[i] - checkpoints[i - 1] < 22f)
                    throw new InvalidOperationException("Yellow and red markers must follow the canyon, with room to roll between them.");

            var crests = checkpoints.Select(station => Crest(centers, distance, station)).ToArray();
            var dragon = UnityEngine.Object.FindFirstObjectByType<QinglongDragon>();
            float height = dragon ? dragon.patrolHeight : 20f;
            var clearance = BakeFlightClearance(centers, distance, height);
            var ceiling = BakeFlightCeiling(centers, distance);
            var departures = new float[checkpoints.Length];
            float span = dragon ? Mathf.Max(22f, dragon.transform.lossyScale.x * 1.185f) : 22f;
            for (int i = 1; i < departures.Length - 1; i++)
                departures[i] = BakeDeparture(centers, distance, ceiling, route.ground, checkpoints[i], height, ref crests[i], span);
            var shelters = BakeShelters(route.shelterMarkers, route.ground);
            Undo.RecordObject(route, "Bake Qinglong patrol");
            route.SetBakedPath(centers, checkpoints, crests, clearance, ceiling, departures, shelters);
            EditorUtility.SetDirty(route);
            EditorSceneManager.MarkSceneDirty(route.gameObject.scene);
            return $"Qinglong patrol: {centers.Length} samples, {distance[^1]:F1} m. Stations [{string.Join(", ", checkpoints.Select(s => s.ToString("F1")))}]. Rim [{string.Join(", ", crests.Select(s => s.ToString("F1")))}]. Shelter bindings {shelters.Count(s => s.roofWidth > 0 || s.stone)}/{shelters.Length}.";
        }

        static Vector3 FlatForward(Vector3[] points, float[] distance, float station)
        {
            Vector3 v = Sample(points, distance, station + 2.5f) - Sample(points, distance, station - 2.5f);
            v.y = 0f;
            return v.normalized;
        }

        static Vector2[] BakeFlightClearance(Vector3[] points, float[] distance, float height)
        {
            var measured = new Vector2[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                Vector3 side = Vector3.Cross(Vector3.up, FlatForward(points, distance, distance[i]));
                for (int offset = -11; offset <= 11; offset += 11)
                {
                    Vector3 origin = points[i] + Vector3.up * (height + offset);
                    Vector2 room = new(FlightRoom(origin, -side), FlightRoom(origin, side));
                    measured[i] = offset == -11 ? room : Vector2.Min(measured[i], room);
                }
            }
            var safe = new Vector2[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                safe[i] = measured[i];
                for (int j = Mathf.Max(i - 5, 0); j < Mathf.Min(i + 6, points.Length); j++)
                    safe[i] = Vector2.Min(safe[i], measured[j] + Vector2.one * (Mathf.Abs(i - j) * .64f));
            }
            return safe;
        }

        static float[] BakeFlightCeiling(Vector3[] points, float[] distance)
        {
            var rim = new float[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                Vector3 p = points[i];
                Vector3 side = Vector3.Cross(Vector3.up, FlatForward(points, distance, distance[i]));
                float left = 0f, right = 0f;
                for (float y = 20f; y <= 92f; y += 2f)
                {
                    Vector3 origin = new(p.x, y, p.z);
                    if (Physics.Raycast(origin, -side, 53f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) left = y;
                    if (Physics.Raycast(origin, side, 53f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) right = y;
                }
                rim[i] = Mathf.Max(p.y + 18f, Mathf.Min(left, right) - 9f);
            }
            var result = new float[rim.Length];
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = rim[i];
                for (int j = Mathf.Max(0, i - 7); j <= Mathf.Min(rim.Length - 1, i + 7); j++)
                    result[i] = Mathf.Min(result[i], rim[j] + Mathf.Abs(distance[j] - distance[i]) * .37f);
            }
            return result;
        }

        static float FlightRoom(Vector3 origin, Vector3 direction) => Physics.SphereCast(origin, 3.8f, direction,
            out var hit, 13f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ? Mathf.Max(0f, hit.distance - 1.8f) : 11f;

        static float BakeDeparture(Vector3[] points, float[] distance, float[] ceiling, Collider floor, float station, float height, ref float crest, float span)
        {
            Vector3 FlightCenter(float s)
            {
                var p = Sample(points, distance, s);
                int index = Array.BinarySearch(distance, s);
                if (index < 0) index = Mathf.Clamp(~index, 1, ceiling.Length - 1);
                p.y = Mathf.Min(p.y + height, ceiling[index] - 4f);
                return p;
            }
            Vector3 start = FlightCenter(station);
            Vector3 forward = FlatForward(points, distance, station);
            Vector3 side = Vector3.Cross(Vector3.up, forward);
            var eyes = new List<Vector3>();
            for (int k = -2; k <= 2; k++)
            for (int lane = -1; lane <= 1; lane++)
            {
                Vector3 spot = Sample(points, distance, station + k * 8f) + side * (lane * 6f);
                if (floor.Raycast(new Ray(spot + Vector3.up * 35f, Vector3.down), out var ground, 75f))
                {
                    Vector3 eye = ground.point + Vector3.up * 1.7f;
                    if (!Physics.CheckSphere(eye, .25f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) eyes.Add(eye);
                }
            }

            float bestOffset = 0f, bestScore = float.NegativeInfinity, bestCrest = crest;
            int liftAttempts = span > 30f ? 3 : 0;
            for (int sign = -1; sign <= 1; sign += 2)
            {
                float wall = Physics.Raycast(start, side * sign, out var hit, 90f, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore) ? hit.distance : 24f;
                for (float width = Mathf.Max(30f, wall + 9f); width <= 86f; width += 4f)
                for (int lift = 0; lift <= liftAttempts; lift++)
                {
                    float offset = width * sign;
                    float candidateCrest = crest + lift * 5f;
                    int blocked = 0;
                    float score = -width * .035f - lift * 4f;
                    for (int direction = -1; direction <= 1; direction += 2)
                    {
                        Vector3 Arc(float t) => QinglongPatrolRoute.DepartureArc(start, forward, candidateCrest, offset, direction, t, span);
                        float runway = Mathf.Clamp(station - direction * (span / .74f + 7f), 5f, distance[^1] - 5f);
                        var entry = FlightCenter(runway) - Vector3.up * 13f;
                        var end = Arc(.65f);
                        var heading = (end - Arc(.64f)).normalized;
                        var landingDirection = FlatForward(points, distance, runway) * direction;
                        for (int i = 1; i <= 32; i++)
                        {
                            float t = i / 40f;
                            Vector3 point = t <= .65f ? Arc(t) : QinglongPatrolRoute.BlendReentry(end, heading, entry, landingDirection, (t - .65f) / .15f);
                            if (Physics.CheckSphere(point, span > 30f ? 6.5f : 2.6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) blocked++;
                            if (i < 15 || i > 25 || i % 2 != 0) continue;
                            foreach (Vector3 eye in eyes)
                            {
                                Vector3 sight = point - eye;
                                if (Physics.Raycast(eye, sight.normalized, sight.magnitude, Physics.DefaultRaycastLayers,
                                    QueryTriggerInteraction.Ignore)) score += 1f;
                            }
                        }
                    }
                    score -= blocked * 50f;
                    if (score <= bestScore) continue;
                    bestScore = score;
                    bestOffset = offset;
                    bestCrest = candidateCrest;
                }
            }
            if (bestOffset == 0f) throw new InvalidOperationException($"No departure clearance at station {station:F1}.");
            crest = bestCrest;
            return bestOffset;
        }

        static Vector3[] BuildFloorPath(Vector3[] guide, float[] guideDistance, float start, float end, Vector3 initial,
            Collider floor, Collider pearl, float radius)
        {
            int rows = Mathf.CeilToInt((end - start) / SampleStep) + 1;
            var positions = new Vector3[rows, Lanes];
            var previous = new int[rows, Lanes];
            var scores = new float[rows, Lanes];
            float clearance = radius + .16f;
            Vector3 offset = initial - Sample(guide, guideDistance, start);
            offset.y = 0f;
            for (int row = 0; row < rows; row++)
            {
                float station = Mathf.Lerp(start, end, row / (float)(rows - 1));
                Vector3 center = Sample(guide, guideDistance, station) + offset * (1f - Mathf.SmoothStep(0f, 1f, (station - start) / 16f));
                Vector3 forward = Sample(guide, guideDistance, station + 4f) - Sample(guide, guideDistance, station - 4f);
                Vector3 side = Vector3.Cross(Vector3.up, forward).normalized;
                float best = float.PositiveInfinity;
                for (int lane = 0; lane < Lanes; lane++)
                {
                    scores[row, lane] = float.PositiveInfinity;
                    int signedLane = lane - LaneHalfCount;
                    if (row == 0 && signedLane != 0) continue;
                    Vector3 p = center + side * (signedLane * LaneStep);
                    if (!FloorCenter(p, floor, radius, out p) || !ClearAt(p, floor, pearl, clearance)) continue;
                    positions[row, lane] = p;
                    if (row == 0) { scores[row, lane] = best = 0f; continue; }
                    for (int k = Mathf.Max(0, lane - 3); k <= Mathf.Min(Lanes - 1, lane + 3); k++)
                    {
                        float before = scores[row - 1, k];
                        if (float.IsPositiveInfinity(before)) continue;
                        Vector3 prior = positions[row - 1, k];
                        float lateral = (lane - k) * LaneStep;
                        float y = Mathf.Abs(p.y - prior.y);
                        float score = before + .025f * signedLane * signedLane + .7f * lateral * lateral + 3f * y * y;
                        if (score >= scores[row, lane] || y > .95f || !ClearBetween(prior, p, floor, pearl, clearance)) continue;
                        scores[row, lane] = score;
                        previous[row, lane] = k;
                    }
                    best = Mathf.Min(best, scores[row, lane]);
                }
                if (float.IsPositiveInfinity(best))
                    throw new InvalidOperationException($"The pearl corridor is blocked near {center:F2} (sample {row}, guide station {station:F1}).");
            }

            int choice = 0;
            for (int lane = 1; lane < Lanes; lane++)
                if (scores[rows - 1, lane] < scores[rows - 1, choice]) choice = lane;
            var result = new Vector3[rows];
            for (int row = rows - 1; row >= 0; row--)
            {
                result[row] = positions[row, choice];
                choice = previous[row, choice];
            }
            for (int pass = 0; pass < 7; pass++)
            for (int i = 1; i < rows - 1; i++)
            {
                Vector3 proposal = Vector3.Lerp(result[i], (result[i - 1] + result[i + 1]) * .5f, .55f);
                if (FloorCenter(proposal, floor, radius, out proposal) && ClearAt(proposal, floor, pearl, clearance) &&
                    ClearBetween(result[i - 1], proposal, floor, pearl, clearance) &&
                    ClearBetween(proposal, result[i + 1], floor, pearl, clearance))
                    result[i] = proposal;
            }
            return result;
        }

        static bool FloorCenter(Vector3 p, Collider floor, float radius, out Vector3 center)
        {
            center = p;
            if (!floor.Raycast(new Ray(new Vector3(p.x, 60f, p.z), Vector3.down), out var hit, 100f) || hit.normal.y < .55f)
                return false;
            center.y = hit.point.y + radius + .035f;
            return true;
        }

        static bool ClearAt(Vector3 p, Collider floor, Collider pearl, float radius)
        {
            int count = Physics.OverlapSphereNonAlloc(p + Vector3.up * .08f, radius, overlap,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
                if (IsObstacle(overlap[i], floor, pearl)) return false;
            return true;
        }

        static bool ClearBetween(Vector3 a, Vector3 b, Collider floor, Collider pearl, float radius)
        {
            Vector3 delta = b - a;
            if (delta.sqrMagnitude < .0001f) return true;
            int count = Physics.SphereCastNonAlloc(a + Vector3.up * .08f, radius, delta.normalized, sweep, delta.magnitude,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
                if (IsObstacle(sweep[i].collider, floor, pearl)) return false;
            return true;
        }

        static bool IsObstacle(Collider col, Collider floor, Collider pearl) =>
            col && col != floor && col != pearl && !(col is CharacterController);

        static float[] Distances(Vector3[] positions, bool horizontal)
        {
            var distance = new float[positions.Length];
            for (int i = 1; i < positions.Length; i++)
            {
                Vector3 d = positions[i] - positions[i - 1];
                if (horizontal) d.y = 0f;
                distance[i] = distance[i - 1] + d.magnitude;
            }
            return distance;
        }

        static Vector3 Sample(Vector3[] points, float[] distance, float station)
        {
            int index = Array.BinarySearch(distance, Mathf.Clamp(station, 0f, distance[^1]));
            if (index >= 0) return points[index];
            index = ~index;
            return Vector3.Lerp(points[index - 1], points[index], Mathf.InverseLerp(distance[index - 1], distance[index], station));
        }

        static float Closest(Vector3[] points, float[] distance, Vector3 point)
        {
            float best = float.PositiveInfinity, station = 0f;
            for (int i = 1; i < points.Length; i++)
            {
                Vector3 to = point - points[i - 1], delta = points[i] - points[i - 1];
                to.y = delta.y = 0f;
                float t = Mathf.Clamp01(Vector3.Dot(to, delta) / Mathf.Max(.0001f, delta.sqrMagnitude));
                float sqr = (to - delta * t).sqrMagnitude;
                if (sqr >= best) continue;
                best = sqr;
                station = Mathf.Lerp(distance[i - 1], distance[i], t);
            }
            return station;
        }

        static float Crest(Vector3[] points, float[] distance, float station)
        {
            float top = 0f;
            for (int i = -1; i <= 1; i++)
            {
                float s = station + i * 10f;
                Vector3 p = Sample(points, distance, s);
                Vector3 side = Vector3.Cross(Vector3.up, Sample(points, distance, s + 5f) - Sample(points, distance, s - 5f)).normalized;
                top = Mathf.Max(top, p.y + 29f);
                for (float y = p.y + 18f; y < p.y + 105f; y += 2f)
                {
                    Vector3 origin = new Vector3(p.x, y, p.z);
                    if (Physics.Raycast(origin, side, 55f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ||
                        Physics.Raycast(origin, -side, 55f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                        top = Mathf.Max(top, y + 2f);
                }
            }
            return top;
        }

        static QinglongPatrolRoute.Shelter[] BakeShelters(Transform group, Collider floor)
        {
            var method = typeof(HandleUtility).GetMethod("IntersectRayMesh", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            var meshCast = (MeshRay)method.CreateDelegate(typeof(MeshRay));
            var roofs = UnityEngine.Object.FindObjectsByType<MeshFilter>(FindObjectsSortMode.None)
                .Where(m => m.sharedMesh && m.TryGetComponent<MeshRenderer>(out var r) && r.enabled &&
                    (m.name.Contains("Beach_Rock_Formation") || m.name.StartsWith("Icelandic_Rock_taclb"))).ToArray();
            var result = new List<QinglongPatrolRoute.Shelter>();
            foreach (Transform marker in group)
            {
                if (marker.name.StartsWith("HideUnder", StringComparison.Ordinal)) result.Add(BakeRoof(marker, roofs, meshCast));
                else if (marker.name.StartsWith("HideStone", StringComparison.Ordinal)) result.Add(BindStone(marker, floor));
            }
            return result.ToArray();
        }

        static QinglongPatrolRoute.Shelter BindStone(Transform marker, Collider floor)
        {
            int count = Physics.OverlapSphereNonAlloc(marker.position, 3f, overlap, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            Collider rock = null;
            float best = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                var col = overlap[i];
                if (col == floor || !col.TryGetComponent<Renderer>(out var renderer) || !renderer.enabled) continue;
                float score = (col.bounds.center - marker.position).sqrMagnitude;
                if (score >= best) continue;
                best = score;
                rock = col;
            }
            if (!rock) throw new InvalidOperationException("No boulder collider found at " + marker.name);
            return new QinglongPatrolRoute.Shelter { anchor = marker, stone = rock };
        }

        static QinglongPatrolRoute.Shelter BakeRoof(Transform marker, MeshFilter[] possible, MeshRay cast)
        {
            Vector3 center = marker.position;
            var matches = new List<(MeshFilter mesh, float score)>();
            foreach (var mesh in possible)
            {
                if (mesh.GetComponent<Renderer>().bounds.SqrDistance(center) > 61f) continue;
                float best = float.PositiveInfinity;
                for (int x = -2; x <= 2; x++)
                for (int z = -2; z <= 2; z++)
                {
                    var ray = new Ray(center + new Vector3(x * 1.25f, 23f, z * 1.25f), Vector3.down);
                    if (!cast(ray, mesh.sharedMesh, mesh.transform.localToWorldMatrix, out var hit)) continue;
                    best = Mathf.Min(best, Mathf.Abs(hit.point.y - center.y) + .35f * (Mathf.Abs(x) + Mathf.Abs(z)));
                }
                if (best < 4.5f) matches.Add((mesh, best));
            }
            if (matches.Count == 0) throw new InvalidOperationException("No overhang mesh found at " + marker.name);

            string family = matches.OrderBy(m => m.score).First().mesh.name.Split(' ')[0];
            var parts = matches.Where(m => m.mesh.name.Split(' ')[0] == family).Select(m => m.mesh).ToArray();
            int width = Mathf.RoundToInt(2 * RoofHalfWidth / RoofStep) + 1;
            Vector2 origin = new Vector2(center.x - RoofHalfWidth, center.z - RoofHalfWidth);
            var heights = new float[width * width];
            for (int z = 0; z < width; z++)
            for (int x = 0; x < width; x++)
            {
                var p = new Vector3(origin.x + x * RoofStep, center.y + 20f, origin.y + z * RoofStep);
                foreach (var m in parts)
                    if (cast(new Ray(p, Vector3.down), m.sharedMesh, m.transform.localToWorldMatrix, out var hit) &&
                        Mathf.Abs(hit.point.y - center.y) < 12f)
                        heights[z * width + x] = Mathf.Max(heights[z * width + x], hit.point.y);
            }
            return new QinglongPatrolRoute.Shelter
            {
                anchor = marker, roofOrigin = origin, roofStep = RoofStep, roofWidth = width, roofHeights = heights
            };
        }
    }
}
