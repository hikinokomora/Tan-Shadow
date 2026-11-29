using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace TanShadow.DebugTools
{
    // Диагностика рывков позвоночника Цинлуна: пишет по кадрам угловое ускорение костей тела и хвоста
    // и отклонение длин костей в Logs/qinglong_tail_trace.csv. В сцену не добавляется — вешается на дракона
    // на время Play Mode. Рывок = одиночный выброс углового ускорения.
    [DefaultExecutionOrder(10000)]
    public sealed class QinglongTailTrace : MonoBehaviour
    {
        static readonly string[] Bones =
        {
            "Head", "Neck", "Chest", "Body.01", "Body.02", "Body.03", "Body.04", "Body.05", "Body.06", "Body.07", "Body.08",
            "Tail.01", "Tail.02", "Tail.03", "Tail.04", "Tail.05", "Tail.06", "Tail.07", "Tail.08",
        };
        const int FirstTail = 11;

        public string path = "Logs/qinglong_tail_trace.csv";
        [Tooltip("Порог рывка, град/с²")]
        public float spike = 4000f;

        Transform[] bones;
        Quaternion[] prev;
        Vector3[] omega;
        Vector3[] prevDir;
        Vector3[] dirOmega;
        float[] rest;
        int frames;
        readonly List<float> tailAlpha = new();
        readonly List<float> bodyAlpha = new();
        readonly StringBuilder csv = new();
        System.Reflection.FieldInfo phaseField, headField;
        Component dragon;

        void OnEnable()
        {
            var all = GetComponentsInChildren<Transform>(true);
            bones = Bones.Select(n => all.FirstOrDefault(t => t.name == n)).ToArray();
            prev = new Quaternion[bones.Length];
            omega = new Vector3[bones.Length];
            prevDir = new Vector3[bones.Length];
            dirOmega = new Vector3[bones.Length];
            rest = new float[bones.Length];
            for (int i = 1; i < bones.Length; i++)
                if (bones[i] && bones[i - 1]) rest[i] = Vector3.Distance(bones[i].position, bones[i - 1].position);
            dragon = GetComponents<Component>().FirstOrDefault(c => c && c.GetType().Name == "QinglongDragon");
            const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            phaseField = dragon ? dragon.GetType().GetField("patrolPhase", Private) : null;
            headField = dragon ? dragon.GetType().GetField("headU", Private) : null;
            frames = 0;
            tailAlpha.Clear();
            bodyAlpha.Clear();
            csv.Clear();
            csv.AppendLine("frame,time,dt,phase,tailAlpha,bodyAlpha,lengthError,worstBone,worstDirAlpha,headU");
        }

        void LateUpdate()
        {
            if (Time.deltaTime > 0f) Sample(Time.deltaTime, Time.frameCount, Time.time);
        }

        // Ручной прогон: QinglongDragon.Step(dt) в цикле с фиксированным dt, затем Sample — не зависит от FPS редактора.
        public void Sample(float dt, int frame, float time)
        {
            float tail = 0f, body = 0f, lengthError = 0f, worstDir = 0f;
            int worst = -1;
            for (int i = 0; i < bones.Length; i++)
            {
                var b = bones[i];
                if (!b) continue;
                var q = b.rotation;
                // Направление кости по позициям: рывок направления против рывка крена (twist).
                Vector3 dir = i + 1 < bones.Length && bones[i + 1] ? (bones[i + 1].position - b.position).normalized : q * Vector3.forward;
                if (frames > 0)
                {
                    (q * Quaternion.Inverse(prev[i])).ToAngleAxis(out float angle, out Vector3 axis);
                    if (angle > 180f) angle -= 360f;
                    Vector3 w = axis * (angle / dt);
                    Vector3 dw = Vector3.Cross(prevDir[i], dir) / dt * Mathf.Rad2Deg;
                    if (frames > 1)
                    {
                        float alpha = (w - omega[i]).magnitude / dt;
                        float dirAlpha = (dw - dirOmega[i]).magnitude / dt;
                        if (i >= FirstTail && alpha > tail) { tail = alpha; worst = i; worstDir = dirAlpha; }
                        else if (i >= 3 && i < FirstTail) body = Mathf.Max(body, alpha);
                    }
                    omega[i] = w;
                    dirOmega[i] = dw;
                }
                prev[i] = q;
                prevDir[i] = dir;
                if (i > 0 && rest[i] > 0f && bones[i - 1])
                    lengthError = Mathf.Max(lengthError, Mathf.Abs(Vector3.Distance(b.position, bones[i - 1].position) - rest[i]));
            }
            if (frames > 1)
            {
                tailAlpha.Add(tail);
                bodyAlpha.Add(body);
                string phase = phaseField != null ? phaseField.GetValue(dragon).ToString() : "";
                csv.Append(frame).Append(',').Append(time.ToString("F3")).Append(',').Append(dt.ToString("F4"))
                    .Append(',').Append(phase).Append(',').Append(tail.ToString("F0")).Append(',').Append(body.ToString("F0"))
                    .Append(',').Append(lengthError.ToString("F4")).Append(',').Append(worst >= 0 ? Bones[worst] : "")
                    .Append(',').Append(worstDir.ToString("F0"))
                    .Append(',').Append(headField != null ? ((float)headField.GetValue(dragon)).ToString("F4") : "").AppendLine();
            }
            frames++;
        }

        public string Summary()
        {
            static float P(List<float> v, float p)
            {
                if (v.Count == 0) return 0f;
                var s = v.OrderBy(x => x).ToList();
                return s[Mathf.Clamp(Mathf.RoundToInt(p * (s.Count - 1)), 0, s.Count - 1)];
            }
            return $"frames {tailAlpha.Count}; tail α p50 {P(tailAlpha, .5f):F0} p99 {P(tailAlpha, .99f):F0} max {P(tailAlpha, 1f):F0} " +
                   $"spikes>{spike:F0}: {tailAlpha.Count(a => a > spike)}; body α p50 {P(bodyAlpha, .5f):F0} p99 {P(bodyAlpha, .99f):F0} " +
                   $"max {P(bodyAlpha, 1f):F0} spikes: {bodyAlpha.Count(a => a > spike)}";
        }

        public string Flush()
        {
            File.WriteAllText(path, csv.ToString());
            return Summary();
        }
    }
}
