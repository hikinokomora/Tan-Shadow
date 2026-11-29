using NUnit.Framework;
using ShadowTan.Player;
using UnityEngine;

namespace ShadowTan.Tests
{
    public class DiveDodgeTests
    {
        PlayerConfig config;

        [SetUp]
        public void SetUp() => config = ScriptableObject.CreateInstance<PlayerConfig>();

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(config);

        [Test]
        public void Preparation_DoesNotMove()
        {
            Assert.AreEqual(0f, config.DiveTravel(0f));
            Assert.AreEqual(0f, config.DiveTravel(config.diveTakeoffTime));
        }

        [Test]
        public void Recovery_DoesNotSlide()
        {
            Assert.AreEqual(config.rollDistance, config.DiveTravel(config.diveSlideEndTime), 0.0001f);
            Assert.AreEqual(config.rollDistance, config.DiveTravel(10f), 0.0001f);
        }

        [TestCase(30)]
        [TestCase(60)]
        [TestCase(144)]
        public void IntegratedTravel_IsFrameRateIndependent(int fps)
        {
            var distance = 0f;
            var elapsed = 0f;
            var previousSpeed = float.PositiveInfinity;
            for (var frame = 1; frame <= fps * 3; frame++)
            {
                var next = (float)frame / fps;
                var delta = config.DiveTravel(next) - config.DiveTravel(elapsed);
                Assert.GreaterOrEqual(delta, 0f);
                if (elapsed >= config.diveTakeoffTime)
                {
                    var speed = delta * fps;
                    Assert.LessOrEqual(speed, previousSpeed + 0.001f);
                    previousSpeed = speed;
                }
                distance += delta;
                elapsed = next;
            }
            Assert.AreEqual(config.rollDistance, distance, 0.0001f);
        }
    }
}
