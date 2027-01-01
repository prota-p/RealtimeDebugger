using UnityEngine;

namespace UnityDebuggee
{
    /// <summary>Registers the tank body as a circle. Used so that tanks do not overlap each other or the obstacles.</summary>
    /// <remarks>
    /// The body is longer front to back but is approximated by a circle. Exact rectangle-to-rectangle checks are not needed (slight sinking in
    /// stays small enough not to be visible). The side that moves goes through <see cref="Battlefield.PushOut"/>.
    /// </remarks>
    public class TankBody : MonoBehaviour
    {
        /// <summary>Radius of the tank body.</summary>
        public float Radius = 1.5f;

        private void OnEnable()
        {
            Battlefield.Bodies.Add(this);
        }

        private void OnDisable()
        {
            Battlefield.Bodies.Remove(this);
        }
    }
}
