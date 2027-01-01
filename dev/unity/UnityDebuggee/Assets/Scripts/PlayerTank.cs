using System.Collections;
using UnityEngine;

namespace UnityDebuggee
{
    /// <summary>The tank that is controlled.</summary>
    /// <remarks>
    /// Only reading the input is in <see cref="Update"/> (input is missed unless it is read every frame).
    /// Firing, reloading, and being hit are coroutines.
    /// </remarks>
    public class PlayerTank : MonoBehaviour
    {
        /// <summary>Forward and backward speed.</summary>
        public float MoveSpeed = 5f;

        /// <summary>Turning speed (degrees per second).</summary>
        public float TurnSpeed = 110f;

        /// <summary>The tip of the barrel. Shells come out from here.</summary>
        public Transform Muzzle;

        /// <summary>The shell to fire.</summary>
        public GameObject ShellPrefab;

        /// <summary>Seconds until the next shell can be fired.</summary>
        public float ReloadSeconds = 0.45f;

        /// <summary>A shell that comes within this distance is treated as a hit.</summary>
        public float HitRadius = 1.2f;

        /// <summary>Returns to the initial position after being hit this many times.</summary>
        /// <remarks>
        /// One hit does not end it, because being sent back to the initial position by a single stray shell would make it impossible to move around the battlefield.
        /// </remarks>
        public int Endurance = 5;

        private TankBody _body;
        private Vector3 _spawnPosition;
        private Quaternion _spawnRotation;
        private bool _isLoaded = true;
        private int _shotCount;
        private int _damageTaken;

        private void Start()
        {
            _body = GetComponent<TankBody>();
            _spawnPosition = transform.position;
            _spawnRotation = transform.rotation;

            StartCoroutine(WatchDamage());
        }

        private void Update()
        {
            var forward = Input.GetAxisRaw("Vertical");
            var turn = Input.GetAxisRaw("Horizontal");

            if (forward != 0f)
            {
                transform.position = Resolve(transform.position + (transform.forward * (forward * MoveSpeed * Time.deltaTime)));
            }

            if (turn != 0f)
            {
                transform.Rotate(0f, turn * TurnSpeed * Time.deltaTime, 0f);
            }

            if (Input.GetKeyDown(KeyCode.Space) && _isLoaded)
            {
                StartCoroutine(Fire());
            }
        }

        /// <summary>Fires, and holds the next shell until the reload finishes.</summary>
        private IEnumerator Fire()
        {
            _isLoaded = false;
            _shotCount++;

            var origin = Muzzle != null ? Muzzle.position : transform.position + transform.forward * 1.6f;
            var shell = Instantiate(ShellPrefab, origin, transform.rotation);
            shell.GetComponent<Shell>().Faction = ShellFaction.Player;

            var reloaded = 0f;

            while (reloaded < ReloadSeconds)
            {
                reloaded += Time.deltaTime;

                yield return null;
            }

            _isLoaded = true;
        }

        /// <summary>Looks for a flying shell that hits this tank, and reduces the endurance when it hits.</summary>
        private IEnumerator WatchDamage()
        {
            while (true)
            {
                var incoming = FindIncomingShell();

                if (incoming != null)
                {
                    incoming.Consume();
                    _damageTaken++;

                    if (_damageTaken >= Endurance)
                    {
                        yield return Respawn();
                    }
                    else
                    {
                        yield return Jolt();
                    }
                }

                yield return null;
            }
        }

        /// <summary>A shell that has come to a position where it hits this tank. null if there is none.</summary>
        private Shell FindIncomingShell()
        {
            for (var i = 0; i < Shell.Active.Count; i++)
            {
                var shell = Shell.Active[i];

                // Does not die from friendly shells (separated by faction)
                if (shell == null || shell.Faction != ShellFaction.Enemy)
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

        /// <summary>A momentary swelling to show the hit.</summary>
        private IEnumerator Jolt()
        {
            var original = transform.localScale;
            transform.localScale = original * 1.15f;

            yield return Wait(0.08f);

            transform.localScale = original;
        }

        /// <summary>Returns the tank to the initial position and restores the endurance.</summary>
        private IEnumerator Respawn()
        {
            yield return Wait(0.3f);

            transform.position = _spawnPosition;
            transform.rotation = _spawnRotation;
            _damageTaken = 0;
        }

        /// <summary>The position pushed out of the obstacles and the other tank bodies. Unchanged if there is no tank body.</summary>
        private Vector3 Resolve(Vector3 wanted)
        {
            return _body != null ? Battlefield.PushOut(_body, wanted) : wanted;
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
