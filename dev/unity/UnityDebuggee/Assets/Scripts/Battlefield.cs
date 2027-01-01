using System.Collections.Generic;
using UnityEngine;

namespace UnityDebuggee
{
    /// <summary>Registry of the obstacles and tank bodies on the battlefield. The push-out calculations are gathered here.</summary>
    /// <remarks>
    /// The physics engine (Rigidbody / Collider / Layer) is not used. Distance and rectangle checks are enough.
    /// Push-out only "moves back by the amount of overlap" and has no velocity or repulsion
    /// (the only purpose is that tanks do not look sunk into things).
    /// </remarks>
    public static class Battlefield
    {
        /// <summary>Walls and cover (treated as axis-aligned rectangles).</summary>
        public static readonly List<Obstacle> Obstacles = new List<Obstacle>();

        /// <summary>Tank bodies (treated as circles).</summary>
        public static readonly List<TankBody> Bodies = new List<TankBody>();

        /// <summary>Returns the position pushed out of the obstacles and the other tank bodies.</summary>
        public static Vector3 PushOut(TankBody self, Vector3 position)
        {
            for (var i = 0; i < Obstacles.Count; i++)
            {
                var obstacle = Obstacles[i];

                if (obstacle == null)
                {
                    continue;
                }

                position = obstacle.PushOut(position, self.Radius);
            }

            for (var i = 0; i < Bodies.Count; i++)
            {
                var other = Bodies[i];

                if (other == null || other == self)
                {
                    continue;
                }

                position = PushOutOfBody(position, self.Radius, other);
            }

            return position;
        }

        /// <summary>If it overlaps the other tank body, moves it away by the amount of overlap.</summary>
        private static Vector3 PushOutOfBody(Vector3 position, float radius, TankBody other)
        {
            var away = position - other.transform.position;
            away.y = 0f;

            var overlap = radius + other.Radius - away.magnitude;

            if (overlap <= 0f)
            {
                return position;
            }

            if (away.sqrMagnitude < 0.0001f)
            {
                // When they overlap completely, the direction cannot be determined, so move away in an arbitrary direction
                away = Vector3.right;
            }

            return position + away.normalized * overlap;
        }
    }
}
