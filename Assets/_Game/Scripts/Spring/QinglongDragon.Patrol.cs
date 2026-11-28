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

        const float DepartureDuration = 10f, TurnDuration = 4.2f;
        const float TurnClearance = 3.1f, TurnInset = TurnClearance + 4.5f;
        enum PatrolPhase { Leg, Departure, Turn }

        PatrolPhase patrolPhase;
        int checkpoint, departureSequence;
        float patrolStation, patrolTime, legStart, legEnd, pawStation;
        float windupDuration, followDuration, rollDuration, ballStart, ballEnd;
        Vector3 approachStart, approachFinish, contactHead, flightStartPosition;
        Vector3 nearGate, farGate, nearForward, farForward;
        Vector3 patrolTangent;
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

            // Seed the spine with the end of the previous turn inside the canyon.
            float start = TurnInset + bodyLength + 8f;
            for (float s = start; s > TurnInset; s -= .6f)
                SeedPose(FlightPoint(s), s);
            for (int i = 0; i <= 36; i++)
            {
                Vector3 p = TurnPoint(0f, -1, i / 36f, out float station);
                SeedPose(p, station);
            }
            patrolStation = TurnInset;
            patrolTangent = TrackTangent(headU, 1.1f);
            speed = cruiseSpeed;
            BeginLeg();
            nextGlance = clock + glanceSeconds.x;
            Pose();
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
            p.y += patrolHeight;
            return p;
        }

        Vector3 CruisePoint(float station)
        {
            Vector3 point = FlightPoint(station);
            float traveled = Mathf.Abs(station - pawStation);
            float fade = S5(traveled / 11f) * S5(Mathf.Abs(legEnd - station) / 12f);
            float sway = Mathf.Sin(traveled * (2f * Mathf.PI / 36f)) * fade;
            Vector2 clearance = patrolRoute.FlightClearance(station);
            float amplitude = Mathf.Min(11f, sway < 0f ? clearance.x : clearance.y);
            Vector3 side = Vector3.Cross(Vector3.up, patrolRoute.Forward(station));
            return point + side * (amplitude * sway) + Vector3.up * (.85f * sway);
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
            approachFinish = chest - pushFwd * .85f;
            contactHead = chest + pushFwd * chestArc;
            float lead = Vector3.Dot(contactHead - pearlC, patrolRoute.Forward(ballStart) * dir);
            float contactTravel = Mathf.Clamp((ballStart - legStart) * dir + lead, 2.8f, Mathf.Abs(legEnd - legStart) - 4f);
            pawStation = legStart + dir * contactTravel;
            windupDuration = Mathf.Max(PushLead + 1.25f, contactTravel / cruiseSpeed) / patrolPace;
            rollDuration = Mathf.Max(2.5f, Mathf.Abs(ballEnd - ballStart) / patrolRollSpeed) / patrolPace;
            followDuration = Mathf.Max(rollDuration + .75f / patrolPace, Mathf.Abs(legEnd - pawStation) / (cruiseSpeed * patrolPace));
        }

        void StepPatrol(float dt)
        {
            float remaining = dt;
            while (remaining > .00001f)
            {
                float duration = patrolPhase == PatrolPhase.Departure ? DepartureDuration :
                    patrolPhase == PatrolPhase.Turn ? TurnDuration / patrolPace : windupDuration + followDuration;
                float step = Mathf.Min(remaining, duration - patrolTime);
                patrolTime += step;
                remaining -= step;
                Vector3 point;
                float low = 0f;
                if (patrolPhase == PatrolPhase.Leg)
                    point = LegPoint(out low);
                else if (patrolPhase == PatrolPhase.Departure)
                {
                    const float diveAt = DepartureDuration * .58f;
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
            Look(dt);
            Pose();
            PawIK();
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
                float t = normal / glide, inverse = 1f - t;
                Vector3 leadIn = approachStart + patrolRoute.Forward(legStart) * (dir * 1.2f);
                Vector3 pullOut = approachFinish - pushFwd * 5.5f;
                return inverse * inverse * inverse * approachStart + 3f * inverse * inverse * t * leadIn +
                    3f * inverse * t * t * pullOut + t * t * t * approachFinish;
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
            patrolStation = Mathf.Lerp(pawStation, legEnd, elapsed / followDuration);
            float recovery = elapsed * patrolPace;
            low = 1f - S5(recovery / 2.6f);
            Vector3 coast = contactHead + pushFwd * (3.8f * (1f - Mathf.Exp(-recovery * 6.6f / 3.8f)));
            return Vector3.Lerp(CruisePoint(patrolStation), coast, low);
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

        Vector3 DeparturePoint(float t) => QinglongPatrolRoute.DepartureArc(FlightPoint(patrolStation),
            patrolRoute.Forward(patrolStation), patrolRoute.Crest(checkpoint), patrolRoute.DepartureOffset(checkpoint), dir, t);

        Vector3 TurnPoint(float boundary, int incoming, float t, out float station)
        {
            float angle = Mathf.PI * t;
            float curve = Mathf.Sin(angle);
            station = boundary - incoming * Mathf.Lerp(TurnInset, TurnClearance, curve);
            Vector3 point = FlightPoint(station);
            Vector3 side = Vector3.Cross(Vector3.up, patrolRoute.Forward(boundary) * incoming);
            return point + side * (10f * curve * curve * Mathf.Cos(angle)) + Vector3.up * (3f * curve * curve);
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
            Vector3 up = Vector3.ProjectOnPlane(jointUp[0], previous).normalized;
            if (up.sqrMagnitude < .01f) up = Vector3.ProjectOnPlane(upCur, previous).normalized;
            jointUp[0] = up;
            for (int i = 1; i < J.Length; i++)
            {
                float length = chord[i - 1];
                Vector3 raw = J[i] - J[i - 1];
                float maxBend = Mathf.Clamp(length / 2.75f, .22f, .65f);
                Vector3 tangent = raw.sqrMagnitude > .0001f ? Vector3.RotateTowards(previous, raw.normalized, maxBend, 0f) : previous;
                J[i] = J[i - 1] + tangent * length;
                up = Quaternion.FromToRotation(previous, tangent) * up;
                Vector3 hint = Vector3.ProjectOnPlane(jointUp[i], tangent);
                float angle = Vector3.SignedAngle(up, hint, tangent);
                float maxTwist = 10f * length;
                up = Quaternion.AngleAxis(Mathf.Clamp(angle, -maxTwist, maxTwist), tangent) * up;
                jointUp[i] = up;
                previous = tangent;
            }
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
