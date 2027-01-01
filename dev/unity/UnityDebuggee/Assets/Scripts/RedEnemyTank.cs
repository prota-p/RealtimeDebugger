using System.Collections;
using UnityEngine;

namespace UnityDebuggee
{
    /// <summary>A tank that patrols in a square and fires at the end of each side.</summary>
    /// <remarks>
    /// Writes the steps "go east → stop → go south → stop …" straightforwardly as coroutines.
    /// </remarks>
    public class RedEnemyTank : MonoBehaviour
    {
        /// <summary>Health. Set in the Inspector.</summary>
        public TankHealth Health;

        /// <summary>The turret. Rotated only when aiming.</summary>
        public Transform Turret;

        /// <summary>The tip of the barrel.</summary>
        public Transform Muzzle;

        /// <summary>The shell to fire.</summary>
        public GameObject ShellPrefab;

        /// <summary>The target to aim at.</summary>
        public Transform Target;

        /// <summary>Movement speed.</summary>
        public float MoveSpeed = 4f;

        /// <summary>Turning speed of the hull (degrees per second).</summary>
        public float TurnSpeed = 160f;

        /// <summary>Seconds spent moving along one side.</summary>
        /// <remarks>
        /// Bounded by seconds, not by distance. With distance, the tank could not finish the side when pushed back by cover,
        /// and the patrol would stay stopped on that side.
        /// </remarks>
        public float LegSeconds = 2.2f;

        /// <summary>Seconds to stop at the end of a side.</summary>
        public float PauseSeconds = 0.5f;

        /// <summary>A shell that comes within this distance is treated as a hit.</summary>
        public float HitRadius = 1.7f;

        private TankBody _body;
        private int _lapCount;

        private void Start()
        {
            _body = GetComponent<TankBody>();

            StartCoroutine(Patrol());
            StartCoroutine(WatchDamage());
        }

        /// <summary>Keeps going around in a square.</summary>
        private IEnumerator Patrol()
        {
            for (; ; )
            {
                yield return MoveFor(Vector3.right, LegSeconds);
                yield return Hold(PauseSeconds);

                yield return MoveFor(Vector3.back, LegSeconds);
                yield return Hold(PauseSeconds);

                yield return MoveFor(Vector3.left, LegSeconds);
                yield return Hold(PauseSeconds);

                yield return MoveFor(Vector3.forward, LegSeconds);
                yield return Hold(PauseSeconds);

                _lapCount++;
            }
        }

        /// <summary>Moves in the given direction while turning to face it.</summary>
        private IEnumerator MoveFor(Vector3 direction, float seconds)
        {
            var wanted = Quaternion.LookRotation(direction);
            var elapsed = 0f;

            while (elapsed < seconds)
            {
                elapsed += Time.deltaTime;

                transform.rotation = Quaternion.RotateTowards(transform.rotation, wanted, TurnSpeed * Time.deltaTime);
                transform.position = Resolve(transform.position + (direction * (MoveSpeed * Time.deltaTime)));

                yield return null;
            }
        }

        /// <summary>Stops, points the turret at the target, and fires when it has aimed.</summary>
        private IEnumerator Hold(float seconds)
        {
            var elapsed = 0f;

            while (elapsed < seconds)
            {
                elapsed += Time.deltaTime;
                PointTurretAtTarget();

                yield return null;
            }

            yield return FireOnce();
        }

        /// <summary>Rotates the turret a little toward the target.</summary>
        private void PointTurretAtTarget()
        {
            if (Turret == null || Target == null)
            {
                return;
            }

            var direction = Flatten(Target.position - Turret.position);

            if (direction.sqrMagnitude < 0.0001f)
            {
                return;
            }

            Turret.rotation = Quaternion.RotateTowards(
                Turret.rotation, Quaternion.LookRotation(direction), 200f * Time.deltaTime);
        }

        private IEnumerator FireOnce()
        {
            var rotation = Turret != null ? Turret.rotation : transform.rotation;
            var origin = Muzzle != null ? Muzzle.position : transform.position + (rotation * Vector3.forward * 1.6f);

            var shell = Instantiate(ShellPrefab, origin, rotation);
            shell.GetComponent<Shell>().Faction = ShellFaction.Enemy;

            yield return null;
        }

        /// <summary>Looks for a flying shell that hits this tank, and passes it to the hit processing when it hits.</summary>
        private IEnumerator WatchDamage()
        {
            for (; ; )
            {
                var incoming = FindIncomingShell();

                if (incoming != null)
                {
                    yield return TakeHit(incoming);
                }

                yield return null;
            }
        }

        private Shell FindIncomingShell()
        {
            for (var i = 0; i < Shell.Active.Count; i++)
            {
                var shell = Shell.Active[i];

                // Does not die from friendly shells (separated by faction)
                if (shell == null || shell.Faction != ShellFaction.Player)
                {
                    continue;
                }

                if (Vector3.Distance(shell.transform.position, transform.position) <= HitRadius)
                {
                    return shell;
                }
            }

            return null;
        }

        /// <summary>Was hit. Reduces the health, and is destroyed when it runs out.</summary>
        private IEnumerator TakeHit(Shell shell)
        {
            shell.Consume();

            if (Health == null)
            {
                yield break;
            }

            Health.ApplyDamage(1);

            yield return Jolt();

            if (Health.IsDown)
            {
                yield return Destroyed();
            }
        }

        /// <summary>A momentary swelling to show the hit.</summary>
        private IEnumerator Jolt()
        {
            var original = transform.localScale;
            transform.localScale = original * 1.12f;

            yield return Wait(0.08f);

            transform.localScale = original;
        }

        /// <summary>Was destroyed. Sinks while tilting, and disappears.</summary>
        private IEnumerator Destroyed()
        {
            var elapsed = 0f;

            while (elapsed < 0.5f)
            {
                elapsed += Time.deltaTime;
                transform.position += Vector3.down * (1.4f * Time.deltaTime);
                transform.Rotate(0f, 0f, 90f * Time.deltaTime);

                yield return null;
            }

            Destroy(gameObject);
        }

        /// <summary>The position pushed out of the obstacles and the other tank bodies. Unchanged if there is no tank body.</summary>
        private Vector3 Resolve(Vector3 wanted)
        {
            return _body != null ? Battlefield.PushOut(_body, wanted) : wanted;
        }

        private static Vector3 Flatten(Vector3 v)
        {
            v.y = 0f;
            return v;
        }

        private IEnumerator Wait(float seconds)
        {
            var elapsed = 0f;

            while (elapsed < seconds)
            {
                elapsed += Time.deltaTime;

                yield return null;
            }
        }
    }
}
