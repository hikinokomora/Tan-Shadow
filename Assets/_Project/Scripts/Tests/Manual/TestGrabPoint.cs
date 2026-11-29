using System;
using ShadowTan.Core.Contracts;
using UnityEngine;

namespace ShadowTan.Tests.Manual
{
    // Тестовая цель зацепа для песочницы. Не поднимает героиню: зацеп по правилам I-1 только удерживает
    // или переносит вместе с колоссом. Раскачка по синусу нужна для проверки инерции тела (§9.6.8);
    // при нулевой амплитуде точка стоит на месте.
    public sealed class TestGrabPoint : MonoBehaviour, IGrabTarget
    {
        [Tooltip("Амплитуда раскачки, м; ноль — точка неподвижна")]
        [SerializeField] Vector3 swayAmplitude;
        [Tooltip("Период раскачки, с")]
        [SerializeField] float swayPeriod = 3f;

        Vector3 origin;

        public GrabMode Mode => GrabMode.FlyWithTarget;
        public Transform Anchor => transform;
        public bool AllowsAttack => true;
        public event Action Shaken;

        public bool CanGrab(IPlayerQuery player) => true;

        public void OnGrabbed() => Debug.Log($"{name}: OnGrabbed", this);

        public void OnReleased() => Debug.Log($"{name}: OnReleased", this);

        void Awake() => origin = transform.position;

        void Update()
        {
            if (swayAmplitude == Vector3.zero || swayPeriod <= 0f) return;
            transform.position = origin + swayAmplitude * Mathf.Sin(Time.time * 2f * Mathf.PI / swayPeriod);
        }

        [ContextMenu("Shake")]
        void Shake() => Shaken?.Invoke();
    }
}
