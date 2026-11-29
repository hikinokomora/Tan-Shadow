using System;
using UnityEngine;
using Entry = TanShadow.MotionMatchingLab.GuardianLocomotionData.Entry;
using Role = TanShadow.MotionMatchingLab.GuardianLocomotionData.ClipRole;
using Direction = TanShadow.MotionMatchingLab.GuardianLocomotionData.Direction;

namespace TanShadow.MotionMatchingLab
{
    sealed class GuardianMotionMatcher
    {
        const int BoneCount = GuardianLocomotionData.BoneCount;
        const float PoseBlend = .12f;
        // Settling into the standing idle needs longer than a stride-to-stride switch,
        // otherwise the arms snap into the rest pose.
        const float IdleBlend = .30f;
        // Arms trail their matched target slightly (relative to the chest) so swings ease in and out.
        const float ArmSmoothing = .09f;
        // The hammer hand follows the captured swing only partly and otherwise keeps the idle carry:
        // lower, with less elbow bend.
        const float HammerArmSwing = .45f;
        const float MinimumBlend = .055f;
        const float OverlayFade = .12f;
        const float SearchInterval = .075f;
        const float FastRunRate = 1.30f;
        const float ArmMotionWeight = 1f;
        const float PelvisMotionWeight = .70f;
        const float ChestMotionWeight = .80f;
        // Guardian's native pose holds the upper arms out from the body; the captured swing
        // reads naturally only with the arms hanging close to the torso.
        const float ArmTuckAngle = 10f;
        const float ArmTuckStrength = .7f;
        const float ArmTuckMax = 35f;
        // The retargeted torso leans to one side on a straight path. Remove the slow lean over
        // the hips and keep only part of the per-step sway.
        const float LeanSettle = .4f;
        const float LeanSwayKept = .8f;
        // Lean into curves like a walker does: share of the physical bank angle atan(a_lateral / g).
        const float TurnBankGain = .7f;
        const float TurnBankMax = 12f;
        const float TurnVelocitySmoothing = .12f;
        const float TurnAccelerationSmoothing = .15f;
        // Share of the captured pelvis path (vertical bob, sideways weight shift) given to the body.
        // The native clip's own pelvis wobble runs out of step with the matched feet and is removed.
        const float HipBobWeight = .6f;
        const float HipSwayWeight = .8f;
        const float NativePelvisSettle = .6f;
        // How much of the head's fast nod is removed, and how quickly the steady head follows turns.
        const float HeadSteadiness = .6f;
        const float HeadSettle = .25f;
        // Clavicles follow the captured shoulder motion relative to the chest, a little amplified
        // so the shoulders visibly work with the arm swing.
        const float ClavicleGain = 1.3f;
        const float ClavicleMax = 20f;
        // Walking carries the torso slightly ahead of the feet; fades out towards running speed,
        // where the capture already leans forward.
        const float WalkForwardLean = 3f;
        const float WalkLeanFullSpeed = 1.5f;
        const float WalkLeanFadeFrom = 2.5f, WalkLeanFadeTo = 4f;
        const int DirectionCount = 8;
        const float TurnThreshold = 20f;
        const float StandTurnThreshold = 75f;
        const float HeightSmoothing = .05f;

        readonly GuardianLocomotionData data;
        readonly Transform player, holder;
        readonly Transform[] bones = new Transform[BoneCount];
        readonly Quaternion[] targetRotations = new Quaternion[BoneCount];
        readonly Quaternion[] interruptedRotations = new Quaternion[BoneCount];
        readonly int[] applyOrder = new int[BoneCount];
        readonly Entry idle;
        readonly int pelvisIndex, chestIndex, pelvisFollowerIndex, chestFollowerIndex;
        readonly int leftUpperArm, rightUpperArm, leftForearm, rightForearm, leftClavicle, rightClavicle;
        readonly Transform lowerSpine, midSpine;
        readonly Quaternion neutralPelvis, neutralChest;
        readonly Leg leftLeg, rightLeg;
        LinkedBone pelvis, chest, leftHand, rightHand;

        readonly struct Leg
        {
            public readonly Transform thigh, shin, ankle, toe;
            public readonly Vector3 idleAnkle;
            public readonly Quaternion footAxes;
            public readonly float reach;

            public Leg(Transform thigh, Transform shin, Transform ankle, Transform toe, Transform player, Quaternion idleRotation)
            {
                this.thigh = thigh;
                this.shin = shin;
                this.ankle = ankle;
                this.toe = toe;
                idleAnkle = player.InverseTransformPoint(ankle.position);
                Vector3 forward = Vector3.ProjectOnPlane(idleRotation * toe.localPosition, Vector3.up);
                footAxes = Quaternion.Inverse(Quaternion.LookRotation(forward, Vector3.up)) * idleRotation;
                reach = Vector3.Distance(thigh.position, shin.position) + Vector3.Distance(shin.position, ankle.position);
            }
        }

        // Guardian's finger bones and torso attachments sit in parallel rig branches.
        // Preserve their evaluated native pose relative to the deform bones driving the skin.
        struct LinkedBone
        {
            readonly Transform driver, follower;
            Vector3 offset;
            Quaternion rotation;

            public LinkedBone(Transform driver, Transform follower)
            {
                this.driver = driver;
                this.follower = follower;
                offset = Vector3.zero;
                rotation = Quaternion.identity;
            }

            public bool Valid => driver && follower;

            public void Capture()
            {
                offset = Quaternion.Inverse(driver.rotation) * (follower.position - driver.position);
                rotation = Quaternion.Inverse(driver.rotation) * follower.rotation;
            }

            public void Follow()
            {
                follower.SetPositionAndRotation(driver.position + driver.rotation * offset, driver.rotation * rotation);
            }
        }
        readonly float[,] speeds = new float[(int)Gait.Sprint + 1, DirectionCount];

        Entry current, outgoing;
        float currentTime, outgoingTime, clipAge, blendTime, searchIn, weight;
        float currentRate, outgoingRate;
        Gait requested, lastMovingGait, transitionFromGait;
        Direction requestedDirection, transitionFromDirection;
        float transitionWindow;
        Vector3 lastWanted;
        float turnOrigin, turnTarget, turnInitialYaw, turnProgress;
        bool supportLeft, turnCancelled, outgoingIsSnapshot;
        int consecutiveViewChanges;
        float previousViewYaw, viewQuietTime, supportWeight, interruptedLift;
        Vector3 turnSupport, interruptedLeftFoot, interruptedRightFoot, interruptedHips;
        readonly Transform head;
        readonly GuardianHammerClearance hammerClearance;
        Quaternion steadyHead;
        bool hasSteadyHead, hasNativePelvis;
        Vector3 settledNativePelvis;
        Vector3 previousLeftAnkle, previousRightAnkle;
        float poseStep, bufferedTurnSpeed = -1f, standTurnWait;
        bool waitingForStandTurn;
        bool hasFootHistory, leftCatchingUp, rightCatchingUp;
        float heightCorrection, settledLean, forwardLean, blendDuration = PoseBlend;
        readonly Quaternion[] smoothedArms = new Quaternion[4];
        readonly int[] armChain;
        bool hasSmoothedArms;
        Vector3 smoothedVelocity, turnAcceleration;
        bool hasHeightCorrection, hasLean;

        public bool Ready => idle != null;
        public Transform LeftToe => leftLeg.toe;
        public Transform RightToe => rightLeg.toe;
        public string ClipName => weight > 0f && current != null ? current.label : string.Empty;
        public bool Pivoting { get; private set; }
        bool Turning => !turnCancelled && current != null && current.role == Role.Turn && (currentTime < current.turnEnd - .055f
            || Mathf.Abs(Mathf.DeltaAngle(player.eulerAngles.y, turnTarget)) > 1f);

        public GuardianMotionMatcher(GuardianLocomotionData data, Transform player, Animator visual, Transform visualOffset)
        {
            this.data = data;
            this.player = player;
            holder = visualOffset;
            if (!data || data.Entries == null || data.Entries.Length == 0
                || data.BonePaths == null || data.BonePaths.Length != BoneCount)
                return;

            for (int i = 0; i < BoneCount; i++)
            {
                bones[i] = visual.transform.Find(data.BonePaths[i]);
                if (!bones[i])
                    return;
                applyOrder[i] = i;
            }
            Array.Sort(applyOrder, (left, right) =>
                data.BonePaths[left].Length.CompareTo(data.BonePaths[right].Length));

            pelvisIndex = FindBoneIndex("DEF-spine");
            chestIndex = FindBoneIndex("DEF-spine.003");
            if (pelvisIndex < 0 || chestIndex < 0)
                return;

            Transform pelvisBone = bones[pelvisIndex], chestBone = bones[chestIndex];
            midSpine = chestBone.parent;
            lowerSpine = midSpine.parent;
            pelvisFollowerIndex = FindBoneIndex("ORG-spine");
            chestFollowerIndex = FindBoneIndex("ORG-spine.003");
            if (pelvisFollowerIndex < 0 || chestFollowerIndex < 0)
                return;
            leftClavicle = FindBoneIndex("ORG-shoulder.L");
            rightClavicle = FindBoneIndex("ORG-shoulder.R");
            if (leftClavicle < 0 || rightClavicle < 0)
                return;
            leftUpperArm = FindBoneIndex("DEF-upper_arm.L");
            rightUpperArm = FindBoneIndex("DEF-upper_arm.R");
            leftForearm = FindBoneIndex("DEF-forearm.L");
            rightForearm = FindBoneIndex("DEF-forearm.R");
            if (leftUpperArm < 0 || rightUpperArm < 0 || leftForearm < 0 || rightForearm < 0)
                return;
            // Parents before children, so a smoothed forearm sits on the smoothed upper arm.
            armChain = new[] { leftUpperArm, leftForearm, rightUpperArm, rightForearm };
            pelvis = new LinkedBone(pelvisBone, bones[pelvisFollowerIndex]);
            chest = new LinkedBone(chestBone, bones[chestFollowerIndex]);
            var visualBones = visual.GetComponentsInChildren<Transform>(true);
            head = FindBone(visualBones, "DEF-spine.006");
            hammerClearance = new GuardianHammerClearance(visual, player, pelvisBone, bones[GuardianLocomotionData.RightToe - 3],
                bones[GuardianLocomotionData.RightToe - 2], bones[rightUpperArm], bones[rightForearm], FindBone(visualBones, "DEF-hand.R"));
            leftHand = new LinkedBone(FindBone(visualBones, "DEF-hand.L"), FindBone(visualBones, "ORG-hand.L"));
            rightHand = new LinkedBone(FindBone(visualBones, "DEF-hand.R"), FindBone(visualBones, "ORG-hand.R"));
            if (lowerSpine.parent != pelvisBone || !pelvis.Valid || !chest.Valid || !leftHand.Valid || !rightHand.Valid)
                return;

            var loopCounts = new int[(int)Gait.Sprint + 1, DirectionCount];
            foreach (Entry entry in data.Entries)
            {
                if (entry == null || entry.length <= 0f || entry.sampleStep <= 0f
                    || entry.frames == null || entry.frames.Length == 0
                    || entry.footLifts == null || entry.footLifts.Length < 2
                    || entry.rotations == null || entry.rotations.Length != entry.footLifts.Length * BoneCount
                    || (entry.role == Role.Turn && (entry.turnYaw == null || entry.turnYaw.Length != entry.footLifts.Length)))
                    return;
                if (entry.role == Role.Loop && entry.authoredSpeed > .1f)
                {
                    speeds[(int)entry.gait, (int)entry.direction] += entry.authoredSpeed;
                    loopCounts[(int)entry.gait, (int)entry.direction]++;
                }
            }

            for (int gait = (int)Gait.Walk; gait <= (int)Gait.Sprint; gait++)
            {
                for (int direction = 0; direction < DirectionCount; direction++)
                {
                    int count = loopCounts[gait, direction];
                    if (count > 0)
                        speeds[gait, direction] /= count;
                    else if (gait != (int)Gait.Sprint)
                        return;
                }
            }

            if (data.Entries[0].role != Role.Idle)
                return;

            idle = data.Entries[0];
            neutralPelvis = idle.rotations[pelvisIndex];
            neutralChest = idle.rotations[chestIndex];
            leftLeg = BindLeg(GuardianLocomotionData.LeftToe);
            rightLeg = BindLeg(GuardianLocomotionData.RightToe);
            Reset();
        }

        int FindBoneIndex(string name) => Array.FindIndex(bones, bone => bone.name == name);

        static Transform FindBone(Transform[] transforms, string name) => Array.Find(transforms, bone => bone.name == name);

        Leg BindLeg(int toeIndex) => new Leg(bones[toeIndex - 3], bones[toeIndex - 2], bones[toeIndex - 1],
            bones[toeIndex], player, idle.rotations[toeIndex - 1]);

        public void Reset()
        {
            current = idle;
            outgoing = null;
            currentTime = outgoingTime = clipAge = blendTime = searchIn = weight = 0f;
            currentRate = outgoingRate = 1f;
            requested = lastMovingGait = transitionFromGait = Gait.Idle;
            requestedDirection = transitionFromDirection = Direction.Forward;
            transitionWindow = 0f;
            lastWanted = Vector3.zero;
            turnOrigin = turnTarget = turnInitialYaw = turnProgress = 0f;
            Pivoting = turnCancelled = outgoingIsSnapshot = false;
            previousViewYaw = player.eulerAngles.y;
            viewQuietTime = .10f;
            consecutiveViewChanges = 0;
            supportWeight = poseStep = standTurnWait = 0f;
            waitingForStandTurn = false;
            bufferedTurnSpeed = -1f;
            hasFootHistory = leftCatchingUp = rightCatchingUp = false;
            hasHeightCorrection = hasLean = hasSteadyHead = hasNativePelvis = false;
            forwardLean = 0f;
            hasSmoothedArms = false;
            hammerClearance?.Reset();
            blendDuration = PoseBlend;
            smoothedVelocity = turnAcceleration = Vector3.zero;
        }

        public float MoveSpeed(Gait gait, Vector3 worldDirection, float facingYaw)
        {
            Vector3 local = Quaternion.Euler(0f, -facingYaw, 0f) * worldDirection;
            Direction direction = Sector(new Vector2(local.x, local.z));
            Gait source = SourceGait(gait, direction);
            return speeds[(int)source, (int)direction] * PlaybackRate(gait, source);
        }

        public float FaceMovement(float targetYaw, Gait gait, float speed, bool hasInput, float dt)
        {
            Pivoting = waitingForStandTurn = false;
            bool viewInMotion = TrackView(targetYaw, dt);
            float yaw = player.eulerAngles.y;
            float delta = Mathf.DeltaAngle(yaw, targetYaw);

            // At rest, a large camera offset needs a planted turn before taking a
            // stride. Recent orbit activity must not start locomotion first.
            bool standTurn = hasInput && !Turning && speed < .45f && Mathf.Abs(delta) >= StandTurnThreshold
                && (current.role is Role.Idle or Role.Stop || standTurnWait > 0f);
            if (standTurn)
            {
                if (viewQuietTime > 0f)
                {
                    consecutiveViewChanges = 0;
                    viewInMotion = false;
                    SelectTurn(targetYaw, delta, Gait.Idle);
                }
                else if (standTurnWait < .065f)
                {
                    standTurnWait += dt;
                    Pivoting = waitingForStandTurn = true;
                    return 0f;
                }
            }
            standTurnWait = 0f;

            if (viewInMotion)
            {
                bufferedTurnSpeed = -1f;
                if (Turning)
                {
                    turnCancelled = true;
                    searchIn = 0f;
                }

                FadeSupport(dt);
                if (hasInput)
                    FollowView(yaw, targetYaw, 28f, 760f, dt);
                return 1f;
            }

            if (!Turning)
            {
                FadeSupport(dt);
                if (!hasInput)
                {
                    bufferedTurnSpeed = -1f;
                    return 1f;
                }

                if (Mathf.Abs(delta) >= TurnThreshold)
                {
                    if (bufferedTurnSpeed < 0f)
                        bufferedTurnSpeed = speed;
                    if (viewQuietTime < .045f || (outgoing != null && blendTime < MinimumBlend))
                    {
                        Pivoting = true;
                        return 0f;
                    }
                    SelectTurn(targetYaw, delta, bufferedTurnSpeed < .75f ? Gait.Idle : gait);
                }
                bufferedTurnSpeed = -1f;

                if (!Turning)
                {
                    FollowView(yaw, targetYaw, 16f, 240f, dt);
                    return 1f;
                }
            }

            Pivoting = true;
            float nextTime = Mathf.Min(currentTime + dt * currentRate, current.turnEnd);
            float authored = TurnYawAt(current, nextTime);
            float authoredProgress = Mathf.Clamp01((authored - turnInitialYaw) / (current.turnAngle - turnInitialYaw));
            float animatedYaw = Mathf.LerpAngle(turnOrigin, turnTarget, authoredProgress);
            float acceleration = Mathf.SmoothStep(.25f, 1f, (clipAge + dt) / .06f);
            float nextYaw = Mathf.MoveTowardsAngle(yaw, animatedYaw, 720f * acceleration * dt);
            player.rotation = Quaternion.Euler(0f, nextYaw, 0f);
            turnProgress = Mathf.InverseLerp(Mathf.Abs(Mathf.DeltaAngle(turnOrigin, turnTarget)), 0f,
                Mathf.Abs(Mathf.DeltaAngle(nextYaw, turnTarget)));
            supportWeight = Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(.72f, .98f, turnProgress));
            return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.78f, 1f, turnProgress));
        }

        bool TrackView(float yaw, float dt)
        {
            viewQuietTime += dt;
            if (Mathf.Abs(Mathf.DeltaAngle(previousViewYaw, yaw)) > .20f)
            {
                consecutiveViewChanges = viewQuietTime < .075f ? Mathf.Min(consecutiveViewChanges + 1, 2) : 1;
                viewQuietTime = 0f;
            }
            previousViewYaw = yaw;
            return consecutiveViewChanges >= 2 && viewQuietTime < .075f;
        }

        void FollowView(float currentYaw, float targetYaw, float response, float maxRate, float dt)
        {
            float follow = Mathf.LerpAngle(currentYaw, targetYaw, 1f - Mathf.Exp(-response * dt));
            player.rotation = Quaternion.Euler(0f, Mathf.MoveTowardsAngle(currentYaw, follow, maxRate * dt), 0f);
        }

        void FadeSupport(float dt) => supportWeight = Mathf.MoveTowards(supportWeight, 0f, dt / .075f);

        void SelectTurn(float targetYaw, float delta, Gait gait)
        {
            MotionPose pose = FrameAt(current, currentTime).pose;
            Entry best = null;
            float time = 0f, bestCost = float.PositiveInfinity;
            float nearestAngle = float.PositiveInfinity, nearestInGait = float.PositiveInfinity;
            foreach (Entry candidate in data.Entries)
            {
                if (!CanTurn(candidate, delta, gait))
                    continue;
                float error = Mathf.Abs(candidate.turnAngle - delta);
                nearestAngle = Mathf.Min(nearestAngle, error);
                if (candidate.gait == gait)
                    nearestInGait = Mathf.Min(nearestInGait, error);
            }
            bool useRequestedGait = nearestInGait <= nearestAngle + 20f;
            float entryWindow = gait == Gait.Idle && Mathf.Abs(delta) >= StandTurnThreshold ? .025f : .075f;

            foreach (Entry candidate in data.Entries)
            {
                if (!CanTurn(candidate, delta, gait) || Mathf.Abs(candidate.turnAngle - delta) > nearestAngle + 20f
                    || (useRequestedGait && candidate.gait != gait))
                    continue;

                float gaitCost = candidate.gait == gait ? 0f : .8f;
                foreach (ref readonly MotionFrame frame in candidate.frames.AsSpan())
                {
                    if (frame.time < candidate.turnStart - .055f)
                        continue;
                    if (frame.time > candidate.turnStart + entryWindow)
                        break;
                    float remaining = candidate.turnAngle - TurnYawAt(candidate, frame.time);
                    float error = (remaining - delta) / 45f;
                    float cost = error * error * 1.7f + gaitCost + pose.Distance(frame.pose) * .85f
                        + Mathf.Abs(frame.time - candidate.turnStart) * 2f;
                    if (cost >= bestCost)
                        continue;
                    best = candidate;
                    bestCost = cost;
                    time = frame.time;
                }
            }

            if (best == null)
                return;
            turnOrigin = player.eulerAngles.y;
            turnTarget = targetYaw;
            turnCancelled = false;
            turnInitialYaw = TurnYawAt(best, time);
            turnProgress = 0f;
            supportLeft = leftLeg.toe.position.y <= rightLeg.toe.position.y;
            turnSupport = supportLeft ? leftLeg.toe.position : rightLeg.toe.position;
            float supportHeight = player.position.y + data.IdleToeHeight;
            turnSupport.y = Mathf.Clamp(turnSupport.y, supportHeight - .020f, supportHeight + .018f);
            float turnRate = gait == Gait.Idle ? 1.72f : Mathf.Max(1.90f, (best.turnEnd - .09f - time) / .34f);
            Play(best, time, turnRate);
        }

        static bool CanTurn(Entry entry, float delta, Gait gait) => entry.role == Role.Turn
            && Mathf.Sign(entry.turnAngle) == Mathf.Sign(delta) && (entry.gait == Gait.Idle) == (gait == Gait.Idle);

        static float TurnYawAt(Entry entry, float time)
        {
            FrameRange(entry, time, out int a, out int b, out float alpha);
            return Mathf.Lerp(entry.turnYaw[a], entry.turnYaw[b], alpha);
        }

        public void Advance(Gait gait, Vector3 wantedVelocity, Vector3 actualVelocity, float viewYaw, bool enabled, float dt)
        {
            if (!Ready)
                return;

            poseStep = enabled ? dt : 0f;
            weight = Mathf.MoveTowards(weight, enabled ? 1f : 0f, dt / OverlayFade);
            if (!enabled)
            {
                Pivoting = waitingForStandTurn = false;
                standTurnWait = 0f;
                FadeSupport(dt);
                if (weight <= 0f)
                    Reset();
                return;
            }

            TrackTurnAcceleration(actualVelocity, dt);
            currentTime = AdvanceClock(current, currentTime, dt * currentRate);
            clipAge += dt;
            if (outgoing != null)
            {
                outgoingTime = AdvanceClock(outgoing, outgoingTime, dt * outgoingRate);
                blendTime += dt;
                if (blendTime >= blendDuration)
                {
                    outgoing = null;
                    outgoingIsSnapshot = false;
                }
            }

            // Match the intended WASD sector against the camera frame. Facing can lag
            // behind the view without causing the same held key to change gait sectors.
            Quaternion intoView = Quaternion.Euler(0f, -viewYaw, 0f);
            Vector2 wanted = Planar(intoView * wantedVelocity);
            Direction direction = Sector(wanted);
            if (gait != requested || (gait != Gait.Idle && direction != requestedDirection))
            {
                searchIn = 0f;
                transitionFromGait = SourceGait(requested, requestedDirection);
                transitionFromDirection = requestedDirection;
                transitionWindow = requested != Gait.Idle && gait != Gait.Idle ? .28f : 0f;
            }
            transitionWindow -= dt;
            requested = gait;
            requestedDirection = direction;
            if (gait != Gait.Idle)
            {
                lastMovingGait = gait;
                lastWanted = wantedVelocity;
            }

            Gait source = SourceGait(gait, direction);
            bool needsNewClip = current.role == Role.Turn || (gait != Gait.Idle
                && (current.gait != source || current.direction != direction));
            searchIn -= dt;
            if (waitingForStandTurn || Turning || (outgoing != null && (!needsNewClip || blendTime < MinimumBlend)) || searchIn > 0f)
                return;
            searchIn = SearchInterval;

            if (gait == Gait.Idle)
            {
                if (current.role == Role.Idle)
                    return;
                if (current.role == Role.Stop && clipAge < .92f)
                {
                    MotionFrame brakingPose = FrameAt(current, currentTime);
                    if (clipAge < .22f || (brakingPose.velocity.sqrMagnitude > .09f
                        && currentTime < current.length - .025f))
                        return;
                }

                if (current.role != Role.Stop && lastMovingGait != Gait.Idle)
                {
                    Vector2 braking = InPlayerAxes(lastWanted);
                    Vector2 measured = InPlayerAxes(actualVelocity);
                    Search(lastMovingGait, Sector(braking), Vector2.zero,
                        measured.sqrMagnitude > .09f ? measured : braking * .72f, false, true);
                    lastMovingGait = Gait.Idle;
                    if (current.role == Role.Stop)
                        return;
                }

                Play(idle, 0f, 1f);
                return;
            }

            if (current.role == Role.Start && current.gait == source && current.direction == direction && clipAge < .25f)
                return;

            Vector2 velocity = Planar(intoView * actualVelocity);
            bool allowStart = current.role == Role.Idle || current.role == Role.Stop
                || (current.role == Role.Turn && current.gait == Gait.Idle);
            Search(gait, direction, wanted, velocity, allowStart, false);
        }

        void Search(Gait gait, Direction direction, Vector2 wanted, Vector2 speed, bool allowStart, bool stopping)
        {
            Gait source = SourceGait(gait, direction);
            float rate = PlaybackRate(gait, source);
            // Compare the desired movement in the playback clock of the source clips.
            wanted /= rate;
            speed /= rate;
            MotionFrame present = FrameAt(current, currentTime);
            MotionTrajectory trajectory = new MotionTrajectory
            {
                near = Predict(speed, wanted, MotionTrajectory.Near),
                mid = Predict(speed, wanted, MotionTrajectory.Mid),
                far = Predict(speed, wanted, MotionTrajectory.Far),
                facingNear = Vector2.up,
                facingFar = Vector2.up
            };

            bool canContinue = !stopping && current.role != Role.Turn && current.gait == source && current.direction == direction
                && (current.loop || currentTime < current.length - .16f);
            float bestCost = canContinue ? Cost(present, present.pose, trajectory, speed) + .16f : float.PositiveInfinity;
            if (canContinue && current.role == Role.Transition)
            {
                if (clipAge < .16f)
                    return;
                if (clipAge > .38f)
                    bestCost += .70f;
            }
            if (current.role == Role.Start && clipAge > .45f) bestCost += .30f;
            Entry best = null;
            float bestTime = 0f;
            foreach (Entry entry in data.Entries)
            {
                if (entry.gait != source || entry.direction != direction || entry.role is Role.Idle or Role.Turn)
                    continue;
                if (stopping ? entry.role != Role.Stop : entry.role == Role.Stop || (entry.role == Role.Start && !allowStart))
                    continue;

                bool transitional = entry.role == Role.Transition;
                if (transitional && (transitionWindow <= 0f || entry.fromGait != transitionFromGait
                    || entry.fromDirection != transitionFromDirection))
                    continue;

                foreach (ref readonly MotionFrame frame in entry.frames.AsSpan())
                {
                    if (entry == current && (entry.loop || Mathf.Abs(frame.time - currentTime) < .18f))
                        continue;
                    if (entry.role == Role.Start && !canContinue && frame.time > .26f)
                        continue;

                    if (transitional && !LeadsIntoDirection(frame, wanted))
                        continue;

                    float candidate = Cost(frame, present.pose, trajectory, speed);
                    if (transitional)
                        candidate -= .65f;
                    if (entry.role == Role.Loop && current.role == Role.Idle)
                        candidate += .22f;
                    if (candidate >= bestCost)
                        continue;
                    bestCost = candidate;
                    best = entry;
                    bestTime = frame.time;
                }
            }

            if (best != null)
                Play(best, bestTime, best.role == Role.Transition ? rate * 1.22f : rate);
            else if (canContinue)
                currentRate = current.role == Role.Transition ? rate * 1.22f : rate;
        }

        static bool LeadsIntoDirection(MotionFrame frame, Vector2 wanted)
        {
            Vector2 ahead = frame.trajectory.far - frame.trajectory.mid;
            return Vector2.Dot(ahead, wanted.normalized) > .10f
                && (frame.velocity - wanted).sqrMagnitude > .16f;
        }

        void Play(Entry entry, float time, float rate)
        {
            bool interrupting = outgoing != null;
            if (interrupting)
                CaptureBlendedPose();
            outgoingIsSnapshot = interrupting;
            outgoing = current;
            outgoingTime = currentTime;
            outgoingRate = currentRate;
            current = entry;
            currentTime = time;
            currentRate = rate;
            clipAge = blendTime = 0f;
            blendDuration = entry.role == Role.Idle ? IdleBlend : PoseBlend;
        }

        void CaptureBlendedPose()
        {
            float blend = Mathf.SmoothStep(0f, 1f, blendTime / blendDuration);
            FrameRange(current, currentTime, out int a, out int b, out float t);
            FrameRange(outgoing, outgoingTime, out int fromA, out int fromB, out float fromT);
            Vector3 left = BlendedFoot(true, blend), right = BlendedFoot(false, blend);
            float lift = BlendedLift(a, b, t, fromA, fromB, fromT, blend);
            for (int i = 0; i < BoneCount; i++)
                interruptedRotations[i] = BlendedRotation(i, a, b, t, fromA, fromB, fromT, blend);
            interruptedHips = BlendedHips(blend);
            interruptedLeftFoot = left;
            interruptedRightFoot = right;
            interruptedLift = lift;
        }

        public void ApplyPose()
        {
            if (weight <= 0f || current == null)
                return;

            float blend = outgoing == null ? 1f : Mathf.SmoothStep(0f, 1f, blendTime / blendDuration);
            FrameRange(current, currentTime, out int a, out int b, out float t);
            int fromA = 0, fromB = 0;
            float fromT = 0f;
            if (outgoing != null)
                FrameRange(outgoing, outgoingTime, out fromA, out fromB, out fromT);

            Quaternion basis = player.rotation;
            float envelope = Mathf.SmoothStep(0f, 1f, weight);
            pelvis.Capture();
            chest.Capture();
            leftHand.Capture();
            rightHand.Capture();

            Transform chestBone = bones[chestIndex], pelvisBone = bones[pelvisIndex];
            Vector3 nativePelvis = player.InverseTransformPoint(pelvisBone.position);
            Quaternion sourcePelvis = BlendedRotation(pelvisIndex, a, b, t, fromA, fromB, fromT, blend);
            Quaternion sourceChest = BlendedRotation(chestIndex, a, b, t, fromA, fromB, fromT, blend);
            Quaternion pelvisRotation = Quaternion.Slerp(pelvisBone.rotation,
                basis * CenteredRotation(sourcePelvis, neutralPelvis, 11f, 15f, 9f), envelope * PelvisMotionWeight);
            Quaternion chestRotation = Quaternion.Slerp(chestBone.rotation,
                basis * CenteredRotation(sourceChest, neutralChest, 13f, 16f, 9f), envelope * ChestMotionWeight);
            Quaternion nativeChestCorrection = chestRotation * Quaternion.Inverse(chestBone.rotation);
            Quaternion sourceChestCorrection = chestRotation * Quaternion.Inverse(basis * sourceChest);

            foreach (int i in applyOrder)
            {
                if (!DrivesLimb(i))
                    continue;
                Quaternion source = basis * BlendedRotation(i, a, b, t, fromA, fromB, fromT, blend);
                if (i == rightUpperArm || i == rightForearm)
                    source = Quaternion.Slerp(basis * idle.rotations[i], source, HammerArmSwing);
                targetRotations[i] = IsArm(i)
                    ? Quaternion.Slerp(nativeChestCorrection * bones[i].rotation, sourceChestCorrection * source,
                        envelope * ArmMotionWeight)
                    : Quaternion.Slerp(bones[i].rotation, source, envelope);
            }

            // Retain the native spinal curve and distribute the remaining chest turn over its joints.
            pelvisBone.rotation = pelvisRotation;
            pelvis.Follow();
            ShareSpinalTurn(lowerSpine, chestBone, chestRotation, .25f);
            ShareSpinalTurn(midSpine, chestBone, chestRotation, .40f);
            chestBone.rotation = chestRotation;
            StraightenTorso(chestBone, envelope);
            SteadyHead(envelope);
            chest.Follow();

            Quaternion sourceChestFrame = basis * BlendedRotation(chestFollowerIndex, a, b, t, fromA, fromB, fromT, blend);
            DriveClavicle(leftClavicle, sourceChestFrame, basis * BlendedRotation(leftClavicle, a, b, t, fromA, fromB, fromT, blend), envelope);
            DriveClavicle(rightClavicle, sourceChestFrame, basis * BlendedRotation(rightClavicle, a, b, t, fromA, fromB, fromT, blend), envelope);

            // Arms take their matched world rotation from the shoulder joints the clavicles moved.
            foreach (int i in applyOrder)
                if (DrivesLimb(i))
                    bones[i].rotation = targetRotations[i];

            TuckArm(bones[leftUpperArm], bones[leftForearm], -player.right, envelope);
            TuckArm(bones[rightUpperArm], bones[rightForearm], player.right, envelope);
            SmoothArms(envelope);
            hammerClearance?.Apply(poseStep, envelope);

            leftHand.Follow();
            rightHand.Follow();

            MotionPose reference = idle.frames[0].pose;
            // Replace the native clip's pelvis wobble (its own stride timing) with the captured pelvis
            // path in step with the matched feet: it drops into each step, rises over the stance leg
            // and shifts onto it.
            if (!hasNativePelvis)
                settledNativePelvis = nativePelvis;
            else if (poseStep > 0f)
                settledNativePelvis = Vector3.Lerp(settledNativePelvis, nativePelvis, 1f - Mathf.Exp(-poseStep / NativePelvisSettle));
            hasNativePelvis = true;
            Vector3 nativeWobble = nativePelvis - settledNativePelvis;
            float bodyScale = Mathf.Clamp(leftLeg.reach / reference.hips.y, .82f, 1.07f);
            Vector3 pelvisPath = (BlendedHips(blend) - reference.hips) * bodyScale;
            Vector3 bodyShift = new Vector3(pelvisPath.x * HipSwayWeight - nativeWobble.x,
                pelvisPath.y * HipBobWeight - nativeWobble.y, 0f);
            holder.position += player.TransformVector(bodyShift * envelope);

            Vector3 left = BlendedFoot(true, blend), right = BlendedFoot(false, blend);
            PlaceFoot(leftLeg, left, reference.leftFoot, reference.hips.y, envelope);
            PlaceFoot(rightLeg, right, reference.rightFoot, reference.hips.y, envelope);

            float lift = BlendedLift(a, b, t, fromA, fromB, fromT, blend);

            float toe = Mathf.Min(player.InverseTransformPoint(leftLeg.toe.position).y,
                player.InverseTransformPoint(rightLeg.toe.position).y);
            // Avoid raising the whole character to follow a single tucked foot.
            float correction = Mathf.Clamp(data.IdleToeHeight + Mathf.Clamp(lift, -.012f, .055f) - toe, -.045f, .038f);
            // The raw correction steps every frame with the toes; ease it so the body does not bob.
            if (!hasHeightCorrection)
                heightCorrection = correction;
            else if (poseStep > 0f)
                heightCorrection = Mathf.Lerp(heightCorrection, correction, 1f - Mathf.Exp(-poseStep / HeightSmoothing));
            hasHeightCorrection = true;
            holder.position += player.TransformVector(Vector3.up * (heightCorrection * envelope));
            if (supportWeight > 0f)
                AnchorSupportFoot(supportLeft ? leftLeg : rightLeg, envelope * supportWeight);
            TrackTransitionFeet();
        }

        void TrackTransitionFeet()
        {
            if (poseStep <= 0f)
                return;

            // An interrupted match can leave the feet between two poses. Keep the
            // solved ankles continuous while the new clip takes over.
            bool filter = hasFootHistory && supportWeight < .01f && current.role != Role.Turn;
            bool mixing = outgoing != null || current.role == Role.Transition;
            float speed = requested == Gait.Sprint ? 8.8f : requested == Gait.Walk ? 5.2f : 7.4f;
            if (filter)
            {
                leftCatchingUp = LimitFootStep(leftLeg, previousLeftAnkle, speed * poseStep, mixing || leftCatchingUp);
                rightCatchingUp = LimitFootStep(rightLeg, previousRightAnkle, speed * poseStep, mixing || rightCatchingUp);
            }
            else
                leftCatchingUp = rightCatchingUp = false;

            previousLeftAnkle = player.InverseTransformPoint(leftLeg.ankle.position);
            previousRightAnkle = player.InverseTransformPoint(rightLeg.ankle.position);
            hasFootHistory = true;
            poseStep = 0f;
        }

        bool LimitFootStep(Leg leg, Vector3 previous, float maxDelta, bool limited)
        {
            if (!limited)
                return false;
            Vector3 local = player.InverseTransformPoint(leg.ankle.position);
            if ((local - previous).sqrMagnitude <= maxDelta * maxDelta)
                return false;
            ReachFoot(leg, player.TransformPoint(Vector3.MoveTowards(previous, local, maxDelta)));
            return true;
        }

        void AnchorSupportFoot(Leg leg, float envelope)
        {
            Vector3 target = leg.ankle.position + (turnSupport - leg.toe.position) * envelope;
            ReachFoot(leg, target);
        }

        void ReachFoot(Leg leg, Vector3 target)
        {
            Vector3 knee = leg.shin.position - leg.thigh.position;
            Vector3 bend = Vector3.ProjectOnPlane(knee, leg.ankle.position - leg.thigh.position);
            bend = bend.sqrMagnitude > .0001f ? bend.normalized : player.forward;
            MotionTwoBone.Reach(leg.thigh, leg.shin, leg.ankle, target, bend);
        }

        void StraightenTorso(Transform chestBone, float envelope)
        {
            Vector3 spine = chestBone.position - lowerSpine.position;
            if (spine.sqrMagnitude < 1e-6f)
                return;
            float lean = Mathf.Asin(Mathf.Clamp(Vector3.Dot(spine.normalized, player.right), -1f, 1f)) * Mathf.Rad2Deg;
            if (!hasLean)
                settledLean = lean;
            else if (poseStep > 0f)
                settledLean = Mathf.Lerp(settledLean, lean, 1f - Mathf.Exp(-poseStep / LeanSettle));
            hasLean = true;
            float sway = (lean - settledLean) * (1f - LeanSwayKept);
            // Centripetal acceleration points into the curve; the spine tips towards it.
            float lateral = Vector3.Dot(turnAcceleration, player.right);
            float bank = Mathf.Clamp(Mathf.Atan2(lateral, -Physics.gravity.y) * Mathf.Rad2Deg * TurnBankGain,
                -TurnBankMax, TurnBankMax);
            // Positive lean points the spine to the character's right; turning around forward by a
            // positive angle moves it left. End at the bank angle plus the kept per-step sway.
            lowerSpine.rotation = Quaternion.AngleAxis((settledLean + sway - bank) * envelope, player.forward) * lowerSpine.rotation;

            float speed = FrameAt(current, currentTime).velocity.magnitude * currentRate;
            float targetPitch = WalkForwardLean * Mathf.Clamp01(speed / WalkLeanFullSpeed)
                * (1f - Mathf.InverseLerp(WalkLeanFadeFrom, WalkLeanFadeTo, speed));
            if (poseStep > 0f)
                forwardLean = Mathf.Lerp(forwardLean, targetPitch, 1f - Mathf.Exp(-poseStep / LeanSettle));
            // Positive angle about the right axis tips the spine towards forward.
            lowerSpine.rotation = Quaternion.AngleAxis(forwardLean * envelope, player.right) * lowerSpine.rotation;
        }

        void SmoothArms(float envelope)
        {
            Transform frame = bones[chestFollowerIndex];
            float follow = poseStep > 0f ? 1f - Mathf.Exp(-poseStep / ArmSmoothing) : 0f;
            for (int k = 0; k < armChain.Length; k++)
            {
                Transform bone = bones[armChain[k]];
                Quaternion relative = Quaternion.Inverse(frame.rotation) * bone.rotation;
                smoothedArms[k] = hasSmoothedArms ? Quaternion.Slerp(smoothedArms[k], relative, follow) : relative;
                bone.rotation = Quaternion.Slerp(bone.rotation, frame.rotation * smoothedArms[k], envelope);
            }
            hasSmoothedArms = true;
        }

        void TrackTurnAcceleration(Vector3 velocity, float dt)
        {
            if (dt <= 0f)
                return;
            velocity.y = 0f;
            Vector3 previous = smoothedVelocity;
            smoothedVelocity = Vector3.Lerp(smoothedVelocity, velocity, 1f - Mathf.Exp(-dt / TurnVelocitySmoothing));
            Vector3 acceleration = (smoothedVelocity - previous) / dt;
            turnAcceleration = Vector3.Lerp(turnAcceleration, acceleration, 1f - Mathf.Exp(-dt / TurnAccelerationSmoothing));
        }

        // Rotate a clavicle by the captured clavicle-to-chest motion relative to idle, applied in the
        // Guardian's own chest frame so the native rest pose is kept.
        void DriveClavicle(int index, Quaternion sourceChestFrame, Quaternion sourceClavicle, float envelope)
        {
            int parent = chestFollowerIndex;
            Quaternion sourceRelative = Quaternion.Inverse(sourceChestFrame) * sourceClavicle;
            Quaternion idleRelative = Quaternion.Inverse(idle.rotations[parent]) * idle.rotations[index];
            Quaternion chestFrame = bones[parent].rotation;
            Quaternion delta = chestFrame * (sourceRelative * Quaternion.Inverse(idleRelative)) * Quaternion.Inverse(chestFrame);
            delta.ToAngleAxis(out float angle, out Vector3 axis);
            if (angle > 180f)
                angle -= 360f;
            if (axis.sqrMagnitude < 1e-8f || float.IsNaN(axis.x))
                return;
            angle = Mathf.Clamp(angle * ClavicleGain, -ClavicleMax, ClavicleMax) * envelope;
            bones[index].rotation = Quaternion.AngleAxis(angle, axis) * bones[index].rotation;
        }

        // Swing the upper arm back towards the body's sagittal plane when it leans out sideways
        // more than ArmTuckAngle. Forward/back swing from the capture is left untouched.
        static void TuckArm(Transform upperArm, Transform forearm, Vector3 outward, float envelope)
        {
            Vector3 arm = (forearm.position - upperArm.position).normalized;
            float spread = Mathf.Asin(Mathf.Clamp(Vector3.Dot(arm, outward), -1f, 1f)) * Mathf.Rad2Deg;
            float excess = Mathf.Min((spread - ArmTuckAngle) * ArmTuckStrength, ArmTuckMax);
            if (excess <= 0f)
                return;
            Vector3 inPlane = Vector3.ProjectOnPlane(arm, outward);
            if (inPlane.sqrMagnitude < 1e-4f)
                return;
            Vector3 axis = Vector3.Cross(arm, inPlane.normalized);
            if (axis.sqrMagnitude < 1e-8f)
                return;
            upperArm.rotation = Quaternion.AngleAxis(excess * envelope, axis.normalized) * upperArm.rotation;
        }

        bool DrivesLimb(int index) => index <= GuardianLocomotionData.RightToe || IsArm(index);

        bool IsArm(int index)
        {
            string name = bones[index].name;
            return name.StartsWith("DEF-upper_arm.", StringComparison.Ordinal)
                || name.StartsWith("DEF-forearm.", StringComparison.Ordinal);
        }

        static Quaternion CenteredRotation(Quaternion sample, Quaternion neutral, float pitch, float yaw, float roll)
        {
            return LimitAxes(sample * Quaternion.Inverse(neutral), pitch, yaw, roll) * neutral;
        }

        // Clamp per axis on the quaternion itself. Clamping Euler angles flips the whole
        // rotation for one frame whenever pitch crosses 90° (visible as a foot snapping round).
        static Quaternion LimitAxes(Quaternion q, float x, float y, float z)
        {
            if (q.w < 0f)
                q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
            float w = Mathf.Max(q.w, 1e-4f);
            return new Quaternion(LimitComponent(q.x / w, x), LimitComponent(q.y / w, y), LimitComponent(q.z / w, z), 1f).normalized;
        }

        static float LimitComponent(float halfTangent, float limit)
        {
            float half = Mathf.Atan(halfTangent);
            float max = limit * .5f * Mathf.Deg2Rad;
            return Mathf.Tan(Mathf.Clamp(half, -max, max));
        }

        static void ShareSpinalTurn(Transform joint, Transform chest, Quaternion target, float share)
        {
            Quaternion correction = target * Quaternion.Inverse(chest.rotation);
            joint.rotation = Quaternion.Slerp(Quaternion.identity, correction, share) * joint.rotation;
        }

        void PlaceFoot(Leg leg, Vector3 source, Vector3 reference, float sourceHipHeight, float envelope)
        {
            float scale = Mathf.Clamp(leg.reach / sourceHipHeight, .82f, 1.07f);
            Vector3 stride = (source - reference) * scale;
            Vector3 goal = player.TransformPoint(leg.idleAnkle + stride);
            Vector3 change = Vector3.ClampMagnitude(goal - leg.ankle.position, .23f);
            ReachFoot(leg, leg.ankle.position + change * (envelope * .78f));

            // Source ankle twist can point Guardian's boots back into the shin near contact.
            // Keep the swing freer than the stance and preserve the local toe bend.
            float airborne = Mathf.InverseLerp(.025f, .25f, stride.y);
            Quaternion local = Quaternion.Inverse(player.rotation) * leg.ankle.rotation * Quaternion.Inverse(leg.footAxes);
            Quaternion foot = LimitAxes(local, Mathf.Lerp(31f, 60f, airborne),
                Mathf.Lerp(32f, 55f, airborne), Mathf.Lerp(12f, 24f, airborne));
            leg.ankle.rotation = Quaternion.Slerp(leg.ankle.rotation,
                player.rotation * foot * leg.footAxes, envelope);
        }

        static Vector3 FootAt(Entry entry, float time, bool left)
        {
            if (entry.frames.Length == 1)
                return left ? entry.frames[0].pose.leftFoot : entry.frames[0].pose.rightFoot;

            float step = entry.frames[1].time - entry.frames[0].time;
            int a = Mathf.Clamp(Mathf.FloorToInt(time / step), 0, entry.frames.Length - 1);
            int b = a + 1 < entry.frames.Length ? a + 1 : entry.loop ? 0 : a;
            float end = b == 0 ? entry.length : entry.frames[b].time;
            float alpha = Mathf.InverseLerp(entry.frames[a].time, end, time);
            MotionPose first = entry.frames[a].pose, next = entry.frames[b].pose;
            return Vector3.Lerp(left ? first.leftFoot : first.rightFoot,
                left ? next.leftFoot : next.rightFoot, alpha);
        }

        // Pelvis samples are ~16 Hz; a Catmull-Rom curve keeps the bob round instead of faceted.
        static Vector3 HipsAt(Entry entry, float time)
        {
            MotionFrame[] frames = entry.frames;
            int count = frames.Length;
            if (count == 1)
                return frames[0].pose.hips;
            float step = frames[1].time - frames[0].time;
            float position = (time - frames[0].time) / step;
            int i = Mathf.FloorToInt(position);
            float t = position - i;
            Vector3 Sample(int k) => frames[entry.loop ? ((k % count) + count) % count : Mathf.Clamp(k, 0, count - 1)].pose.hips;
            Vector3 p0 = Sample(i - 1), p1 = Sample(i), p2 = Sample(i + 1), p3 = Sample(i + 2);
            return .5f * (2f * p1 + (p2 - p0) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * (t * t)
                + (3f * p1 - p0 - 3f * p2 + p3) * (t * t * t));
        }

        Vector3 BlendedHips(float blend)
        {
            Vector3 target = HipsAt(current, currentTime);
            if (outgoing == null)
                return target;
            Vector3 origin = outgoingIsSnapshot ? interruptedHips : HipsAt(outgoing, outgoingTime);
            return Vector3.Lerp(origin, target, blend);
        }

        // Damp the fast nod the chest passes to the head; slow turns still come through.
        void SteadyHead(float envelope)
        {
            if (!head)
                return;
            Quaternion local = Quaternion.Inverse(player.rotation) * head.rotation;
            if (!hasSteadyHead)
                steadyHead = local;
            else if (poseStep > 0f)
                steadyHead = Quaternion.Slerp(steadyHead, local, 1f - Mathf.Exp(-poseStep / HeadSettle));
            hasSteadyHead = true;
            head.rotation = player.rotation * Quaternion.Slerp(local, steadyHead, HeadSteadiness * envelope);
        }

        Vector3 BlendedFoot(bool left, float blend)
        {
            Vector3 target = FootAt(current, currentTime, left);
            if (outgoing == null)
                return target;
            Vector3 origin = outgoingIsSnapshot ? (left ? interruptedLeftFoot : interruptedRightFoot)
                : FootAt(outgoing, outgoingTime, left);
            return Vector3.Lerp(origin, target, blend);
        }

        float BlendedLift(int a, int b, float t, int fromA, int fromB, float fromT, float blend)
        {
            float target = Mathf.Lerp(current.footLifts[a], current.footLifts[b], t);
            if (outgoing == null)
                return target;
            float origin = outgoingIsSnapshot ? interruptedLift
                : Mathf.Lerp(outgoing.footLifts[fromA], outgoing.footLifts[fromB], fromT);
            return Mathf.Lerp(origin, target, blend);
        }

        Quaternion BlendedRotation(int bone, int a, int b, float t, int fromA, int fromB, float fromT, float blend)
        {
            Quaternion currentRotation = RotationAt(current, a, b, t, bone);
            return outgoing == null ? currentRotation : Quaternion.Slerp(
                outgoingIsSnapshot ? interruptedRotations[bone] : RotationAt(outgoing, fromA, fromB, fromT, bone),
                currentRotation, blend);
        }

        static Quaternion RotationAt(Entry entry, int a, int b, float alpha, int bone)
        {
            return Quaternion.Slerp(entry.rotations[a * BoneCount + bone], entry.rotations[b * BoneCount + bone], alpha);
        }

        static void FrameRange(Entry entry, float time, out int a, out int b, out float alpha)
        {
            float frame = Mathf.Clamp(time / entry.sampleStep, 0f, entry.footLifts.Length - 1);
            a = Mathf.FloorToInt(frame);
            b = Mathf.Min(a + 1, entry.footLifts.Length - 1);
            alpha = frame - a;
        }

        static float AdvanceClock(Entry entry, float time, float dt)
        {
            return entry.loop ? Mathf.Repeat(time + dt, entry.length) : Mathf.Min(time + dt, entry.length);
        }

        static MotionFrame FrameAt(Entry entry, float time)
        {
            if (entry.frames.Length == 1) return entry.frames[0];
            float searchStep = entry.frames[1].time - entry.frames[0].time;
            int i = Mathf.Clamp(Mathf.RoundToInt((time - entry.frames[0].time) / searchStep), 0, entry.frames.Length - 1);
            return entry.frames[i];
        }

        static float Cost(MotionFrame frame, MotionPose pose, MotionTrajectory trajectory, Vector2 speed)
        {
            return frame.trajectory.Distance(trajectory) + frame.pose.Distance(pose) * .83f
                + (frame.velocity - speed).sqrMagnitude * .18f;
        }

        static Vector2 Predict(Vector2 speed, Vector2 wanted, float horizon)
        {
            const float response = .115f;
            return wanted * horizon + (speed - wanted) * (response * (1f - Mathf.Exp(-horizon / response)));
        }

        Gait SourceGait(Gait gait, Direction direction) =>
            gait == Gait.Sprint && speeds[(int)gait, (int)direction] <= 0f ? Gait.Run : gait;

        static float PlaybackRate(Gait gait, Gait source) => gait == source ? 1f : FastRunRate;

        Vector2 InPlayerAxes(Vector3 world) => Planar(player.InverseTransformDirection(world));

        static Vector2 Planar(Vector3 v) => new Vector2(v.x, v.z);

        static Direction Sector(Vector2 movement)
        {
            int sector = Mathf.RoundToInt(Mathf.Atan2(movement.x, movement.y) * (Mathf.Rad2Deg / 45f));
            return (Direction)((sector + DirectionCount) % DirectionCount);
        }
    }
}
