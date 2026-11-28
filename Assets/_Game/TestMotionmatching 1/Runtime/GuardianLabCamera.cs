using UnityEngine;
using UnityEngine.InputSystem;

namespace TanShadow.MotionMatchingLab
{
    [DefaultExecutionOrder(-25)]
    public sealed class GuardianLabCamera : MonoBehaviour
    {
        const float DefaultPitch = 10f;
        const float PlayerFocus = 1.39f;
        const float Distance = 4.54f;
        const float CameraRadius = .20f;
        const float MinPitch = -25f;
        const float MaxPitch = 70f;

        [SerializeField] Transform target;
        [SerializeField, Min(.01f)] float lookSensitivity = .16f;

        readonly RaycastHit[] obstructions = new RaycastHit[16];
        Vector3 focus, velocity;
        float yaw, pitch = DefaultPitch;
        bool captured;

        public float Yaw => yaw;
        public bool MouseActionsEnabled { get; private set; }

        public void Configure(Transform player)
        {
            target = player;
            yaw = player.eulerAngles.y;
            pitch = DefaultPitch;
            Place(true);
        }

        void OnEnable()
        {
            yaw = transform.eulerAngles.y;
            pitch = Mathf.Clamp(Mathf.DeltaAngle(0f, transform.eulerAngles.x), MinPitch, MaxPitch);
            Place(true);
        }

        void OnDisable() => ReleaseMouse();

        void OnApplicationFocus(bool focused)
        {
            if (!focused)
                ReleaseMouse();
        }

        void Update()
        {
            MouseActionsEnabled = false;
            Mouse mouse = Mouse.current;
            if (!target || mouse == null)
                return;

            if (Keyboard.current?.escapeKey.wasPressedThisFrame == true)
            {
                ReleaseMouse();
                return;
            }

            if (Cursor.lockState != CursorLockMode.Locked)
            {
                captured = false;
                if (Application.isFocused && mouse.leftButton.wasPressedThisFrame)
                {
                    Cursor.lockState = CursorLockMode.Locked;
                    Cursor.visible = false;
                    captured = true;
                }
                return;
            }

            MouseActionsEnabled = captured;
            if (captured)
                Orbit(mouse.delta.ReadValue());
        }

        void Orbit(Vector2 delta)
        {
            yaw = Mathf.Repeat(yaw + delta.x * lookSensitivity, 360f);
            pitch = Mathf.Clamp(pitch - delta.y * lookSensitivity, MinPitch, MaxPitch);
        }

        void ReleaseMouse()
        {
            if (captured)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
            captured = MouseActionsEnabled = false;
        }

        void LateUpdate() => Place(false);

        void Place(bool immediate)
        {
            if (!target)
                return;

            Vector3 desiredFocus = target.position + Vector3.up * PlayerFocus;
            focus = immediate ? desiredFocus : Vector3.SmoothDamp(focus, desiredFocus, ref velocity, .105f);
            Quaternion view = Quaternion.Euler(pitch, yaw, 0f);
            Vector3 backwards = view * Vector3.back;
            float length = Distance;
            int count = Physics.SphereCastNonAlloc(focus, CameraRadius, backwards, obstructions, Distance,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = obstructions[i];
                if (!hit.transform.IsChildOf(target))
                    length = Mathf.Min(length, Mathf.Max(.18f, hit.distance - .06f));
            }
            transform.SetPositionAndRotation(focus + backwards * length, view);
        }
    }
}
