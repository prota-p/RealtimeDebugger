using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace UnityDebuggee
{
    /// <summary>The side that fired the shell.</summary>
    public enum ShellFaction
    {
        /// <summary>The tank being controlled.</summary>
        Player,

        /// <summary>An enemy tank.</summary>
        Enemy,
    }

    /// <summary>A shell. Moves forward and disappears when its lifetime runs out.</summary>
    /// <remarks>
    /// The side being shot judges hits itself by looking at <see cref="Active"/>. The physics engine
    /// (Rigidbody / Collider / Layer) is not used. A distance check is enough.
    /// </remarks>
    public class Shell : MonoBehaviour
    {
        /// <summary>The shells flying now.</summary>
        /// <remarks>
        /// Shared list for putting hit detection on the side being shot (the class of each tank).
        /// </remarks>
        public static readonly List<Shell> Active = new List<Shell>();

        /// <summary>Flight speed.</summary>
        public float Speed = 14f;

        /// <summary>Disappears naturally after this many seconds.</summary>
        public float LifeSeconds = 2.5f;

        /// <summary>Faction of the side that fired.</summary>
        /// <remarks>
        /// If judged only by "did I fire this shell", an enemy would die from a shell fired by another enemy. Separate by faction.
        /// </remarks>
        public ShellFaction Faction;

        private void OnEnable()
        {
            // Clean up destroyed leftovers before entering. When Play is restarted, Unity's domain reload
            // initializes statics, but this keeps leftovers from piling up even in environments where that is disabled
            // ([RuntimeInitializeOnLoadMethod] is not used because it requires a reference to Unity.Scripting).
            Active.RemoveAll(shell => shell == null);
            Active.Add(this);
        }

        private void OnDisable()
        {
            Active.Remove(this);
        }

        private void Start()
        {
            StartCoroutine(Fly());
        }

        /// <summary>Flies forward until its lifetime runs out.</summary>
        private IEnumerator Fly()
        {
            var elapsed = 0f;

            while (elapsed < LifeSeconds)
            {
                elapsed += Time.deltaTime;
                transform.position += transform.forward * (Speed * Time.deltaTime);

                yield return null;
            }

            Destroy(gameObject);
        }

        /// <summary>Disappears because it hit (called by the side being shot).</summary>
        public void Consume()
        {
            Destroy(gameObject);
        }
    }
}
