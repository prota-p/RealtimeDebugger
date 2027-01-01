using System.Collections;
using UnityEngine;

namespace UnityDebuggee
{
    /// <summary>A tank that does not move from its place, and tracks and shoots its target with only the turret.</summary>
    public class BlueEnemyTank : MonoBehaviour
    {
        /// <summary>The target to aim at.</summary>
        public Transform Target;

        /// <summary>The turret.</summary>
        public Transform Turret;

        /// <summary>The tip of the barrel.</summary>
        public Transform Muzzle;

        /// <summary>The shell to fire.</summary>
        public GameObject ShellPrefab;

        /// <summary>Health. Set in the Inspector.</summary>
        public TankHealth Health;

        /// <summary>Rotation speed of the turret (degrees per second).</summary>
        public float TurretSpeed = 85f;

        /// <summary>Fires when the aim comes within this angle.</summary>
        public float FireAngle = 14f;

        /// <summary>Seconds until the next shell can be fired.</summary>
        public float ReloadSeconds = 1.6f;

        /// <summary>A shell that comes within this distance is treated as a hit.</summary>
        public float HitRadius = 1.2f;

        private int _shotCount;

        private void Start()
        {
            StartCoroutine(Fight());
            StartCoroutine(WatchDamage());
        }

        /// <summary>Aims, fires, and waits for the reload.</summary>
        private IEnumerator Fight()
        {
            while (true)
            {
                if (Target == null || Turret == null)
                {
                    yield return null;
                    continue;
                }

                while (AimError() > FireAngle)
                {
                    TurnTurret();

                    yield return null;
                }

                yield return FireOnce();
                yield return Wait(ReloadSeconds);
            }
        }

        /// <summary>Angle difference between the turret and the direction of the target.</summary>
        private float AimError()
        {
            var direction = Flatten(Target.position - Turret.position);

            if (direction.sqrMagnitude < 0.0001f)
            {
                return 0f;
            }

            return Quaternion.Angle(Turret.rotation, Quaternion.LookRotation(direction));
        }

        private void TurnTurret()
        {
            var direction = Flatten(Target.position - Turret.position);

            if (direction.sqrMagnitude < 0.0001f)
            {
                return;
            }

            Turret.rotation = Quaternion.RotateTowards(
                Turret.rotation, Quaternion.LookRotation(direction), TurretSpeed * Time.deltaTime);
        }

        private IEnumerator FireOnce()
        {
            _shotCount++;

            var origin = Muzzle != null ? Muzzle.position : Turret.position + Turret.forward * 1.6f;
            var shell = Instantiate(ShellPrefab, origin, Turret.rotation);
            shell.GetComponent<Shell>().Faction = ShellFaction.Enemy;

            yield return Wait(0.2f);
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

        /// <summary>Was destroyed. Sinks while tilting, and disappears.</summary>
        private IEnumerator Destroyed()
        {
            var elapsed = 0f;

            while (elapsed < 0.5f)
            {
                elapsed += Time.deltaTime;
                transform.position += Vector3.down * (1.4f * Time.deltaTime);
                transform.Rotate(0f, 0f, -90f * Time.deltaTime);

                yield return null;
            }

            Destroy(gameObject);
        }

        /// <summary>A momentary swelling to show the hit.</summary>
        private IEnumerator Jolt()
        {
            var original = transform.localScale;
            transform.localScale = original * 1.15f;

            yield return Wait(0.1f);

            transform.localScale = original;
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
