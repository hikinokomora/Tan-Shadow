using System;
using UnityEngine;

namespace TanShadow.Spring
{
    public sealed partial class QinglongDragon
    {
        [Header("Маршрут весеннего испытания")]
        public QinglongPatrolRoute patrolRoute;
        public Transform encounterPlayer;
        [Min(10f)] public float patrolHeight = 20f;
        [Min(1f)] public float patrolRollSpeed = 5.7f;
        [SerializeField, Range(.15f, 1f)] float patrolPace = 1f;
        [SerializeField, Range(1f, 4f)] float patrolFlightMultiplier = 3f;

        const float DepartureDuration = 10f, TurnDuration = 4.2f;
        const float OpeningDuration = 13f, OpeningCircleEnd = .69f;
        float TurnClearance => Mathf.Max(3.1f, bodyLength * .105f);
        float TurnInset => TurnClearance + Mathf.Max(4.5f, bodyLength * .12f);
        float PatrolFlightPace => patrolPace * patrolFlightMultiplier;
        enum PatrolPhase { Opening, Leg, Departure, Turn }

        PatrolPhase patrolPhase;
        int checkpoint, departureSequence;
        float patrolStation, patrolTime, legStart, legEnd, pawStation;
        float windupDuration, followDuration, rollDuration, ballStart, ballEnd;
        Vector3 approachStart, approachFinish, contactHead, flightStartPosition;
        Vector3 nearGate, farGate, nearForward, farForward;
        Vector3 patrolTangent;
        Vector3 openingStart;
        float orbitRadius, orbitSign, orbitTurns;
        readonly Vector3[] priorSpineDirections = new Vector3[19];
        readonly Vector3[] priorSpineUps = new Vector3[20];
        bool hasSpineHistory;
        float spineDeltaTime;
        Quaternion flightStartRotation;
        bool patrolReady;
        Transform jaw;
        Quaternion jawRest;

        public bool InEncounterRetreat => patrolReady && scriptedMotion == ScriptedMotion.None && patrolPhase == PatrolPhase.Departure;
        public float ReturnSeconds => InEncounterRetreat ? DepartureDuration - patrolTime : 0f;
        public int DepartureSequence => departureSequence;
        public Vector3 HeadForward => spine != null && spine[0] ? spine[0].rotation * Quaternion.Inverse(boneOffset[0]) * Vector3.forward : transform.forward;

        void RememberEncounterStart()
        {
            flightStartPosition = transform.position;
            flightStartRotation = transform.rotation;
            foreach (var bone in GetComponentsInChildren<Transform>(true))
            {
                if (!bone.name.Equals("Jaw", StringComparison.OrdinalIgnoreCase) &&
                    !bone.name.EndsWith(":Jaw", StringComparison.OrdinalIgnoreCase)) continue;
                jaw = bone;
                jawRest = bone.localRotation;
                break;
            }
        }

        public void ResetForEncounter()
        {
            transform.SetPositionAndRotation(flightStartPosition, flightStartRotation);
            scriptedMotion = ScriptedMotion.None;
            clock = pearlYVel = 0f;
            pushCount = departureSequence = 0;
            rightPaw = true;
            lookQ = Quaternion.identity;
            if (jaw) jaw.localRotation = jawRest;
            if (animator && animator.runtimeAnimatorController)
            {
                animator.ResetTrigger(DashUpId);
                animator.ResetTrigger(DiveId);
                animator.ResetTrigger(PushRId);
                animator.ResetTrigger(PushLId);
                animator.Play(CalmState, 0, 0f);
            }
            FindPearl();
            StartPatrol();
        }

        void StartPatrol()
        {
            patrolReady = rigReady && pearlOk && patrolRoute.Ready;
            if (!patrolReady) return;
            track.Clear();
            hist.Clear();
            headU = speed = phase = 0f;
            hasSpineHistory = false;
            upCur = Vector3.up;
            amp = 1f;
            dir = 1;
            checkpoint = 0;
            nearGate = patrolRoute.PearlAt(0f);
            farGate = patrolRoute.PearlAt(patrolRoute.Length);
            nearForward = patrolRoute.Forward(0f);
            farForward = patrolRoute.Forward(patrolRoute.Length);
            pearlCs = 0f;
            MovePatrolPearl(0f, false);

            patrolStation = TurnInset;
            openingStart = FlightPoint(patrolStation);
            // Build the preceding aerial turn before the first pose, including the tail.
            for (int i = 0; i <= 170; i++)
                SeedPose(OpeningPoint((i / 170f - 1f) * OpeningCircleEnd), patrolStation);
            patrolTangent = TrackTangent(headU, 1.1f);
            speed = cruiseSpeed * PatrolFlightPace;
            patrolPhase = PatrolPhase.Opening;
            patrolTime = 0f;
            pushArmed = pushTriggered = pushDone = false;
            nextGlance = clock + glanceSeconds.x;
            Pose();
        }

        Vector3 OpeningPoint(float t)
        {
            if (t <= OpeningCircleEnd)
            {
                float angle = t * (2f * Mathf.PI / OpeningCircleEnd);
                float station = TurnInset + 25f * (1f - Mathf.Cos(angle));
                return InsideFlightPoint(station, -Mathf.Sin(angle) * .52f, 5f * (1f - Mathf.Cos(angle)) + 10f);
            }
            float approach = (t - OpeningCircleEnd) / (1f - OpeningCircleEnd);
            Vector3 forward = patrolRoute.Forward(TurnInset);
            Vector3 side = Vector3.Cross(Vector3.up, forward);
            Vector3 start = openingStart + Vector3.up * 10f;
            return CubicPatrol(start, start - side * 4f, openingStart - forward * 3f, openingStart, approach);
        }

        void SeedPose(Vector3 point, float station)
        {
            Append(ConfinePatrolPoint(point), station, cruiseSpeed);
            headU = track[^1].u;
            phase = headU * 2f * Mathf.PI / Wavelength(cruiseSpeed);
            hist.Add(new Hist { u = headU, phase = phase, amp = 1f, up = Vector3.up });
        }

        Vector3 FlightPoint(float station)
        {
            var p = patrolRoute.PearlAt(station);
            p.y = Mathf.Min(p.y + patrolHeight, patrolRoute.FlightCeiling(station) - 4f);
            return p;
        }

        Vector3 InsideFlightPoint(float station, float sideFraction, float heightDelta)
        {
            Vector3 point = FlightPoint(station);
            Vector2 width = patrolRoute.FlightClearance(station);
            float room = sideFraction < 0f ? width.x : width.y;
            Vector3 side = Vector3.Cross(Vector3.up, patrolRoute.Forward(station));
            point += side * (sideFraction * room * .69f);
            point.y = Mathf.Min(point.y + heightDelta, patrolRoute.FlightCeiling(station) - 2f);
            return point;
        }

        Vector3 CruisePoint(float station, float progress)
        {
            float orbitWeight = S5(progress / .22f) * S5((1f - progress) / .20f);
            float orbit = Mathf.Clamp01((progress - .23f) / .58f);
            // Ease both ends of the orbit and advance the center with the canyon.
            float angularProgress = orbit - Mathf.Sin(orbit * 2f * Mathf.PI) * (.72f / (2f * Mathf.PI));
            float angle = angularProgress * 2f * Mathf.PI * orbitTurns;
            float along = Mathf.Sin(angle) * orbitRadius * orbitWeight;
            float side = orbitSign * Mathf.Sin(angle * .88f) * orbitWeight;
            float lift = (1f - Mathf.Cos(angle)) * (5.5f + .9f * (checkpoint % 3)) * orbitWeight;
            return InsideFlightPoint(station + dir * along, side, lift);
        }

        static Vector3 CubicPatrol(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t)
        {
            float u = 1f - t;
            return u * u * u * a + 3f * u * u * t * b + 3f * u * t * t * c + t * t * t * d;
        }

        void BeginLeg()
        {
            patrolPhase = PatrolPhase.Leg;
            patrolTime = 0f;
            int destination = checkpoint + dir;
            ballStart = pearlCs;
            ballEnd = patrolRoute.Checkpoint(destination);
            legStart = patrolStation;
            bool nextIsTurn = destination == 0 || destination == patrolRoute.CheckpointCount - 1;
            legEnd = ballEnd - (nextIsTurn ? dir * TurnInset : 0f);
            pushArmed = true;
            pushTriggered = pushDone = false;
            pushRight = (pushCount & 1) != 0;
            pushFwd = patrolRoute.Forward(ballStart) * dir;

            // At a yellow limit there is no run-up behind the ball. Approach it
            // from the side, with the spine inside the limit throughout contact.
            if (checkpoint == 0 || checkpoint == patrolRoute.CheckpointCount - 1)
                pushFwd = Quaternion.AngleAxis(pushRight ? 105f : -105f, Vector3.up) * pushFwd;

            // Align the chest for the contact pose of the imported paw animation.
            Vector3 paw = PawTarget(pearlC, pushFwd);
            Vector3 chest = paw - Quaternion.LookRotation(pushFwd, Vector3.up) * ArmFromChest(pushRight);
            approachStart = FlightPoint(legStart);
            chest.y = Mathf.Max(chest.y, pearlC.y + 3.6f);
            approachFinish = chest - pushFwd * .85f;
            contactHead = chest + pushFwd * chestArc;
            float lead = Vector3.Dot(contactHead - pearlC, patrolRoute.Forward(ballStart) * dir);
            float contactTravel = Mathf.Clamp((ballStart - legStart) * dir + lead, 2.8f, Mathf.Abs(legEnd - legStart) - 4f);
            pawStation = legStart + dir * contactTravel;
            windupDuration = Mathf.Max(PushLead + 1.25f, contactTravel / cruiseSpeed) / patrolPace;
            rollDuration = Mathf.Max(2.5f, Mathf.Abs(ballEnd - ballStart) / patrolRollSpeed) / patrolPace;
            followDuration = Mathf.Max(19f, rollDuration + .75f / patrolPace);
            orbitRadius = Mathf.Min(14f, Mathf.Abs(legEnd - pawStation) * .24f);
            orbitSign = (checkpoint + (dir > 0 ? 0 : 1)) % 2 == 0 ? 1f : -1f;
            orbitTurns = followDuration >= 43f ? 2f : 1f;
        }

        void StepPatrol(float dt)
        {
            float remaining = dt;
            while (remaining > .00001f)
            {
                float duration = patrolPhase switch
                {
                    PatrolPhase.Opening => OpeningDuration,
                    PatrolPhase.Departure => DepartureDuration,
                    PatrolPhase.Turn => Mathf.Max(7.5f, TurnDuration / PatrolFlightPace),
                    _ => windupDuration + followDuration
                };
                float step = Mathf.Min(remaining, duration - patrolTime);
                patrolTime += step;
                remaining -= step;
                Vector3 point;
                float low = 0f;
                if (patrolPhase == PatrolPhase.Opening)
                    point = OpeningPoint(patrolTime / duration);
                else if (patrolPhase == PatrolPhase.Leg)
                    point = LegPoint(out low);
                else if (patrolPhase == PatrolPhase.Departure)
                {
                    const float diveAt = DepartureDuration * .62f;
                    if (patrolTime - step < diveAt && patrolTime >= diveAt)
                        PlayPatrolClip(Animator.StringToHash(DiveState), .17f);
                    point = DeparturePoint(patrolTime / DepartureDuration);
                }
                else
                    point = TurnPoint(patrolRoute.Checkpoint(checkpoint), dir, patrolTime / duration, out patrolStation);
                AdvancePatrolPose(point, Mathf.Max(step, .0001f), low);
                if (patrolTime < duration - .00001f) break;
                AdvancePatrolPhase();
            }
        }

        Vector3 LegPoint(out float low)
        {
            if (!pushTriggered && patrolTime >= windupDuration - PushLead)
            {
                pushTriggered = true;
                pushClock = clock;
                PlayPatrolClip(pushRight ? PushStateRId : PushStateLId, .22f);
            }

            if (patrolTime < windupDuration)
            {
                float normal = patrolTime / windupDuration;
                patrolStation = Mathf.Lerp(legStart, pawStation, normal);
                low = S5(normal * 1.55f);
                const float glide = .78f;
                if (normal >= glide)
                    return Vector3.Lerp(approachFinish, contactHead, (normal - glide) / (1f - glide));
                Vector3 leadIn = approachStart + patrolRoute.Forward(legStart) * (dir * 1.2f);
                Vector3 pullOut = approachFinish - pushFwd * 5.5f + Vector3.up * 3.2f;
                return CubicPatrol(approachStart, leadIn, pullOut, approachFinish, normal / glide);
            }

            float elapsed = patrolTime - windupDuration;
            if (!pushDone)
            {
                pushDone = true;
                pushCount++;
                rolling = true;
                pushContact = pearlC;
                pushClock = clock - PushLead;
                lookPearlUntil = clock + 2.4f;
                pearlPushed.Invoke(pushRight);
            }
            MovePatrolPearl(Mathf.Lerp(ballStart, ballEnd, RollProgress(elapsed / rollDuration)), true);
            rolling = elapsed < rollDuration;
            if (elapsed > 1.55f) pushArmed = false;
            float progress = Mathf.Clamp01(elapsed / followDuration);
            patrolStation = Mathf.Lerp(pawStation, legEnd, progress);
            float recovery = elapsed * patrolPace;
            low = 1f - S5(recovery / 2.6f);
            Vector3 coast = contactHead + pushFwd * (3.8f * (1f - Mathf.Exp(-recovery * 6.6f / 3.8f)));
            return Vector3.Lerp(CruisePoint(patrolStation, progress), coast, low);
        }

        static float RollProgress(float time)
        {
            float t = Mathf.Clamp01(time);
            const float ramp = .16f;
            if (t < ramp) return t * t / (2f * ramp * (1f - ramp));
            if (t > 1f - ramp)
            {
                float remain = 1f - t;
                return 1f - remain * remain / (2f * ramp * (1f - ramp));
            }
            return (t - .5f * ramp) / (1f - ramp);
        }

        void MovePatrolPearl(float station, bool rotate)
        {
            Vector3 center = patrolRoute.PearlAt(station);
            Quaternion rotation = pearlT.rotation;
            Vector3 translation = center - pearlC;
            translation.y = 0f;
            if (rotate && translation.sqrMagnitude > .000001f)
                rotation = Quaternion.AngleAxis(translation.magnitude / pearlR * Mathf.Rad2Deg,
                    Vector3.Cross(Vector3.up, translation.normalized)) * rotation;
            pearlCs = station;
            pearlC = center;
            pearlT.SetPositionAndRotation(center - rotation * Vector3.Scale(pearlLocalCenter, pearlT.lossyScale), rotation);
        }

        Vector3 DeparturePoint(float t)
        {
            float station = patrolRoute.Checkpoint(checkpoint);
            if (t <= .65f) return OutsideDeparturePoint(station, t);

            // Land on an interior runway before the red marker. The long body
            // follows the descending approach instead of lingering over the rim.
            float runway = Mathf.Clamp(station - dir * (bodyLength + 7f), 5f, patrolRoute.Length - 5f);
            Vector3 entry = FlightPoint(runway) - Vector3.up * 13f;
            if (t >= .80f)
            {
                float progress = (t - .80f) / .20f;
                float slowed = 1f - Mathf.Pow(1f - progress, 1.55f);
                return FlightPoint(Mathf.Lerp(runway, station, slowed)) - Vector3.up * (13f * (1f - S5(progress)));
            }

            Vector3 from = OutsideDeparturePoint(station, .65f);
            Vector3 heading = (from - OutsideDeparturePoint(station, .64f)).normalized;
            Vector3 runwayForward = patrolRoute.Forward(runway) * dir;
            return QinglongPatrolRoute.BlendReentry(from, heading, entry, runwayForward, (t - .65f) / .15f);
        }

        Vector3 OutsideDeparturePoint(float station, float t) => QinglongPatrolRoute.DepartureArc(FlightPoint(station),
            patrolRoute.Forward(station), patrolRoute.Crest(checkpoint), patrolRoute.DepartureOffset(checkpoint), dir, t,
            Mathf.Max(22f, bodyLength * .74f));

        Vector3 TurnPoint(float boundary, int incoming, float t, out float station)
        {
            float angle = Mathf.PI * t;
            float curve = Mathf.Sin(angle);
            station = boundary - incoming * Mathf.Lerp(TurnInset, TurnClearance, curve);
            return InsideFlightPoint(station, incoming * curve * curve * Mathf.Cos(angle),
                Mathf.Max(5f, bodyLength * .11f) * curve * curve);
        }

        void AdvancePatrolPhase()
        {
            if (patrolPhase == PatrolPhase.Leg)
            {
                checkpoint += dir;
                patrolTime = 0f;
                if (checkpoint == 0 || checkpoint == patrolRoute.CheckpointCount - 1)
                {
                    patrolPhase = PatrolPhase.Turn;
                    return;
                }
                patrolPhase = PatrolPhase.Departure;
                departureSequence++;
                PlayPatrolClip(Animator.StringToHash(DashState), .15f);
                return;
            }

            if (patrolPhase == PatrolPhase.Turn) dir = -dir;
            PlayPatrolClip(Animator.StringToHash(CalmState), .25f);
            BeginLeg();
        }

        void PlayPatrolClip(int state, float blend)
        {
            if (animator && animator.runtimeAnimatorController && Application.isPlaying)
                animator.CrossFadeInFixedTime(state, blend, 0, 0f);
        }

        void AdvancePatrolPose(Vector3 point, float dt, float low)
        {
            float old = headU;
            Append(ConfinePatrolPoint(point), patrolStation, cruiseSpeed, low);
            headU = track[^1].u;
            speed = (headU - old) / dt;
            Vector3 tangent = TrackTangent(headU, 1.1f);
            Vector3 transported = Quaternion.FromToRotation(patrolTangent, tangent) * upCur;
            patrolTangent = tangent;
            Vector3 level = Vector3.ProjectOnPlane(Vector3.up, tangent);
            Vector3 before = TrackTangent(headU - 2.5f, 1.1f);
            float bank = Mathf.Clamp(Vector3.SignedAngle(before, tangent, Vector3.up) * 1.8f, -42f, 42f);
            float levelWeight = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.08f, .45f, level.magnitude));
            Vector3 want = Quaternion.AngleAxis(-bank, tangent) * level;
            float correction = Vector3.SignedAngle(transported, want, tangent);
            upCur = Quaternion.AngleAxis(Mathf.Clamp(correction, -85f * dt, 85f * dt) * levelWeight, tangent) * transported;
            phase += 2f * Mathf.PI * (headU - old) / Wavelength(Mathf.Min(speed, cruiseSpeed * 2.2f));
            float energy = Mathf.Lerp(1f, .35f, Mathf.InverseLerp(cruiseSpeed, cruiseSpeed * 3f, speed));
            amp = Mathf.Lerp(amp, Mathf.Lerp(energy, .15f, low), 1f - Mathf.Exp(-dt * 3f));
            if (headU > old) hist.Add(new Hist { u = headU, phase = phase, amp = amp, up = upCur });
            Trim();
        }

        Vector3 SmoothPatrolPosition(float u, float distanceBehindHead)
        {
            Vector3 center = TrackPos(u);
            Vector3 smooth = center * .40f + (TrackPos(u - 1.45f) + TrackPos(u + 1.45f)) * .225f +
                (TrackPos(u - 2.9f) + TrackPos(u + 2.9f)) * .075f;
            return Vector3.Lerp(center, smooth, Mathf.SmoothStep(0f, 1f, distanceBehindHead / 2.9f));
        }

        void SmoothPatrolSpine()
        {
            Vector3 previous = (J[1] - J[0]).normalized;
            float directionBlend = 1f - Mathf.Exp(-spineDeltaTime * 13f);
            if (hasSpineHistory)
                previous = Vector3.RotateTowards(priorSpineDirections[0],
                    Vector3.Slerp(priorSpineDirections[0], previous, directionBlend), 4.15f * spineDeltaTime, 0f).normalized;
            Vector3 up = Vector3.ProjectOnPlane(jointUp[0], previous).normalized;
            if (up.sqrMagnitude < .01f) up = Vector3.ProjectOnPlane(upCur, previous).normalized;
            if (hasSpineHistory)
                up = Vector3.ProjectOnPlane(Vector3.Slerp(priorSpineUps[0], up, directionBlend), previous).normalized;
            jointUp[0] = up;
            priorSpineUps[0] = up;
            float floor = bodyLength > 35f ? patrolRoute.PearlAt(patrolStation).y + 3.65f : float.NegativeInfinity;
            float floorAtHead = Mathf.Min(J[0].y - .12f, floor);
            Vector3 planar = Flat(previous);
            if (Vector3.Dot(J[0] - nearGate, nearForward) < 22f && Vector3.Dot(planar, nearForward) < 0f)
                planar = Flat(Vector3.ProjectOnPlane(planar, nearForward) + nearForward * .22f);
            if (-Vector3.Dot(J[0] - farGate, farForward) < 22f && Vector3.Dot(planar, farForward) > 0f)
                planar = Flat(Vector3.ProjectOnPlane(planar, farForward) - farForward * .22f);
            float floorWeight = 1f - S5((J[0].y - floor) / 9f);
            for (int i = 1; i < J.Length; i++)
            {
                float length = chord[i - 1];
                Vector3 raw = J[i] - J[i - 1];
                float maxBend = Mathf.Clamp(length / Mathf.Max(2.75f, bodyLength * .14f), .16f, .48f);
                if (floorWeight > 0f && i >= 4 && J[i - 1].y < floor + 3.8f)
                {
                    Vector3 raised = planar + Vector3.up * Mathf.Lerp(.74f, 1.65f, floorWeight);
                    raw = Vector3.Lerp(raw.normalized, raised.normalized,
                        floorWeight * S5((i - 3f) / 3f) * (1f - S5((J[i - 1].y - floor) / 3.8f)));
                }
                Vector3 goal = raw.sqrMagnitude > .0001f ? raw.normalized : previous;
                if (hasSpineHistory)
                    goal = Vector3.Slerp(priorSpineDirections[i - 1], goal, i <= 3 ? directionBlend : directionBlend * .75f);
                Vector3 tangent = i == 1 ? previous : Vector3.RotateTowards(previous, goal, maxBend, 0f);
                if (i > 1 && bodyLength > 35f && J[i - 1].y < floor + length)
                {
                    // Ease floor clearance in from the head and keep the bend constraint
                    // when the tail bridges the old path and the rising head.
                    float clearance = Mathf.Lerp(floorAtHead, floor, S5(i / 8f));
                    float minimumY = Mathf.Clamp((clearance - J[i - 1].y) / length, -1f, .65f);
                    if (tangent.y < minimumY)
                    {
                        Vector3 horizontal = Flat(tangent);
                        Vector3 lifted = horizontal * Mathf.Sqrt(1f - minimumY * minimumY) + Vector3.up * minimumY;
                        tangent = Vector3.RotateTowards(previous, lifted, maxBend, 0f);
                    }
                }
                if (i > 1 && patrolPhase != PatrolPhase.Departure && J[i - 1].y > 35f)
                {
                    // Limit the resolved segment as well as the guide. Angular smoothing can
                    // otherwise keep the long tail above a lower section of the canyon lip.
                    Vector3 candidate = J[i - 1] + tangent * length;
                    float ceiling = patrolRoute.FlightCeiling(patrolRoute.NearestStation(candidate)) - 1.25f;
                    float vertical = Mathf.Max(-.9f, (ceiling - J[i - 1].y) / length);
                    if (vertical < tangent.y)
                    {
                        Vector3 horizontal = Flat(tangent);
                        tangent = horizontal * Mathf.Sqrt(1f - vertical * vertical) + Vector3.up * vertical;
                    }
                }
                J[i] = J[i - 1] + tangent * length;
                up = Quaternion.FromToRotation(previous, tangent) * up;
                Vector3 hint = Vector3.ProjectOnPlane(jointUp[i], tangent);
                float angle = Vector3.SignedAngle(up, hint, tangent);
                float maxTwist = 10f * length;
                up = Quaternion.AngleAxis(Mathf.Clamp(angle, -maxTwist, maxTwist), tangent) * up;
                jointUp[i] = up;
                priorSpineDirections[i - 1] = tangent;
                previous = tangent;
            }
            hasSpineHistory = true;
        }

        Vector3 ConfinePatrolPoint(Vector3 point)
        {
            float near = Vector3.Dot(point - nearGate, nearForward);
            if (near < .025f) point += nearForward * (.025f - near);
            float far = Vector3.Dot(point - farGate, farForward);
            if (far > -.025f) point -= farForward * (far + .025f);
            return point;
        }
    }
}
