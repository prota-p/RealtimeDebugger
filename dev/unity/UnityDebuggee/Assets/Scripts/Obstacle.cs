using UnityEngine;

namespace UnityDebuggee
{
    /// <summary>A rectangle that cannot be passed through (wall, cover).</summary>
    /// <remarks>
    /// Treated as an axis-aligned rectangle, so the object it is attached to **must not be rotated** (rotating it makes the check wrong).
    /// The size is taken from the scale of the transform, so it does not need to be specified in the Inspector.
    /// </remarks>
    public class Obstacle : MonoBehaviour
    {
        /// <summary>Radius on the horizontal plane (X / Z).</summary>
        private Vector2 HalfExtents
        {
            get
            {
                var scale = transform.lossyScale;
                return new Vector2(scale.x * 0.5f, scale.z * 0.5f);
            }
        }

        private void OnEnable()
        {
            Battlefield.Obstacles.Add(this);
        }

        private void OnDisable()
        {
            Battlefield.Obstacles.Remove(this);
        }

        /// <summary>If a circle of radius radius overlaps this rectangle, returns the position pushed outside.</summary>
        public Vector3 PushOut(Vector3 position, float radius)
        {
            var center = transform.position;
            var half = HalfExtents;

            var offsetX = position.x - center.x;
            var offsetZ = position.z - center.z;

            // The nearest point inside the rectangle
            var nearestX = Mathf.Clamp(offsetX, -half.x, half.x);
            var nearestZ = Mathf.Clamp(offsetZ, -half.y, half.y);

            var gapX = offsetX - nearestX;
            var gapZ = offsetZ - nearestZ;
            var gapSquared = (gapX * gapX) + (gapZ * gapZ);

            if (gapSquared > radius * radius)
            {
                return position;
            }

            if (gapSquared > 0.000001f)
            {
                // The center of the circle is outside the rectangle. Move it away from the nearest point by the radius
                var scale = radius / Mathf.Sqrt(gapSquared);
                return new Vector3(
                    center.x + nearestX + (gapX * scale),
                    position.y,
                    center.z + nearestZ + (gapZ * scale));
            }

            // The center of the circle is inside the rectangle. Push it out through the nearest side
            return PushOutOfInside(position, center, half, offsetX, offsetZ, radius);
        }

        private static Vector3 PushOutOfInside(Vector3 position, Vector3 center, Vector2 half, float offsetX, float offsetZ, float radius)
        {
            var toRight = half.x - offsetX;
            var toLeft = offsetX + half.x;
            var toFar = half.y - offsetZ;
            var toNear = offsetZ + half.y;

            var nearest = Mathf.Min(Mathf.Min(toRight, toLeft), Mathf.Min(toFar, toNear));

            if (nearest == toRight)
            {
                return new Vector3(center.x + half.x + radius, position.y, position.z);
            }

            if (nearest == toLeft)
            {
                return new Vector3(center.x - half.x - radius, position.y, position.z);
            }

            if (nearest == toFar)
            {
                return new Vector3(position.x, position.y, center.z + half.y + radius);
            }

            return new Vector3(position.x, position.y, center.z - half.y - radius);
        }
    }
}
