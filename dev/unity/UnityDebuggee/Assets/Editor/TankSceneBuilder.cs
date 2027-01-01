using System;
using UnityDebuggee;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityDebuggeeEditor
{
    /// <summary>
    /// Assembles the scene used as the subject of the real-environment tests (a tank battle) from a menu, and saves it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// `.unity` / `.prefab` files are YAML object graphs linked by fileID and GUID; editing them by hand
    /// breaks them easily, and the breakage is not known until Unity is opened. This script, not the scene, is
    /// the source of truth, so that even if the scene breaks, it can be recreated with one press of the menu.
    /// </para>
    /// <para>
    /// This script is in `Assets/Editor/`, so it goes into `Assembly-CSharp-Editor` and is not instrumented.
    /// What is instrumented is `Assets/Scripts/` on the game side (`Assembly-CSharp`).
    /// </para>
    /// </remarks>
    internal static class TankSceneBuilder
    {
        private const string ScenePath = "Assets/Scenes/TankScene.unity";
        private const string MaterialFolder = "Assets/Materials";
        private const string PrefabFolder = "Assets/Prefabs";
        private const string ShellPrefabPath = PrefabFolder + "/Shell.prefab";

        /// <summary>Length of one side of the battlefield. The walls and the patrol route are placed relative to this.</summary>
        /// <remarks>
        /// If it is too large, the tanks become small on screen, and neither the hull direction nor the turret movement can be read.
        /// Keep it near a size where "4 tanks are visible at the same time and the movement of each can be read".
        /// </remarks>
        private const float ArenaSize = 40f;

        /// <summary>Scale factor of the tanks. Makes them large enough to be recognized as tanks on screen.</summary>
        private const float TankScale = 1.8f;

        /// <summary>Camera position.</summary>
        /// <remarks>
        /// With a 30-degree field of view and a 45-degree downward angle at this distance, the four corners of the walls are at 95% of the screen width at 16:9, and at 16:10
        /// they go off screen. Take a distance at which the outer edge of the walls fits at both 16:10 and 4:3.
        /// </remarks>
        private static readonly Vector3 CameraPosition = new Vector3(0f, 50f, -55f);

        /// <summary>Camera angles.</summary>
        private static readonly Vector3 CameraAngles = new Vector3(45f, 0f, 0f);

        /// <summary>Height at which the hull sits.</summary>
        private const float TankY = 0.42f * TankScale;

        // --- Colors. Raise the saturation against the dark floor so that each tank can be told apart ---
        private static readonly Color FloorColor = new Color(0.13f, 0.15f, 0.18f);
        private static readonly Color GridColor = new Color(0.24f, 0.28f, 0.33f);
        private static readonly Color WallColor = new Color(0.30f, 0.33f, 0.38f);
        private static readonly Color BlockColor = new Color(0.42f, 0.45f, 0.50f);
        // The player's tank is achromatic, pushed to the extreme in brightness. The cover blocks (0.42..0.50) and the walls (0.30..0.38) are also
        // achromatic, so a middle gray would be buried in the battlefield
        private static readonly Color PlayerColor = new Color(0.86f, 0.88f, 0.92f);

        // The hues of the 2 enemy colors are set far apart, on opposite sides. The names (RedEnemyTank / BlueEnemyTank) are
        // the colors on screen as is, so the file names in the debugger's Explorer can be linked to the tanks without conversion
        private static readonly Color RedEnemyColor = new Color(0.90f, 0.24f, 0.22f);
        private static readonly Color BlueEnemyColor = new Color(0.26f, 0.50f, 0.95f);
        private static readonly Color TrackColor = new Color(0.14f, 0.15f, 0.17f);
        private static readonly Color BarrelColor = new Color(0.26f, 0.28f, 0.32f);
        private static readonly Color ShellColor = new Color(1f, 0.95f, 0.65f);

        /// <remarks>
        /// Public so that it can be called from `-executeMethod` (scene generation in batch mode;
        /// Unity accepts only public static).
        /// </remarks>
        [MenuItem("RTD/Build Tank Scene")]
        public static void BuildTankScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            CreateCamera();
            CreateLight();
            CreateFloor();
            CreateGrid();
            CreateWalls();
            CreateBlocks();

            var shellPrefab = CreateShellPrefab();
            var player = CreatePlayer(shellPrefab);

            // There are 2 enemies. Red can be defeated (patrols); blue cannot (stationary; no health is attached)
            CreateRedEnemy(shellPrefab, player.transform);
            CreateBlueEnemy(shellPrefab, player.transform);

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();

            Debug.Log($"[RTD] Generated TankScene: {ScenePath}");
        }

        private static void CreateCamera()
        {
            var camera = new GameObject("Main Camera").AddComponent<Camera>();
            camera.tag = "MainCamera";

            // Looks down diagonally with perspective projection. From directly above with orthographic projection, it would look 2D
            camera.orthographic = false;
            // Narrow the field of view and take distance. Moving closer with a wide angle makes the view frustum go past the back of the arena
            // and show empty space, and the top of the screen becomes wasted darkness (measured)
            camera.fieldOfView = 30f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.05f, 0.06f, 0.08f);

            // A fixed camera that fits the whole battlefield. Looking down at 45 degrees, the central line of sight hits the ground exactly at the origin
            camera.transform.position = CameraPosition;
            camera.transform.rotation = Quaternion.Euler(CameraAngles);

            // AddComponent<Camera>() does not add this. Without it, Unity gives a warning on every Play
            camera.gameObject.AddComponent<AudioListener>();

            // URP needs additional data per camera. In the editor GUI it is added automatically, but
            // in batch mode it is sometimes not added, so add it explicitly
            EnsureUrpCameraData(camera);
        }

        /// <summary>Attaches the additional data of URP (resolved by type name so that it does not crash even if the pipeline is not installed).</summary>
        private static void EnsureUrpCameraData(Camera camera)
        {
            var type = Type.GetType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime");

            if (type != null && camera.GetComponent(type) == null)
            {
                camera.gameObject.AddComponent(type);
            }
        }

        /// <summary>The additional URP data on the light side. Without it, the shadow settings stay at the defaults.</summary>
        private static void EnsureUrpLightData(Light light)
        {
            var type = Type.GetType("UnityEngine.Rendering.Universal.UniversalAdditionalLightData, Unity.RenderPipelines.Universal.Runtime");

            if (type != null && light.GetComponent(type) == null)
            {
                light.gameObject.AddComponent(type);
            }
        }

        private static void CreateLight()
        {
            var light = new GameObject("Directional Light").AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.25f;
            light.color = new Color(1f, 0.97f, 0.90f);

            // The shadows let the hull direction be read. Lit from directly above, it looks flat
            light.shadows = LightShadows.Soft;
            light.transform.rotation = Quaternion.Euler(48f, 35f, 0f);

            EnsureUrpLightData(light);
        }

        private static void CreateFloor()
        {
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.name = "Floor";
            floor.transform.localScale = new Vector3(ArenaSize, 0.2f, ArenaSize);
            floor.transform.position = new Vector3(0f, -0.1f, 0f);

            Paint(floor, "Floor", FloorColor);
        }

        /// <summary>Grid on the floor. Lines that give a sense of distance and speed.</summary>
        private static void CreateGrid()
        {
            var parent = new GameObject("Grid").transform;
            var half = ArenaSize / 2f;
            const float spacing = 4f;

            for (var offset = -half + spacing; offset < half; offset += spacing)
            {
                CreateGridLine(parent, new Vector3(offset, 0.01f, 0f), new Vector3(0.07f, 0.02f, ArenaSize));
                CreateGridLine(parent, new Vector3(0f, 0.01f, offset), new Vector3(ArenaSize, 0.02f, 0.07f));
            }
        }

        private static void CreateGridLine(Transform parent, Vector3 position, Vector3 scale)
        {
            var line = GameObject.CreatePrimitive(PrimitiveType.Cube);
            line.name = "Line";
            line.transform.SetParent(parent, worldPositionStays: true);
            line.transform.position = position;
            line.transform.localScale = scale;

            Paint(line, "Grid", GridColor);
        }

        private static void CreateWalls()
        {
            var parent = new GameObject("Walls").transform;
            var half = ArenaSize / 2f;

            CreateWall(parent, new Vector3(0f, 0.75f, half), new Vector3(ArenaSize, 1.5f, 0.6f));
            CreateWall(parent, new Vector3(0f, 0.75f, -half), new Vector3(ArenaSize, 1.5f, 0.6f));
            CreateWall(parent, new Vector3(half, 0.75f, 0f), new Vector3(0.6f, 1.5f, ArenaSize));
            CreateWall(parent, new Vector3(-half, 0.75f, 0f), new Vector3(0.6f, 1.5f, ArenaSize));
        }

        private static void CreateWall(Transform parent, Vector3 position, Vector3 scale)
        {
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.name = "Wall";
            wall.transform.SetParent(parent, worldPositionStays: true);
            wall.transform.position = position;
            wall.transform.localScale = scale;
            wall.AddComponent<Obstacle>();

            Paint(wall, "Wall", WallColor);
        }

        /// <summary>Cover. Breaks the line of sight and gives depth to the battlefield.</summary>
        /// <remarks>
        /// <para>
        /// <b>Keep the line of fire open</b>: do not place anything on the straight line from the player's initial position (0, -14) to the second enemy (0, 5)
        /// (x is roughly -2..2 / z is -14..5). Right after the start, blue can be shot without moving.
        /// </para>
        /// <para>
        /// Also keep the hull radius + the rectangle radius away from the patrol square (x = -12..-3.2 / z = -12.8..-4).
        /// If placed on the route, the patrolling tank is pushed back and cannot get there, and the patrol stops (the real-environment tests rely on
        /// the patrol moving every frame without input). Place them both inside and outside the route so that they do not cluster in the center.
        /// </para>
        /// <para>
        /// The sizes vary individually, but do not rotate them (<c>Obstacle</c> judges them as axis-aligned rectangles).
        /// </para>
        /// </remarks>
        private static void CreateBlocks()
        {
            var parent = new GameObject("Blocks").transform;
            var spots = new[]
            {
                // Inside the route
                (position: new Vector3(-6f, 0f, 2f), size: new Vector3(3.4f, 1.6f, 2.6f)),
                (position: new Vector3(7f, 0f, 2f), size: new Vector3(2.6f, 1.3f, 3.2f)),
                (position: new Vector3(-6f, 0f, 9f), size: new Vector3(2.4f, 1.1f, 2.4f)),
                (position: new Vector3(5f, 0f, -5f), size: new Vector3(3.0f, 1.4f, 2.4f)),
                (position: new Vector3(-8f, 0f, 6f), size: new Vector3(2.2f, 1.2f, 2.8f)),
                (position: new Vector3(8f, 0f, -6f), size: new Vector3(2.8f, 1.5f, 2.2f)),
                // Outside the route
                (position: new Vector3(-17.5f, 0f, -6f), size: new Vector3(2.6f, 1.8f, 3.6f)),
                (position: new Vector3(17.5f, 0f, -3f), size: new Vector3(2.4f, 1.5f, 3.4f)),
                (position: new Vector3(-3f, 0f, 16f), size: new Vector3(4.0f, 1.3f, 2.4f)),
                (position: new Vector3(6f, 0f, -15.5f), size: new Vector3(3.2f, 1.6f, 2.6f)),
            };

            for (var i = 0; i < spots.Length; i++)
            {
                var (position, size) = spots[i];

                var block = GameObject.CreatePrimitive(PrimitiveType.Cube);
                block.name = $"Block {i + 1}";
                block.transform.SetParent(parent, worldPositionStays: true);
                block.transform.position = new Vector3(position.x, size.y * 0.5f, position.z);
                block.transform.localScale = size;
                block.AddComponent<Obstacle>();

                Paint(block, "Block", BlockColor);
            }
        }

        private static GameObject CreateShellPrefab()
        {
            if (!AssetDatabase.IsValidFolder(PrefabFolder))
            {
                AssetDatabase.CreateFolder("Assets", "Prefabs");
            }

            var source = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            source.name = "Shell";
            source.transform.localScale = Vector3.one * 0.28f;

            // Hits are judged by distance, so no Collider is needed (physics is not used)
            UnityEngine.Object.DestroyImmediate(source.GetComponent<Collider>());
            Paint(source, "Shell", ShellColor, emission: new Color(0.85f, 0.75f, 0.35f));
            source.AddComponent<Shell>();

            var prefab = PrefabUtility.SaveAsPrefabAsset(source, ShellPrefabPath);
            UnityEngine.Object.DestroyImmediate(source);

            return prefab;
        }

        private static PlayerTank CreatePlayer(GameObject shellPrefab)
        {
            var tank = BuildTank("Player Tank", PlayerColor, new Vector3(0f, TankY, -14f), 0f);

            var player = tank.Root.AddComponent<PlayerTank>();
            player.Muzzle = tank.Muzzle;
            player.ShellPrefab = shellPrefab;
            player.HitRadius = 1.7f;

            return player;
        }

        private static void CreateRedEnemy(GameObject shellPrefab, Transform target)
        {
            var tank = BuildTank("Red Enemy Tank", RedEnemyColor, new Vector3(-12f, TankY, -4f), 90f);

            var red = tank.Root.AddComponent<RedEnemyTank>();
            red.Turret = tank.Turret;
            red.Muzzle = tank.Muzzle;
            red.ShellPrefab = shellPrefab;
            red.Target = target;
            red.HitRadius = 1.7f;

            // Health is set for this one. It can be defeated by shooting = it serves as the sample of the normal case
            red.Health = tank.Root.AddComponent<TankHealth>();
        }

        private static void CreateBlueEnemy(GameObject shellPrefab, Transform target)
        {
            var tank = BuildTank("Blue Enemy Tank", BlueEnemyColor, new Vector3(0f, TankY, 5f), 180f);

            var blue = tank.Root.AddComponent<BlueEnemyTank>();
            blue.Turret = tank.Turret;
            blue.Muzzle = tank.Muzzle;
            blue.ShellPrefab = shellPrefab;
            blue.Target = target;
            blue.HitRadius = 1.7f;

            // The health component is not attached (Health stays unset).
            // The hit processing runs but exits at `if (Health == null) yield break;`, so
            // the shell disappears but nothing happens. An example of a bug whose cause is in the scene settings, not in the code.
        }

        /// <summary>The parts of an assembled tank.</summary>
        private struct TankParts
        {
            public GameObject Root;
            public Transform Turret;
            public Transform Muzzle;
        }

        /// <summary>
        /// Builds a tank from primitives. With only 4 things (hull, tracks, turret, barrel), it looks like a tank.
        /// </summary>
        /// <remarks>
        /// The turret is a child so that it can rotate independently (it is clear at a glance that the hull direction and the aim direction are separate,
        /// and symptoms such as "the turret is moving but does not fire" can also be read from the picture).
        /// </remarks>
        private static TankParts BuildTank(string name, Color color, Vector3 position, float yaw)
        {
            var root = new GameObject(name);
            root.transform.position = position;
            root.transform.rotation = Quaternion.Euler(0f, yaw, 0f);

            // Write the dimensions of each part unscaled, and apply the size all together at the root (can be adjusted without breaking the proportions)
            root.transform.localScale = Vector3.one * TankScale;

            // The circle that keeps tanks from overlapping each other and the obstacles. The physics engine is not used
            root.AddComponent<TankBody>().Radius = 1.6f;

            var hull = GameObject.CreatePrimitive(PrimitiveType.Cube);
            hull.name = "Hull";
            hull.transform.SetParent(root.transform, worldPositionStays: false);
            hull.transform.localPosition = Vector3.zero;
            hull.transform.localScale = new Vector3(1.5f, 0.45f, 2.3f);
            Paint(hull, $"{name} Body", color);

            CreateTrack(root.transform, -0.82f);
            CreateTrack(root.transform, 0.82f);

            var turret = new GameObject("Turret").transform;
            turret.SetParent(root.transform, worldPositionStays: false);
            turret.localPosition = new Vector3(0f, 0.50f, -0.05f);
            turret.localRotation = Quaternion.identity;

            var dome = GameObject.CreatePrimitive(PrimitiveType.Cube);
            dome.name = "Dome";
            dome.transform.SetParent(turret, worldPositionStays: false);
            dome.transform.localPosition = Vector3.zero;
            dome.transform.localScale = new Vector3(0.95f, 0.52f, 1.05f);
            // Make the turret darker than the hull. In the same color, they look like one piece from above and the turret's rotation cannot be read.
            // Never shift it brighter: bright colors such as the player's tank would max out to pure white in Clamp01, and the difference would disappear
            Paint(dome, $"{name} Turret", Shade(color, 0.70f));

            var barrel = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            barrel.name = "Barrel";
            barrel.transform.SetParent(turret, worldPositionStays: false);
            barrel.transform.localPosition = new Vector3(0f, 0.06f, 1.45f);
            barrel.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            barrel.transform.localScale = new Vector3(0.2f, 1.3f, 0.2f);
            Paint(barrel, "Barrel", BarrelColor);

            var muzzle = new GameObject("Muzzle").transform;
            muzzle.SetParent(turret, worldPositionStays: false);
            muzzle.localPosition = new Vector3(0f, 0.06f, 2.8f);
            muzzle.localRotation = Quaternion.identity;

            return new TankParts { Root = root, Turret = turret, Muzzle = muzzle };
        }

        /// <summary>Changes the lightness while keeping the same hue. Used to paint the hull and the turret differently so that the outline stands out.</summary>
        private static Color Shade(Color color, float factor)
        {
            return new Color(
                Mathf.Clamp01(color.r * factor),
                Mathf.Clamp01(color.g * factor),
                Mathf.Clamp01(color.b * factor),
                1f);
        }

        private static void CreateTrack(Transform parent, float x)
        {
            var track = GameObject.CreatePrimitive(PrimitiveType.Cube);
            track.name = "Track";
            track.transform.SetParent(parent, worldPositionStays: false);
            track.transform.localPosition = new Vector3(x, -0.08f, 0f);
            track.transform.localScale = new Vector3(0.32f, 0.42f, 2.5f);

            Paint(track, "Track", TrackColor);
        }

        /// <summary>
        /// Creates a material and assigns it. If one with the same name already exists, it is reused
        /// (Assets/Materials does not multiply even if the generation is redone).
        /// </summary>
        private static void Paint(GameObject target, string materialName, Color color, Color? emission = null)
        {
            if (!AssetDatabase.IsValidFolder(MaterialFolder))
            {
                AssetDatabase.CreateFolder("Assets", "Materials");
            }

            var path = $"{MaterialFolder}/{materialName}.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);

            if (material == null)
            {
                // This is a URP project, but fall back to the plain Standard so that it does not crash even if the render pipeline is swapped
                var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                material = new Material(shader);
                AssetDatabase.CreateAsset(material, path);
            }

            // URP Lit has _BaseColor, and Standard has _Color. Write only the ones that exist of the two
            if (material.HasProperty("_BaseColor"))
            {
                material.SetColor("_BaseColor", color);
            }

            if (material.HasProperty("_Color"))
            {
                material.SetColor("_Color", color);
            }

            if (emission.HasValue && material.HasProperty("_EmissionColor"))
            {
                material.EnableKeyword("_EMISSION");
                material.SetColor("_EmissionColor", emission.Value);
            }

            target.GetComponent<Renderer>().sharedMaterial = material;
        }
    }
}
