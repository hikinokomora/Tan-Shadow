using UnityEngine;

namespace TanShadow.Spring
{
    public sealed partial class QinglongDragon
    {
        enum ScriptedMotion { None, Lunge, Fall }

        ScriptedMotion scriptedMotion;
        float scriptedStartU, scriptedEndU, scriptedTime, scriptedDuration;

        public bool ScriptedMotionDone => scriptedTime >= scriptedDuration;

        public void LungeAt(Vector3 target)
        {
            Vector3 start = HeadPosition;
            float distance = Vector3.Distance(start, target);
            float duration = Mathf.Clamp(distance / 36f, .65f, 1.55f);
            Vector3 approach = Flat(target - start);
            StartScriptedMotion(ScriptedMotion.Lunge, duration, start, target + approach * .75f,
                start + TrackTangent(headU) * Mathf.Min(distance * .22f, 9f),
                target - approach * Mathf.Min(distance * .23f, 9f) + Vector3.up * Mathf.Min(distance * .2f, 10f));
        }

        public void CollapseBy(Vector3 target, float duration)
        {
            Vector3 start = HeadPosition;
            float station = patrolRoute.NearestStation(target);
            int alongCanyon = station + bodyLength < patrolRoute.Length ? 1 : -1;
            float landingStart = Mathf.Clamp(station - alongCanyon * 5f, 0f, patrolRoute.Length);
            Vector3 end = FloorPoint(landingStart);
            Vector3 alongFloor = patrolRoute.Forward(landingStart) * alongCanyon;
            StartScriptedMotion(ScriptedMotion.Fall, duration, start, end,
                start + TrackTangent(headU) * 14f,
                end - alongFloor * 12f + Vector3.up * 10f);
            int samples = Mathf.CeilToInt(bodyLength + 5f);
            for (int i = 1; i <= samples; i++)
                Append(FloorPoint(Mathf.Clamp(landingStart + alongCanyon * i, 0f, patrolRoute.Length)), float.NaN, 12f);
            scriptedEndU = track[track.Count - 1].u;
        }

        Vector3 FloorPoint(float station) => patrolRoute.PearlAt(station) + Vector3.up * Mathf.Max(.55f, bodyLength * .045f);

        void StartScriptedMotion(ScriptedMotion motion, float duration, Vector3 start, Vector3 end, Vector3 handleA, Vector3 handleB)
        {
            pushArmed = pushTriggered = rolling = false;
            lookQ = Quaternion.identity;
            // Кривая начинается на самом пути у headU: старт в HeadPosition (с волной тела) давал излом
            // на стыке, и каждый сустав, проходя его, щёлкал.
            start = TrackPos(headU);
            int cut = IndexAt(headU) + 1;
            track.RemoveRange(cut, track.Count - cut);
            Append(start, float.NaN, fastSpeed);
            scriptedStartU = headU = track[track.Count - 1].u;
            const int samples = 240;
            for (int i = 1; i <= samples; i++)
            {
                float t = i / (float)samples, a = 1f - t;
                Vector3 p = a * a * a * start + 3f * a * a * t * handleA + 3f * a * t * t * handleB + t * t * t * end;
                Append(p, float.NaN, fastSpeed);
            }
            scriptedEndU = track[track.Count - 1].u;
            scriptedDuration = Mathf.Max(.1f, duration);
            scriptedTime = 0f;
            scriptedMotion = motion;
            if (animator && animator.runtimeAnimatorController)
                animator.CrossFadeInFixedTime(DiveState, .12f, 0, 0f);
        }

        void StepScriptedMotion(float dt)
        {
            if (ScriptedMotionDone)
            {
                // Держим последнюю позу и после броска: иначе позвоночник забирает Animator, и хвост прыгает.
                Pose();
                return;
            }
            scriptedTime = Mathf.Min(scriptedTime + dt, scriptedDuration);
            float t = scriptedTime / scriptedDuration;
            float travel = scriptedMotion == ScriptedMotion.Lunge ? t * t * (2f - t) : Mathf.SmoothStep(0f, 1f, t);
            headU = Mathf.Lerp(scriptedStartU, scriptedEndU, travel);
            float roll = scriptedMotion == ScriptedMotion.Fall ? 72f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((t - .31f) / .6f)) : 0f;
            Vector3 tangent = TrackTangent(headU);
            var up = Quaternion.AngleAxis(roll, tangent) * Vector3.up;
            hist.Add(new Hist { u = headU, phase = phase, amp = scriptedMotion == ScriptedMotion.Fall ? .12f * (1f - t) : .3f, up = up });
            Pose();
            if (jaw && scriptedMotion == ScriptedMotion.Lunge)
            {
                Vector3 hinge = Vector3.Cross(jointUp[0], HeadForward).normalized;
                float opening = Mathf.Lerp(0f, 43f, Mathf.SmoothStep(0f, 1f, t * 2.8f));
                jaw.rotation = Quaternion.AngleAxis(opening, hinge) * (jaw.parent.rotation * jawRest);
            }
        }
    }
}
