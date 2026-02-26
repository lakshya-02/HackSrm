// RoomScanner.cs
// Collects room data from Meta Quest Scene API via MRUK
// Provides room description string for the AI architect

using System.Collections.Generic;
using System.Text;
using UnityEngine;
using Meta.XR.MRUtilityKit;

public class RoomScanner : MonoBehaviour
{
    public static RoomScanner Instance { get; private set; }

    [Header("Status")]
    public bool isRoomLoaded = false;
    public string roomDescription = "";

    // Detected room elements
    [HideInInspector] public List<WallInfo> walls = new List<WallInfo>();
    [HideInInspector] public Vector3 floorPosition;
    [HideInInspector] public Vector2 floorSize;
    [HideInInspector] public List<DetectedRealObject> detectedObjects = new List<DetectedRealObject>();

    private void Awake()
    {
        Instance = this;
    }

    private void Start()
    {
        if (MRUK.Instance != null)
        {
            MRUK.Instance.RegisterSceneLoadedCallback(OnSceneLoaded);
            Debug.Log("[RoomScanner] Registered for MRUK scene loaded callback.");
        }
        else
        {
            Debug.LogWarning("[RoomScanner] MRUK.Instance is null. Make sure MRUK component is in the scene.");
        }
    }

    private void OnSceneLoaded()
    {
        Debug.Log("[RoomScanner] Scene loaded! Processing room data...");
        MRUKRoom room = MRUK.Instance?.GetCurrentRoom();
        if (room == null)
        {
            Debug.LogWarning("[RoomScanner] No current room found after scene load.");
            return;
        }

        ProcessRoom(room);
    }

    private void ProcessRoom(MRUKRoom room)
    {
        walls.Clear();
        detectedObjects.Clear();

        // --- Get floor ---
        MRUKAnchor floorAnchor = (room.FloorAnchors != null && room.FloorAnchors.Count > 0) ? room.FloorAnchors[0] : null;
        if (floorAnchor != null)
        {
            floorPosition = floorAnchor.transform.position;
            if (floorAnchor.PlaneRect.HasValue)
            {
                floorSize = new Vector2(floorAnchor.PlaneRect.Value.width, floorAnchor.PlaneRect.Value.height);
            }
            Debug.Log($"[RoomScanner] Floor at Y={floorPosition.y:F2}, size={floorSize.x:F1}x{floorSize.y:F1}m");
        }

        // --- Get walls ---
        List<MRUKAnchor> wallAnchors = room.WallAnchors;
        for (int i = 0; i < wallAnchors.Count; i++)
        {
            MRUKAnchor wall = wallAnchors[i];
            Vector2 wallSize = Vector2.zero;
            if (wall.PlaneRect.HasValue)
            {
                wallSize = new Vector2(wall.PlaneRect.Value.width, wall.PlaneRect.Value.height);
            }

            string direction = GetCardinalDirection(wall.transform.rotation);

            walls.Add(new WallInfo
            {
                index = i,
                direction = direction,
                position = wall.transform.position,
                rotation = wall.transform.rotation,
                size = wallSize,
                anchor = wall
            });

            Debug.Log($"[RoomScanner] Wall {i} ({direction}): {wallSize.x:F1}m x {wallSize.y:F1}m at {wall.transform.position}");
        }

        // --- Get real-world objects (tables, couches, etc.) ---
        foreach (MRUKAnchor anchor in room.Anchors)
        {
            // Skip walls, floor, ceiling, global mesh
            if (anchor.HasAnyLabel(MRUKAnchor.SceneLabels.WALL_FACE |
                                   MRUKAnchor.SceneLabels.FLOOR |
                                   MRUKAnchor.SceneLabels.CEILING |
                                   MRUKAnchor.SceneLabels.GLOBAL_MESH |
                                   MRUKAnchor.SceneLabels.INVISIBLE_WALL_FACE |
                                   MRUKAnchor.SceneLabels.INNER_WALL_FACE))
                continue;

            string label = GetLabelString(anchor.Label);
            Vector3 pos = anchor.GetAnchorCenter();
            Vector2 surfaceSize = Vector2.zero;

            if (anchor.VolumeBounds.HasValue)
            {
                var bounds = anchor.VolumeBounds.Value;
                surfaceSize = new Vector2(bounds.size.x, bounds.size.z);
            }
            else if (anchor.PlaneRect.HasValue)
            {
                surfaceSize = new Vector2(anchor.PlaneRect.Value.width, anchor.PlaneRect.Value.height);
            }

            detectedObjects.Add(new DetectedRealObject
            {
                label = label,
                position = pos,
                surfaceSize = surfaceSize,
                anchor = anchor
            });

            Debug.Log($"[RoomScanner] Detected real object: {label} at {pos}, surface {surfaceSize.x:F1}x{surfaceSize.y:F1}m");
        }

        isRoomLoaded = true;
        roomDescription = BuildRoomDescription();
        Debug.Log("[RoomScanner] Room description:\n" + roomDescription);
    }

    /// <summary>
    /// Builds a natural language description of the room for the AI architect.
    /// </summary>
    public string BuildRoomDescription()
    {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine($"The room has {walls.Count} walls.");

        if (floorSize != Vector2.zero)
            sb.AppendLine($"Floor area is approximately {floorSize.x:F1}m x {floorSize.y:F1}m.");

        for (int i = 0; i < walls.Count; i++)
        {
            sb.AppendLine($"Wall {i + 1} faces {walls[i].direction}, is {walls[i].size.x:F1}m wide and {walls[i].size.y:F1}m tall.");
        }

        if (detectedObjects.Count > 0)
        {
            sb.AppendLine($"There are {detectedObjects.Count} real-world object(s) in the room:");
            foreach (var obj in detectedObjects)
            {
                sb.AppendLine($"  - A {obj.label} at position ({obj.position.x:F1}, {obj.position.y:F1}, {obj.position.z:F1}), surface size {obj.surfaceSize.x:F1}m x {obj.surfaceSize.y:F1}m.");
            }
        }
        else
        {
            sb.AppendLine("No real-world furniture was detected by the room scan.");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Returns a cardinal direction based on a wall's rotation.
    /// </summary>
    private string GetCardinalDirection(Quaternion rotation)
    {
        Vector3 forward = rotation * Vector3.forward;
        float angle = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        if (angle < 0) angle += 360f;

        if (angle >= 315 || angle < 45) return "north";
        if (angle >= 45 && angle < 135) return "east";
        if (angle >= 135 && angle < 225) return "south";
        return "west";
    }

    /// <summary>
    /// Converts SceneLabels flags to a readable string.
    /// </summary>
    private string GetLabelString(MRUKAnchor.SceneLabels label)
    {
        if ((label & MRUKAnchor.SceneLabels.TABLE) != 0) return "table";
        if ((label & MRUKAnchor.SceneLabels.COUCH) != 0) return "couch";
        if ((label & MRUKAnchor.SceneLabels.BED) != 0) return "bed";
        if ((label & MRUKAnchor.SceneLabels.STORAGE) != 0) return "storage";
        if ((label & MRUKAnchor.SceneLabels.SCREEN) != 0) return "screen";
        if ((label & MRUKAnchor.SceneLabels.LAMP) != 0) return "lamp";
        if ((label & MRUKAnchor.SceneLabels.PLANT) != 0) return "plant";
        if ((label & MRUKAnchor.SceneLabels.WALL_ART) != 0) return "wall art";
        if ((label & MRUKAnchor.SceneLabels.DOOR_FRAME) != 0) return "door";
        if ((label & MRUKAnchor.SceneLabels.WINDOW_FRAME) != 0) return "window";
        if ((label & MRUKAnchor.SceneLabels.OTHER) != 0) return "object";
        return "unknown";
    }

    /// <summary>
    /// Get the floor Y position for grounding spawned objects.
    /// </summary>
    public float GetFloorY()
    {
        return floorPosition.y;
    }

    /// <summary>
    /// Find the best matching wall by direction keyword (north/south/east/west).
    /// </summary>
    public WallInfo? FindWallByDirection(string direction)
    {
        direction = direction.ToLower().Trim();
        foreach (var wall in walls)
        {
            if (wall.direction == direction)
                return wall;
        }
        return walls.Count > 0 ? walls[0] : (WallInfo?)null;
    }

    /// <summary>
    /// Find a detected real-world object by label (table, couch, etc.).
    /// </summary>
    public DetectedRealObject? FindRealObject(string label)
    {
        label = label.ToLower().Trim();
        foreach (var obj in detectedObjects)
        {
            if (obj.label.Contains(label))
                return obj;
        }
        return null;
    }

    /// <summary>
    /// Get a position in front of a wall, offset inward by a given distance.
    /// </summary>
    public Vector3 GetPositionNearWall(WallInfo wall, float offsetFromWall = 0.3f)
    {
        // Wall's forward points outward from the room, so we go backward (into the room)
        Vector3 wallForward = wall.rotation * Vector3.back;
        Vector3 pos = wall.position + wallForward * offsetFromWall;
        pos.y = GetFloorY(); // Ground it
        return pos;
    }
}

[System.Serializable]
public struct WallInfo
{
    public int index;
    public string direction;
    public Vector3 position;
    public Quaternion rotation;
    public Vector2 size; // width, height
    public MRUKAnchor anchor;
}

[System.Serializable]
public struct DetectedRealObject
{
    public string label;
    public Vector3 position;
    public Vector2 surfaceSize;
    public MRUKAnchor anchor;
}
