using System;
using UnityEngine;

namespace TanShadow.MotionMatchingLab
{
    [PreferBinarySerialization]
    public sealed class GuardianLocomotionData : ScriptableObject
    {
        public enum ClipRole { Idle, Start, Loop, Stop, Transition, Turn }
        public enum Direction { Forward, ForwardRight, Right, BackRight, Back, BackLeft, Left, ForwardLeft }

        [Serializable]
        public sealed class Entry
        {
            public string label;
            public Gait gait;
            public ClipRole role;
            public Direction direction, fromDirection;
            public Gait fromGait;
            public float authoredSpeed;
            public bool loop;
            public float length, sampleStep;
            public MotionFrame[] frames;
            public Quaternion[] rotations;
            public float[] footLifts;
            public float[] turnYaw;
            public float turnStart, turnEnd, turnAngle;
        }

        public const int BoneCount = 20;
        public const int LeftToe = 3, RightToe = 7;

        [SerializeField] Entry[] entries;
        [SerializeField] string[] bonePaths;
        [SerializeField] float idleToeHeight;

        public Entry[] Entries => entries;
        public string[] BonePaths => bonePaths;
        public float IdleToeHeight => idleToeHeight;

        public void SetData(Entry[] sourceEntries, string[] paths, float toeHeight)
        {
            entries = sourceEntries;
            bonePaths = paths;
            idleToeHeight = toeHeight;
        }
    }
}
