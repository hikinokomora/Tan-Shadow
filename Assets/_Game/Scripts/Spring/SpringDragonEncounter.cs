using System.Collections;
using TanShadow.MotionMatchingLab;
using TanShadow.Seasons;
using UnityEngine;

namespace TanShadow.Spring
{
    [DefaultExecutionOrder(150)]
    [RequireComponent(typeof(YinYangCover))]
    public sealed class SpringDragonEncounter : MonoBehaviour
    {
        [Header("Участники")]
        [SerializeField] QinglongDragon dragon;
        [SerializeField] MotionLabGuardian guardian;
        [SerializeField] SpringPearlPulse pearl;
        [SerializeField] QinglongPatrolRoute patrolRoute;
        [SerializeField] Transform exitMarker;
        [SerializeField] VictoryToSpace exit;

        [Header("Окна атаки")]
        [SerializeField, Min(.1f)] float returnWarning = .7f;
        [SerializeField, Min(.1f)] float strikeReach = 1.65f;

        [Header("Обнаружение")]
        [SerializeField, Min(1f)] float exposedSeconds = 16f;
        [SerializeField, Min(1f)] float detectionDistance = 62f;
        [SerializeField, Min(.01f)] float awarenessRecovery = .28f;
        [SerializeField, Min(.1f)] float pearlDangerRadius = 3.2f;
        [SerializeField, Range(5f, 85f)] float sightHalfAngle = 62f;
        [SerializeField] LayerMask levelGeometry = Physics.DefaultRaycastLayers;

        [Header("Звук и финал")]
        [SerializeField] AudioClip wingRush;
        [SerializeField] AudioClip lungeSound;
        [SerializeField] AudioClip finalImpact;
        [SerializeField] AudioClip pearlImpact;
        [SerializeField, Min(.5f)] float fallDuration = 3.2f;
        [SerializeField, Min(.3f)] float exitRadius = 2.7f;

        const int RequiredStrikes = 4;
        readonly RaycastHit[] rayHits = new RaycastHit[20];

        YinYangCover cover;
        Camera viewCamera;
        CharacterController capsule;
        SphereCollider pearlCollider;
        Renderer pearlRenderer;
        AudioSource dangerAudio, cues;
        AudioClip dangerNoise, pearlCrack;
        Vector3 spawnPosition, pearlStartPosition, pearlImpactAxis;
        Quaternion spawnRotation, pearlStartRotation, pearlWobble = Quaternion.identity;
        float awareness, feedback, impactTime, cinematicFocus;
        bool sheltered, defeated, playerDead, leaving;
        int crackedOnDeparture = -1, soundedOnDeparture = -1;
        bool guardianInputWasEnabled;
        int strikes;
        Transform Player => guardian.transform;
        Vector3 PearlCenter => pearlRenderer.bounds.center;
        Vector3 PlayerEye => Player.position + Vector3.up * 1.42f;
        public int Strikes => strikes;
        public float Awareness => awareness;
        public bool DragonPresent => !defeated && !dragon.InEncounterRetreat;
        public bool IsDefeated => defeated;
        public bool IsSheltered => sheltered;

        void Awake()
        {
            cover = GetComponent<YinYangCover>();
            if (!dragon || !guardian || !pearl || !exit || !exitMarker || !patrolRoute || !patrolRoute.Ready ||
                !pearl.TryGetComponent(out pearlCollider) || !pearl.TryGetComponent(out pearlRenderer))
            {
                Debug.LogError("Spring encounter requires Qinglong, the Guardian, the pearl, a baked route and the return portal.", this);
                enabled = false;
                return;
            }

            capsule = guardian.GetComponent<CharacterController>();
            viewCamera = Camera.main;
            spawnPosition = Player.position;
            spawnRotation = Player.rotation;
            pearlStartPosition = pearl.transform.position;
            pearlStartRotation = pearl.transform.rotation;
            BuildAudio();
            ResetEncounter(false);
        }

        void OnEnable()
        {
            if (guardian) guardian.SlashContact += OnSlashContact;
            if (dragon) dragon.pearlPushed.AddListener(OnPearlPushed);
        }

        void OnDisable()
        {
            if (guardian) guardian.SlashContact -= OnSlashContact;
            if (dragon) dragon.pearlPushed.RemoveListener(OnPearlPushed);
            if (dangerAudio) dangerAudio.Stop();
        }

        void OnDestroy()
        {
            if (dangerNoise) Destroy(dangerNoise);
            if (pearlCrack) Destroy(pearlCrack);
        }

        void Update()
        {
            float dt = Time.deltaTime;
            if (dangerAudio) dangerAudio.volume = awareness * .28f;
            feedback = Mathf.MoveTowards(feedback, 0f, dt * .85f);
            if (playerDead || cover.IsCovering) return;
            if (defeated)
            {
                if (!leaving && cinematicFocus <= 0f &&
                    (Player.position - exitMarker.position).sqrMagnitude < exitRadius * exitRadius)
                {
                    leaving = true;
                    PausePlayerInput();
                    exit.Travel();
                }
                return;
            }
            if (!dragon.RigReady || !guardian.Ready) return;

            if (dragon.InEncounterRetreat)
            {
                if (soundedOnDeparture != dragon.DepartureSequence && dragon.ReturnSeconds <= returnWarning)
                {
                    soundedOnDeparture = dragon.DepartureSequence;
                    feedback = .53f;
                    PlayCue(wingRush, .68f);
                }
                sheltered = HasCover(PlayerEye, dragon.HeadPosition);
                RecoverAwareness(dt);
                return;
            }

            Vector3 eye = PlayerEye, head = dragon.HeadPosition;
            sheltered = HasCover(eye, head);
            if (sheltered || !WithinThreatRange(eye, head))
            {
                RecoverAwareness(dt);
                return;
            }

            awareness = Mathf.Min(1f, awareness + dt / exposedSeconds);
            bool nearPearl = (Player.position - PearlCenter).sqrMagnitude <= pearlDangerRadius * pearlDangerRadius;
            if (awareness >= 1f || nearPearl && Vector3.Angle(dragon.HeadForward, eye - head) <= sightHalfAngle && !Blocked(head, eye))
                BeginDeath();
        }

        void RecoverAwareness(float dt) => awareness = Mathf.MoveTowards(awareness, 0f, awarenessRecovery * dt);

        bool WithinThreatRange(Vector3 eye, Vector3 head)
        {
            Vector3 delta = head - eye;
            delta.y = 0f;
            if (delta.sqrMagnitude > detectionDistance * detectionDistance) return false;
            return Vector3.Dot(eye - patrolRoute.PearlAt(0f), patrolRoute.Forward(0f)) >= 0f &&
                Vector3.Dot(eye - patrolRoute.PearlAt(patrolRoute.Length), patrolRoute.Forward(patrolRoute.Length)) <= 0f;
        }

        bool HasCover(Vector3 eye, Vector3 head)
        {
            for (int i = 0; i < patrolRoute.ShelterCount; i++)
            {
                var shelter = patrolRoute.GetShelter(i);
                if (shelter.UnderRoof(eye) || shelter.BehindStone(eye, head)) return true;
            }
            return false;
        }

        bool Blocked(Vector3 from, Vector3 to, float maxDistance = float.PositiveInfinity)
        {
            Vector3 ray = to - from;
            float length = Mathf.Min(ray.magnitude, maxDistance);
            if (length <= .02f) return false;
            int count = Physics.RaycastNonAlloc(from, ray.normalized, rayHits, length, levelGeometry, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                var hit = rayHits[i].collider;
                if (hit != capsule && hit != pearlCollider && !hit.transform.IsChildOf(dragon.transform))
                    return true;
            }
            return false;
        }

        void OnSlashContact(MotionLabGuardian actor, MotionLabGuardian.Clip attack)
        {
            if (actor != guardian || defeated || playerDead || cover.IsCovering) return;
            Vector3 center = PearlCenter;
            Vector3 origin = Player.position + Vector3.up * .96f;
            Vector3 toPearl = center - origin;
            Vector3 flat = Vector3.ProjectOnPlane(toPearl, Vector3.up);
            float radius = pearlCollider.bounds.extents.x;
            float reach = strikeReach + radius;
            if (toPearl.sqrMagnitude > reach * reach || Mathf.Abs(toPearl.y) > radius + .7f ||
                flat.sqrMagnitude > .04f && Vector3.Dot(Player.forward, flat.normalized) < .42f ||
                Blocked(origin, center)) return;

            Vector3 normal = toPearl.sqrMagnitude > .0001f ? -toPearl.normalized : -Player.forward;
            Vector3 contact = center + normal * radius;
            bool addsCrack = dragon.InEncounterRetreat && crackedOnDeparture != dragon.DepartureSequence;
            PlayCue(addsCrack ? pearlCrack : pearlImpact, addsCrack ? .83f : .58f);
            feedback = .28f;
            if (addsCrack)
            {
                crackedOnDeparture = dragon.DepartureSequence;
                strikes++;
                if (strikes == RequiredStrikes)
                {
                    Win(contact, normal);
                    return;
                }
                pearl.SetStage((SpringPearlPulse.Stage)strikes);
            }
            pearl.PlayHit(contact, normal);
            if (!dragon.PearlRolling)
            {
                pearlImpactAxis = Vector3.Cross(Vector3.up, normal).normalized;
                impactTime = .34f;
            }
        }

        void OnPearlPushed(bool right)
        {
            if (defeated || playerDead || !dragon.PearlRolling) return;
            if (Vector3.SqrMagnitude(Player.position - PearlCenter) <= 28f * 28f)
                feedback = Mathf.Max(feedback, .19f);
        }

        void BeginDeath()
        {
            playerDead = true;
            awareness = 0f;
            PausePlayerInput();
            cinematicFocus = .8f;
            dragon.LungeAt(PlayerEye);
            PlayCue(lungeSound, .88f);
            StartCoroutine(DeathSequence());
        }

        IEnumerator DeathSequence()
        {
            while (!dragon.ScriptedMotionDone) yield return null;
            cinematicFocus = 0f;
            cover.Run(YinYangCover.Kind.Yin, RestartUnderCover, () =>
            {
                playerDead = false;
                ResumePlayerInput();
            });
        }

        IEnumerator RestartUnderCover()
        {
            bool capsuleEnabled = capsule && capsule.enabled;
            if (capsule) capsule.enabled = false;
            Player.SetPositionAndRotation(spawnPosition, spawnRotation);
            guardian.ResetPose();
            if (capsule) capsule.enabled = capsuleEnabled;
            if (viewCamera && viewCamera.TryGetComponent<SpringFollowCamera>(out var follow)) follow.Face(spawnRotation.eulerAngles.y);
            ResetEncounter(true);
            yield return null;
        }

        void ResetEncounter(bool restart)
        {
            awareness = feedback = impactTime = 0f;
            sheltered = false;
            crackedOnDeparture = soundedOnDeparture = -1;
            strikes = 0;
            if (!restart) return;
            pearl.transform.SetPositionAndRotation(pearlStartPosition, pearlStartRotation);
            pearlWobble = Quaternion.identity;
            pearlCollider.enabled = true;
            pearl.SetStage(SpringPearlPulse.Stage.Intact);
            Physics.SyncTransforms();
            dragon.ResetForEncounter();
        }

        void Win(Vector3 contact, Vector3 normal)
        {
            defeated = true;
            awareness = impactTime = 0f;
            pearlCollider.enabled = false;
            pearl.PlayShatter(contact, normal);
            PausePlayerInput();
            cinematicFocus = .56f;
            dragon.CollapseBy(PearlCenter, fallDuration);
            StartCoroutine(VictorySequence());
        }

        IEnumerator VictorySequence()
        {
            while (!dragon.ScriptedMotionDone) yield return null;
            cinematicFocus = 0f;
            PlayCue(finalImpact, .72f);
            cover.Run(YinYangCover.Kind.Yang, MarkVictory, ResumePlayerInput);
        }

        IEnumerator MarkVictory()
        {
            pearl.gameObject.SetActive(false);
            SeasonProgress.MarkDefeated(Season.Spring);
            yield return null;
        }

        void PausePlayerInput()
        {
            guardianInputWasEnabled = guardian.InputEnabled;
            guardian.InputEnabled = false;
        }

        void ResumePlayerInput() => guardian.InputEnabled = guardianInputWasEnabled;

        void LateUpdate()
        {
            if (pearl && pearl.gameObject.activeInHierarchy)
            {
                if (!dragon.PearlRolling && (impactTime > 0f || pearlWobble != Quaternion.identity))
                {
                    pearl.transform.rotation *= Quaternion.Inverse(pearlWobble);
                    impactTime = Mathf.Max(0f, impactTime - Time.deltaTime);
                    float angle = Mathf.Sin((.34f - impactTime) * 50f) * 13f * impactTime / .34f;
                    pearlWobble = Quaternion.AngleAxis(angle, Quaternion.Inverse(pearl.transform.rotation) * pearlImpactAxis);
                    pearl.transform.rotation *= pearlWobble;
                }
                else pearlWobble = Quaternion.identity;
            }

            if (!viewCamera || cover.IsCovering) return;
            if (cinematicFocus > 0f)
            {
                Vector3 direction = dragon.HeadPosition - viewCamera.transform.position;
                if (direction.sqrMagnitude > .1f)
                    viewCamera.transform.rotation = Quaternion.Slerp(viewCamera.transform.rotation,
                        Quaternion.LookRotation(direction), cinematicFocus);
            }
            float amount = .55f * awareness + feedback;
            if (amount < .01f) return;
            float t = Time.unscaledTime;
            viewCamera.transform.position += new Vector3(Mathf.PerlinNoise(t * 16f, 1.7f) - .5f,
                Mathf.PerlinNoise(7.4f, t * 19f) - .5f, 0f) * (.09f * amount);
        }

        void BuildAudio()
        {
            cues = gameObject.AddComponent<AudioSource>();
            cues.playOnAwake = false;
            cues.spatialBlend = 0f;
            dangerAudio = gameObject.AddComponent<AudioSource>();
            dangerAudio.playOnAwake = false;
            dangerAudio.spatialBlend = 0f;
            dangerAudio.loop = true;
            dangerAudio.volume = 0f;
            dangerNoise = MakeCue("Qinglong · danger hiss", false);
            pearlCrack = MakeCue("Qinglong · pearl fracture", true);
            dangerAudio.clip = dangerNoise;
            dangerAudio.Play();
        }

        static AudioClip MakeCue(string title, bool crack)
        {
            const int sampleRate = 22050;
            var samples = new float[crack ? 7938 : sampleRate];
            var random = new System.Random(crack ? 9713 : 38471);
            float filtered = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                float t = i / (float)sampleRate;
                float noise = (float)random.NextDouble() * 2f - 1f;
                filtered = Mathf.Lerp(filtered, noise, .18f);
                if (crack)
                {
                    float snap = Mathf.Exp(-t * 48f) + .44f * Mathf.Exp(-Mathf.Abs(t - .046f) * 150f);
                    float ring = Mathf.Sin(2f * Mathf.PI * 1364f * t) + .51f * Mathf.Sin(2f * Mathf.PI * 2227f * t);
                    samples[i] = noise * snap * .32f + ring * Mathf.Exp(-21f * t) * .065f;
                }
                else
                    samples[i] = .27f * filtered + .025f * Mathf.Sin(2f * Mathf.PI * 64f * t);
            }
            var clip = AudioClip.Create(title, samples.Length, 1, sampleRate, false);
            clip.SetData(samples, 0);
            return clip;
        }

        void PlayCue(AudioClip clip, float volume)
        {
            if (cues && clip) cues.PlayOneShot(clip, volume);
        }

    }
}
