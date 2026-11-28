using UnityEngine;

namespace ShadowTan.Player
{
    // Физическое тело на время виса в режиме FlyWithTarget (§9.6.8). Rigidbody героини подвешен
    // ConfigurableJoint к кинематическому телу, которое повторяет якорь цели: при разгоне, торможении
    // и поворотах цели тело отстаёт и раскачивается, затем успокаивается.
    // Rigidbody живут на отдельных объектах вне иерархии героини: героиня сама читает из них наклон.
    [DisallowMultipleComponent]
    public sealed class HangPhysics : MonoBehaviour
    {
        // Капсула тела для тензора инерции: у тела нет коллайдера, Unity не посчитает его сама.
        const float BodyRadius = 0.3f;
        const float BodyHeight = 1.7f;
        const int SolverIterations = 12;

        PlayerConfig config;
        Rigidbody anchorBody;
        Rigidbody body;
        ConfigurableJoint joint;
        Transform anchor;

        public bool IsActive => joint != null && anchor != null;

        // Интерполированный наклон тела для кадра отрисовки.
        public Quaternion BodyRotation => body.transform.rotation;

        public void Configure(PlayerConfig playerConfig) => config = playerConfig;

        // gripLocal — точка хвата в осях героини; в момент вызова героиня уже притянута к якорю.
        public void Begin(Transform targetAnchor, Vector3 gripLocal, Vector3 anchorVelocity)
        {
            if (config == null || targetAnchor == null) return;
            if (IsActive) End();
            EnsureBodies();

            anchor = targetAnchor;
            anchorBody.gameObject.SetActive(true);
            body.gameObject.SetActive(true);
            Place(anchorBody, anchor.position, anchor.rotation);
            Place(body, transform.position, transform.rotation);

            body.mass = Mathf.Max(1f, config.hangBodyMass);
            body.linearDamping = Mathf.Max(0f, config.hangAirDrag);
            body.angularDamping = 0f;
            body.centerOfMass = Vector3.up * config.hangCenterOfMassHeight;
            body.inertiaTensor = CapsuleInertia(body.mass);
            body.inertiaTensorRotation = Quaternion.identity;
            body.linearVelocity = anchorVelocity;
            body.angularVelocity = Vector3.zero;

            joint = body.gameObject.AddComponent<ConfigurableJoint>();
            joint.autoConfigureConnectedAnchor = false;
            joint.connectedBody = anchorBody;
            joint.anchor = gripLocal;
            joint.connectedAnchor = anchorBody.transform.InverseTransformPoint(transform.TransformPoint(gripLocal));
            joint.axis = Vector3.right;
            joint.secondaryAxis = Vector3.up;

            // Руки не тянутся: хват — жёсткая точка. Вокруг вертикали тело не крутится, смотрит вместе с целью.
            joint.xMotion = ConfigurableJointMotion.Locked;
            joint.yMotion = ConfigurableJointMotion.Locked;
            joint.zMotion = ConfigurableJointMotion.Locked;
            joint.angularXMotion = ConfigurableJointMotion.Limited;
            joint.angularYMotion = ConfigurableJointMotion.Locked;
            joint.angularZMotion = ConfigurableJointMotion.Limited;

            var limit = Mathf.Clamp(config.hangSwingLimit, 0f, 177f);
            joint.lowAngularXLimit = new SoftJointLimit { limit = -limit };
            joint.highAngularXLimit = new SoftJointLimit { limit = limit };
            joint.angularZLimit = new SoftJointLimit { limit = limit };

            var damping = new JointDrive
            {
                positionSpring = 0f,
                positionDamper = Mathf.Max(0f, config.hangSwingDamping),
                maximumForce = float.MaxValue
            };
            joint.rotationDriveMode = RotationDriveMode.XYAndZ;
            joint.angularXDrive = damping;
            joint.angularYZDrive = damping;
        }

        // Возвращает скорость, с которой героиня уходит в падение.
        public Vector3 End()
        {
            if (body == null) return Vector3.zero;

            var velocity = joint != null ? body.linearVelocity : Vector3.zero;
            if (joint != null) Destroy(joint);
            joint = null;
            anchor = null;
            body.gameObject.SetActive(false);
            anchorBody.gameObject.SetActive(false);

            if (config == null) return Vector3.zero;
            velocity *= config.hangReleaseVelocityScale;
            velocity.y = Mathf.Min(velocity.y, 0f);
            return velocity;
        }

        void FixedUpdate()
        {
            if (!IsActive) return;
            anchorBody.MovePosition(anchor.position);
            anchorBody.MoveRotation(anchor.rotation);
        }

        void OnDisable()
        {
            if (IsActive) End();
        }

        void OnDestroy()
        {
            if (anchorBody != null) Destroy(anchorBody.gameObject);
            if (body != null) Destroy(body.gameObject);
        }

        void EnsureBodies()
        {
            if (body != null) return;

            anchorBody = CreateBody($"{name} HangAnchor");
            anchorBody.isKinematic = true;

            body = CreateBody($"{name} HangBody");
            body.useGravity = true;
            body.solverIterations = SolverIterations;
        }

        static Rigidbody CreateBody(string objectName)
        {
            var go = new GameObject(objectName) { hideFlags = HideFlags.DontSave };
            go.SetActive(false);
            var rigidbody = go.AddComponent<Rigidbody>();
            rigidbody.interpolation = RigidbodyInterpolation.Interpolate;
            return rigidbody;
        }

        static void Place(Rigidbody rigidbody, Vector3 position, Quaternion rotation)
        {
            rigidbody.transform.SetPositionAndRotation(position, rotation);
            rigidbody.position = position;
            rigidbody.rotation = rotation;
        }

        static Vector3 CapsuleInertia(float mass)
        {
            var side = mass * (3f * BodyRadius * BodyRadius + BodyHeight * BodyHeight) / 12f;
            var axial = mass * BodyRadius * BodyRadius * 0.5f;
            return new Vector3(side, axial, side);
        }
    }
}
