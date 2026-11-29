using UnityEngine;

namespace TanShadow.Spring
{
    // Поза позвоночника Цинлуна — одна система для патруля, полёта, броска и падения.
    // 1. Видимая голова viewU догоняет headU критически задемпфированной пружиной: ступеньки скорости
    //    пути (границы фаз, рывок, конец броска) не доходят до тела.
    // 2. Тело лежит на пути, сглаженном гауссом вдоль дуги (у головы узко, к телу широко, шире на скорости):
    //    изломы ломаной и мелкие петли не видны. Сглаженная точка — непрерывная функция viewU, без дрожи.
    // 3. Волна — функция дуги (как у змеи: рисунок стоит в пространстве, тело скользит сквозь него),
    //    на малой скорости рисунок плавно бежит сам. Амплитуда — из истории головы.
    // 4. Верх задаётся за шеей и переносится вдоль тела (параллельный перенос); к мировой вертикали он тянется
    //    по времени, а у вертикального полёта эта тяга гаснет: на нырке и вылете нет переворотов.
    //    Крен — от рыскания сглаженного пути.
    // 5. Суставы: цель — на волнистой линии по длине дуги осевой, сам сустав следует за лидером из прошлого
    //    положения на точной длине кости — непрерывно при любой геометрии пути.
    public sealed partial class QinglongDragon
    {
        const float HeadSmoothTime = .12f;
        const float BodySampleStep = .5f;
        // Ширина сглаживания тела растёт со скоростью: на рывке и броске (50–100 м/с) радиус поворота
        // должен быть больше, иначе 80-метровое тело хлещет на петлях пути.
        // Концы петли Opening и разворот Turn имеют радиус 2–3 м — 80-метровое тело так не согнётся.
        // Сглаживание с σ даёт там радиус ≈ 0.8σ, поэтому σ тела не меньше 12 м.
        const float PathSigmaHead = .75f, PathSigmaBodyMin = 12f, PathSigmaBodyMax = 16f, PathSigmaPerSpeed = .2f;
        const float PathTaperLength = 20f;
        const int PathKernelHalf = 64; // 2σ при максимальной ширине и шаге 0.5 м
        const float BankRate = 3f, LevelRate = 6f;
        // Скорость, с которой сустав догоняет свою цель на линии тела, 1/с.
        const float JointPull = 14f;
        // Скорость, с которой крен кости догоняет нужный, 1/с.
        const float TwistRate = 10f;

        float spineDeltaTime;
        float viewU, viewUVelocity, bankAngle, waveDrift;
        Vector3 headUp = Vector3.up, frameUp = Vector3.up;
        bool spineReady;
        float[][] pathKernels;
        readonly System.Collections.Generic.List<float> bodyArc = new();
        readonly Vector3[] jointTargets = new Vector3[20], jointTargetUps = new Vector3[20], lastBoneUps = new Vector3[19];
        readonly System.Collections.Generic.List<Vector3> rawPath = new(), pathPoints = new(), pathTangents = new(), pathUps = new();
        Vector3 pathStartTangent, pathEndTangent;

        void ResetSpine() => spineReady = false;

        // Путь за пределами записанной траектории продолжается по касательной, а не упирается в крайнюю точку.
        Vector3 RawPath(float u)
        {
            float first = track[0].u, last = track[^1].u;
            if (u >= last) return track[^1].p + pathEndTangent * (u - last);
            if (u <= first) return track[0].p + pathStartTangent * (u - first);
            return TrackPos(u);
        }

        // Ядра гаусса для сэмплов тела: у головы узкое (голова идёт почти по своему пути), к телу — широкое,
        // шире длины кости, чтобы тугие петли пути не складывали позвоночник. Пересчитываются каждый кадр:
        // ширина тела зависит от сглаженной скорости и меняется непрерывно.
        void BuildPathKernels(float sigmaBody)
        {
            int taper = Mathf.CeilToInt(PathTaperLength / BodySampleStep);
            int k = PathKernelHalf;
            if (pathKernels == null || pathKernels.Length != taper + 1)
            {
                pathKernels = new float[taper + 1][];
                for (int i = 0; i <= taper; i++) pathKernels[i] = new float[2 * k + 1];
            }
            for (int i = 0; i <= taper; i++)
            {
                var weights = pathKernels[i];
                float sigma = Mathf.Lerp(PathSigmaHead, sigmaBody, S5(i / (float)taper));
                float total = 0f;
                for (int j = -k; j <= k; j++)
                {
                    float x = j * BodySampleStep / sigma;
                    total += weights[j + k] = Mathf.Exp(-.5f * x * x);
                }
                for (int j = 0; j < weights.Length; j++) weights[j] /= total;
            }
        }

        float[] PathKernel(int i) => pathKernels[Mathf.Clamp(i, 0, pathKernels.Length - 1)];

        static Vector3 Transport(Vector3 up, Vector3 from, Vector3 to)
        {
            Vector3 moved = Vector3.ProjectOnPlane(Quaternion.FromToRotation(from, to) * up, to);
            return moved.sqrMagnitude > 1e-8f ? moved.normalized : up;
        }

        Vector3 BodyCurve(int seg, float x) => CatmullRom(bodyP[Mathf.Max(seg - 1, 0)], bodyP[seg], bodyP[seg + 1],
            bodyP[Mathf.Min(seg + 2, bodyP.Count - 1)], x);

        static Vector3 CatmullRom(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t)
        {
            float t2 = t * t, t3 = t2 * t;
            return .5f * (2f * b + (c - a) * t + (2f * a - 5f * b + 4f * c - d) * t2 + (3f * b - a - 3f * c + d) * t3);
        }

        static float SoftMax(float a, float b, float k)
        {
            float h = Mathf.Clamp01(.5f + .5f * (a - b) / k);
            return Mathf.Lerp(b, a, h) + k * h * (1f - h);
        }

        void Pose()
        {
            if (!rigReady || track.Count < 2) return;
            float dt = spineReady ? spineDeltaTime : 0f;

            // 1. видимая голова
            if (!spineReady || Mathf.Abs(headU - viewU) > 60f)
            {
                viewU = headU;
                viewUVelocity = 0f;
                waveDrift = 0f;
            }
            else if (dt > 0f)
            {
                viewU = Mathf.SmoothDamp(viewU, headU, ref viewUVelocity, HeadSmoothTime, Mathf.Infinity, dt);
                if (viewU > headU) viewU = headU;
            }

            // 2. сглаженная осевая линия тела
            pathStartTangent = TrackTangent(track[0].u + 1f, 1f);
            pathEndTangent = TrackTangent(track[^1].u - 1f, 1f);
            float ds = BodySampleStep;
            // Сглаженный путь на петлях короче дуги u, поэтому сэмплов берётся с запасом: тело должно уместиться.
            int n = Mathf.CeilToInt((bodyLength * 2f + 8f) / ds) + 1;
            // Сырые сэмплы идут с тем же шагом, что и сэмплы тела, и привязаны к viewU: каждая сглаженная точка —
            // непрерывная функция viewU, поэтому тело не мерцает от фазы сетки.
            int half = PathKernelHalf;
            BuildPathKernels(Mathf.Clamp(Mathf.Abs(viewUVelocity) * PathSigmaPerSpeed, PathSigmaBodyMin, PathSigmaBodyMax));
            rawPath.Clear();
            for (int j = -half - 1; j <= n + half; j++) rawPath.Add(RawPath(viewU - j * ds));
            pathPoints.Clear();
            for (int i = -1; i <= n; i++)
            {
                var kernel = PathKernel(Mathf.Max(i, 0));
                Vector3 sum = Vector3.zero;
                for (int k = -half; k <= half; k++) sum += kernel[k + half] * rawPath[i + k + half + 1];
                pathPoints.Add(sum);
            }
            pathTangents.Clear();
            for (int i = 0; i < n; i++)
            {
                Vector3 t = pathPoints[i] - pathPoints[i + 2];
                pathTangents.Add(t.sqrMagnitude > 1e-10f ? t.normalized : i > 0 ? pathTangents[i - 1] : Vector3.forward);
            }

            // 3. Верх задаётся в опорной точке за шеей, где путь уже сглажен широким ядром (у самой головы
            // касательная шумит от мелкой дрожи пути), и переносится от неё к голове и к хвосту.
            int anchor = Mathf.Min(n - 1, Mathf.CeilToInt(PathTaperLength / ds));
            Vector3 frame = pathTangents[anchor];
            int behind = Mathf.Min(n - 1, anchor + Mathf.RoundToInt(2.5f / ds));
            Vector3 frameFlat = Hz(frame), behindFlat = Hz(pathTangents[behind]);
            float yawWeight = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.1f, .4f, Mathf.Min(frameFlat.magnitude, behindFlat.magnitude)));
            float bankTarget = Mathf.Clamp(Vector3.SignedAngle(behindFlat, frameFlat, Vector3.up) * 1.8f, -42f, 42f) * yawWeight;
            bankAngle = spineReady ? Mathf.Lerp(bankAngle, bankTarget, 1f - Mathf.Exp(-dt * BankRate)) : bankTarget;
            // Верх без крена переносится с прошлого кадра и по времени тянется к мировой вертикали. Рядом с
            // вертикальным полётом проекция вертикали вырождается и вертится — там тяга к ней гаснет.
            Vector3 level = Vector3.ProjectOnPlane(Vector3.up, frame);
            float reliable = S5((level.magnitude - .1f) / .5f);
            Vector3 carried = Vector3.ProjectOnPlane(spineReady ? frameUp : Vector3.up, frame);
            if (carried.sqrMagnitude < 1e-6f) carried = level.sqrMagnitude > 1e-6f ? level : Vector3.ProjectOnPlane(Vector3.forward, frame);
            carried.Normalize();
            if (!spineReady && level.sqrMagnitude > 1e-6f) carried = level.normalized;
            else if (level.sqrMagnitude > 1e-6f)
                carried = Vector3.Slerp(carried, level.normalized, 1f - Mathf.Exp(-dt * LevelRate * reliable));
            frameUp = Vector3.ProjectOnPlane(carried, frame).normalized;
            Vector3 up = Quaternion.AngleAxis(-bankAngle * reliable, frame) * frameUp;
            headUp = Vector3.ProjectOnPlane(up, frame).normalized;
            pathUps.Clear();
            for (int i = 0; i < n; i++) pathUps.Add(Vector3.zero);
            pathUps[anchor] = headUp;
            for (int i = anchor + 1; i < n; i++) pathUps[i] = Transport(pathUps[i - 1], pathTangents[i - 1], pathTangents[i]);
            for (int i = anchor - 1; i >= 0; i--) pathUps[i] = Transport(pathUps[i + 1], pathTangents[i + 1], pathTangents[i]);

            // 4. волна и верх вдоль тела
            float lambda = Wavelength(cruiseSpeed);
            // На малой скорости рисунок волны бежит сам, чтобы дракон не застывал.
            float swim = Mathf.Max(0f, cruiseSpeed * .5f - Mathf.Abs(viewUVelocity));
            waveDrift = Mathf.Repeat(waveDrift + swim * dt, lambda * 64f);
            float aLat = .08f * bodyLength * waveAmount, aVer = .056f * bodyLength * waveAmount, rollMax = .25f * waveAmount;
            float envLen = .4f * bodyLength;
            bool floorClamp = patrolReady && bodyLength > 35f;
            bodyP.Clear(); bodyUp.Clear(); bodyArc.Clear();
            float arc = 0f;
            // Запас за кончиком хвоста: соседи Catmull-Rom у последних суставов не должны меняться от кадра к кадру.
            for (int i = 0; i < n && arc < bodyLength + 8f; i++)
            {
                float s = i * ds, u = viewU - s;
                Vector3 T = pathTangents[i];
                up = pathUps[i];
                Vector3 side = Vector3.Cross(up, T).normalized;
                // На тугом повороте волна сравнима с радиусом и закручивает линию тела в петлю — там она гаснет.
                int ahead = Mathf.Max(i - 4, 0), back = Mathf.Min(i + 4, n - 1);
                float curvature = Vector3.Angle(pathTangents[ahead], pathTangents[back]) * Mathf.Deg2Rad / Mathf.Max((back - ahead) * ds, ds);
                float bend = 2.5f * aLat * curvature;
                float env = (.12f + .88f * S5(s / envLen)) * HistAt(u).amp / (1f + bend * bend);
                float wave = 2f * Mathf.PI * (u + waveDrift) / lambda;
                float sn = Mathf.Sin(wave), cs = Mathf.Cos(wave);
                Vector3 p = pathPoints[i + 1] + side * (aLat * env * sn) + up * (aVer * env * cs);
                if (floorClamp && p.y < 12f)
                {
                    float station = TrackCs(u);
                    if (!float.IsNaN(station))
                        p.y = SoftMax(p.y, patrolRoute.PearlAt(station).y + Mathf.Lerp(.1f, 2.5f, S5(s / 8f)), .6f);
                }
                float roll = rollMax * env * sn;
                if (bodyP.Count > 0) arc += Vector3.Distance(pathPoints[i], pathPoints[i + 1]);
                bodyArc.Add(arc);
                bodyP.Add(p);
                bodyUp.Add(up * Mathf.Cos(roll) - side * Mathf.Sin(roll));
            }

            // 5. Суставы. Цель каждого — место на волнистой линии по длине дуги осевой линии (монотонна и
            // непрерывна во времени). Сам сустав — «следование за лидером»: из прошлого положения тянется к цели
            // и ставится на точной длине кости от предыдущего. Прошлое положение не даёт перескочить на другую
            // ветвь петли, поэтому поза непрерывна при любой геометрии пути.
            int seg = 0;
            float target = 0f;
            for (int k = 0; k < 19; k++)
            {
                target += chord[k];
                while (seg < bodyP.Count - 2 && bodyArc[seg + 1] < target) seg++;
                if (bodyP.Count < 2) { jointTargets[k + 1] = bodyP[0] - pathTangents[0] * target; jointTargetUps[k + 1] = bodyUp[0]; continue; }
                float span = bodyArc[seg + 1] - bodyArc[seg];
                float x = span > 1e-6f ? (target - bodyArc[seg]) / span : 0f;
                jointTargets[k + 1] = x <= 1f ? BodyCurve(seg, x) : Vector3.LerpUnclamped(bodyP[seg], bodyP[seg + 1], x);
                jointTargetUps[k + 1] = Vector3.Lerp(bodyUp[seg], bodyUp[seg + 1], Mathf.Clamp01(x));
            }
            bool follow = spineReady && (J[0] - bodyP[0]).sqrMagnitude < 100f;
            float pull = follow ? 1f - Mathf.Exp(-dt * JointPull) : 1f;
            J[0] = bodyP[0]; jointUp[0] = bodyUp[0];
            for (int k = 0; k < 19; k++)
            {
                Vector3 guess = Vector3.Lerp(J[k + 1], jointTargets[k + 1], pull);
                Vector3 toward = guess - J[k];
                if (toward.sqrMagnitude < 1e-8f) toward = jointTargets[k + 1] - J[k];
                if (toward.sqrMagnitude < 1e-8f) toward = -pathTangents[0];
                J[k + 1] = J[k] + toward.normalized * chord[k];
                jointUp[k + 1] = jointTargetUps[k + 1];
            }
            spineReady = true;

            // поворот головы: 45 % шея, остальное голова
            var rot = poseRotations;
            var pos = posePositions;
            Vector3 previousBoneUp = jointUp[0];
            for (int i = 0; i < 19; i++)
            {
                int hJ = BoneFrom[i], tJ = BoneTo[i];
                Vector3 aim = J[tJ] - J[hJ];
                // Кость, отставшая от пути (хлыст хвоста), может смотреть почти вдоль верха пути — тогда его
                // проекция вырождается и крен вертится. Там верх переносится с предыдущей кости.
                Vector3 pathUp = jointUp[hJ] + jointUp[tJ];
                Vector3 boneUp = Vector3.ProjectOnPlane(pathUp, aim);
                if (i > 0)
                {
                    Vector3 carriedUp = Vector3.ProjectOnPlane(previousBoneUp, aim);
                    float clear = S5((boneUp.magnitude / Mathf.Max(pathUp.magnitude, 1e-6f) - .25f) / .5f);
                    if (carriedUp.sqrMagnitude > 1e-8f)
                        boneUp = Vector3.Lerp(carriedUp.normalized, boneUp.sqrMagnitude > 1e-8f ? boneUp.normalized : carriedUp.normalized, clear);
                }
                if (boneUp.sqrMagnitude < 1e-8f) boneUp = previousBoneUp;
                // Крен кости догоняет нужный по времени из прошлого кадра: переворот на 180° за кадр невозможен.
                Vector3 lastUp = Vector3.ProjectOnPlane(lastBoneUps[i], aim);
                if (follow && lastUp.sqrMagnitude > 1e-8f)
                    boneUp = Vector3.Slerp(lastUp.normalized, boneUp.normalized, 1f - Mathf.Exp(-dt * TwistRate));
                lastBoneUps[i] = boneUp.normalized;
                previousBoneUp = boneUp.normalized;
                rot[i] = Quaternion.LookRotation(aim, boneUp) * boneOffset[i];
                pos[i] = J[hJ];
            }
            Quaternion qn = Quaternion.Slerp(Quaternion.identity, lookQ, .45f);
            Quaternion qh = lookQ * Quaternion.Inverse(qn);
            rot[1] = qn * rot[1];
            pos[0] = J[2] + qn * (pos[0] - J[2]);
            rot[0] = qh * qn * rot[0];

            // корень объекта — у груди, чтобы transform.position был там, где дракон
            Vector3 chestFwd = J[2] - J[3];
            if (chestFwd.sqrMagnitude > 1e-6f) transform.SetPositionAndRotation(J[3], Quaternion.LookRotation(chestFwd, jointUp[3]));
            foreach (int i in WriteOrder) spine[i].SetPositionAndRotation(pos[i], rot[i]);
        }
    }
}
