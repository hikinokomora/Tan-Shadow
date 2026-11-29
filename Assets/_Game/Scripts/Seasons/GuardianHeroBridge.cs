using TanShadow.MotionMatchingLab;
using UnityEngine;
using UnityEngine.InputSystem;

namespace TanShadow.Seasons
{
    [RequireComponent(typeof(MotionLabGuardian), typeof(CharacterController))]
    public sealed class GuardianHeroBridge : HeroBridge
    {
        MotionLabGuardian guardian;
        CharacterController capsule;
        bool inputEnabled = true;
        bool carried;

        public override bool IsDodging => guardian != null && guardian.IsDiving;
        public override bool AttackPressed =>
            (Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame) ||
            (Keyboard.current != null && Keyboard.current.fKey.wasPressedThisFrame);

        void Awake()
        {
            guardian = GetComponent<MotionLabGuardian>();
            capsule = GetComponent<CharacterController>();
        }

        public override void SetInputEnabled(bool enabled)
        {
            inputEnabled = enabled;
            guardian.InputEnabled = enabled && !carried;
        }

        public override void Teleport(Vector3 position, Quaternion rotation)
        {
            bool active = capsule.enabled;
            capsule.enabled = false;
            transform.SetPositionAndRotation(position, rotation);
            capsule.enabled = active;
            if (!carried) guardian.ResetPose();
        }

        public override void SetCarried(bool value)
        {
            carried = value;
            guardian.InputEnabled = inputEnabled && !value;
            guardian.SetExternalCarry(value);
            capsule.enabled = !value;
        }
    }
}
