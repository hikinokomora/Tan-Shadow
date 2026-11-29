using UnityEngine;

namespace ShadowTan.Player
{
    // Клипы Guardian (Generic, Rigify) несут перемещение в кости root: бег уезжает вперёд, нырок — на полтора метра.
    // Героиню двигает PlayerMotor, поэтому после Animator модель сдвигается так, чтобы root оставался
    // в точке привязки (§9.7). Компонент висит на Visual и двигает дочернюю модель с Animator.
    [DefaultExecutionOrder(-100)]
    [DisallowMultipleComponent]
    public sealed class VisualRootLock : MonoBehaviour
    {
        [Tooltip("Дочерний объект модели с Animator; его смещение компенсирует перемещение root")]
        [SerializeField] Transform model;
        [Tooltip("Кость, которая несёт перемещение клипа")]
        [SerializeField] Transform root;
        [Tooltip("Положение root в осях Visual в позе привязки")]
        [SerializeField] Vector3 rootBindLocal;

        Vector3 modelBindLocal;

        public void Configure(Transform modelTransform, Transform rootBone, Vector3 bindLocal)
        {
            model = modelTransform;
            root = rootBone;
            rootBindLocal = bindLocal;
        }

        void Awake()
        {
            if (model != null) modelBindLocal = model.localPosition;
        }

        void OnDisable()
        {
            if (model != null) model.localPosition = modelBindLocal;
        }

        void LateUpdate()
        {
            if (model == null || root == null) return;
            model.localPosition -= transform.InverseTransformPoint(root.position) - rootBindLocal;
        }
    }
}
