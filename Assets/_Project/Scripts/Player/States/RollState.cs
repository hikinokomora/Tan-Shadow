using ShadowTan.Core.Events;
using ShadowTan.Core.Services;
using UnityEngine;

namespace ShadowTan.Player
{
    public sealed class RollState : PlayerStateBase
    {
        public override PlayerStateId Id => PlayerStateId.Roll;

        float elapsed;
        Vector3 direction;
        bool tookOff;

        public override void Enter(PlayerController player)
        {
            base.Enter(player);

            player.Input.ConsumeBuffered(BufferedAction.Roll);
            direction = player.Input.MoveWorldDirection;
            if (direction.sqrMagnitude < 0.0001f) direction = player.transform.forward;
            direction.y = 0f;
            direction.Normalize();

            elapsed = 0f;
            tookOff = false;
            if (player.Config.diveDodge) player.Motor.SnapFace(direction);
            player.MarkRollUsed();
            player.Animator.TriggerRoll();
            EventBus.Publish(new PlayerRolled(direction));
        }

        public override void Tick(PlayerController player, float deltaTime)
        {
            var config = player.Config;
            if (config.diveDodge)
            {
                TickDive(player, deltaTime);
                return;
            }
            var remaining = config.rollDuration - elapsed;
            if (remaining <= 0f)
            {
                IsFinished = true;
                return;
            }

            var step = Mathf.Min(deltaTime, remaining);
            elapsed += step;

            if (config.rollSteerable)
            {
                var input = player.Input.MoveWorldDirection;
                if (input.sqrMagnitude > 0.0001f)
                {
                    direction = Vector3.RotateTowards(direction, input, config.turnSpeed * Mathf.Deg2Rad * step, 0f);
                }
            }

            var normalized = elapsed / config.rollDuration;
            player.Motor.MoveAt(direction * config.RollSpeed(normalized), step);
            player.Motor.Face(direction, config.turnSpeed, step);

            if (step >= remaining) IsFinished = true;
        }

        void TickDive(PlayerController player, float deltaTime)
        {
            if (deltaTime <= 0f) return;
            var config = player.Config;
            var before = elapsed;
            elapsed += deltaTime;

            // Подготовка не двигает капсулу. Разделяем кадр в момент толчка, чтобы FPS не менял дальность.
            if (!tookOff && elapsed >= config.diveTakeoffTime)
            {
                var preparation = Mathf.Max(0f, config.diveTakeoffTime - before);
                if (preparation > 0f) player.Motor.MoveAt(Vector3.zero, preparation);
                before = Mathf.Max(before, config.diveTakeoffTime);
                player.Motor.BeginDive(config.diveLiftSpeed);
                tookOff = true;
            }

            var step = elapsed - before;
            if (step > 0f)
            {
                var travel = config.DiveTravel(elapsed) - config.DiveTravel(before);
                player.Motor.MoveDive(direction * (travel / step), config.diveGravity, step);
            }

            // С уступа продолжаем падать, а не встаём в воздухе. Бег/атака недоступны до конца подъёма.
            IsFinished = elapsed >= config.rollDuration && player.Motor.IsGrounded;
        }
    }
}
