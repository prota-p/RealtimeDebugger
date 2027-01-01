using UnityEngine;

namespace UnityDebuggee
{
    /// <summary>Health of a tank. Decreases on hits, and the tank is treated as destroyed when it runs out.</summary>
    /// <remarks>
    /// Health is separate from the tank classes in order to keep the judgment of destruction in one place.
    /// Each tank points to this component in the Inspector.
    /// </remarks>
    public class TankHealth : MonoBehaviour
    {
        /// <summary>Initial health.</summary>
        public int MaxHitPoints = 2;

        private int _hitPoints;
        private int _damageTaken;

        /// <summary>Whether the health has run out.</summary>
        public bool IsDown => _hitPoints <= 0;

        private void Awake()
        {
            _hitPoints = MaxHitPoints;
        }

        /// <summary>Reduces the health by the amount of the hit.</summary>
        public void ApplyDamage(int amount)
        {
            _damageTaken += amount;
            _hitPoints -= amount;
        }
    }
}
