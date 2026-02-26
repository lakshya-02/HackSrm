// WallPanel.cs
// Manages virtual wall overlays for changing wall textures/colors in MR
// Spawns thin quads aligned to detected wall positions

using System.Collections.Generic;
using UnityEngine;
using Meta.XR.MRUtilityKit;

public class WallPanel : MonoBehaviour
{
    public static WallPanel Instance { get; private set; }

    [Header("Wall Overlay Settings")]
    [Tooltip("How far in front of the real wall to place the virtual panel (meters)")]
    public float wallOffset = 0.01f;

    [Tooltip("Opacity of the wall overlay (0 = invisible, 1 = fully opaque)")]
    [Range(0f, 1f)]
    public float overlayOpacity = 0.85f;

    [Header("Available Wall Materials")]
    public Material[] wallMaterials; // Assign in Inspector: warm brown, marble, navy, etc.

    [Header("Default Material")]
    [Tooltip("Default transparent material for wall panels before any texture is applied")]
    public Material transparentMaterial;

    // Track spawned wall panels
    private Dictionary<int, GameObject> wallPanels = new Dictionary<int, GameObject>();

    private void Awake()
    {
        Instance = this;
    }

    /// <summary>
    /// Creates invisible wall overlay panels for all detected walls.
    /// Call this after RoomScanner has loaded room data.
    /// </summary>
    public void CreateWallPanels()
    {
        if (RoomScanner.Instance == null || !RoomScanner.Instance.isRoomLoaded)
        {
            Debug.LogWarning("[WallPanel] RoomScanner not ready. Cannot create wall panels.");
            return;
        }

        // Destroy existing panels
        foreach (var kvp in wallPanels)
        {
            if (kvp.Value != null) Destroy(kvp.Value);
        }
        wallPanels.Clear();

        foreach (var wall in RoomScanner.Instance.walls)
        {
            CreatePanelForWall(wall);
        }

        Debug.Log($"[WallPanel] Created {wallPanels.Count} wall overlay panels.");
    }

    private void CreatePanelForWall(WallInfo wall)
    {
        // Create a quad
        GameObject panel = GameObject.CreatePrimitive(PrimitiveType.Quad);
        panel.name = $"WallPanel_{wall.index}_{wall.direction}";
        panel.transform.SetParent(transform);

        // Position slightly in front of the real wall (into the room)
        Vector3 wallNormal = wall.rotation * Vector3.back; // points into room
        panel.transform.position = wall.position + wallNormal * wallOffset;
        panel.transform.rotation = wall.rotation;

        // Scale to match wall size
        panel.transform.localScale = new Vector3(wall.size.x, wall.size.y, 1f);

        // Remove collider (we don't want to interact with wall panels)
        Collider col = panel.GetComponent<Collider>();
        if (col != null) Destroy(col);

        // Apply transparent material initially
        Renderer rend = panel.GetComponent<Renderer>();
        if (transparentMaterial != null)
        {
            rend.material = transparentMaterial;
            SetMaterialAlpha(rend.material, 0f); // Start fully invisible
        }
        else
        {
            // Create a default transparent material
            Material mat = new Material(Shader.Find("Standard"));
            SetupTransparentMaterial(mat);
            SetMaterialAlpha(mat, 0f);
            rend.material = mat;
        }

        wallPanels[wall.index] = panel;
        Debug.Log($"[WallPanel] Created panel for wall {wall.index} ({wall.direction}): {wall.size.x:F1}x{wall.size.y:F1}m");
    }

    /// <summary>
    /// Apply a material to a specific wall by index.
    /// </summary>
    public bool ApplyMaterialToWall(int wallIndex, Material material)
    {
        if (!wallPanels.ContainsKey(wallIndex) || wallPanels[wallIndex] == null)
        {
            Debug.LogWarning($"[WallPanel] No panel found for wall index {wallIndex}");
            return false;
        }

        Renderer rend = wallPanels[wallIndex].GetComponent<Renderer>();
        rend.material = new Material(material); // Clone to avoid shared material issues
        SetMaterialAlpha(rend.material, overlayOpacity);
        Debug.Log($"[WallPanel] Applied material '{material.name}' to wall {wallIndex}");
        return true;
    }

    /// <summary>
    /// Apply a material to a wall by its direction (north/south/east/west).
    /// </summary>
    public bool ApplyMaterialToWallByDirection(string direction, Material material)
    {
        direction = direction.ToLower().Trim();
        foreach (var wall in RoomScanner.Instance.walls)
        {
            if (wall.direction == direction)
            {
                return ApplyMaterialToWall(wall.index, material);
            }
        }
        Debug.LogWarning($"[WallPanel] No wall found facing '{direction}'");
        return false;
    }

    /// <summary>
    /// Apply a material to ALL walls.
    /// </summary>
    public void ApplyMaterialToAllWalls(Material material)
    {
        foreach (var kvp in wallPanels)
        {
            if (kvp.Value != null)
            {
                Renderer rend = kvp.Value.GetComponent<Renderer>();
                rend.material = new Material(material);
                SetMaterialAlpha(rend.material, overlayOpacity);
            }
        }
        Debug.Log($"[WallPanel] Applied material '{material.name}' to all {wallPanels.Count} walls");
    }

    /// <summary>
    /// Find the best matching wall material by name keyword.
    /// </summary>
    public Material FindMaterialByKeyword(string keyword)
    {
        keyword = keyword.ToLower().Trim();
        foreach (Material mat in wallMaterials)
        {
            if (mat != null && mat.name.ToLower().Contains(keyword))
                return mat;
        }
        // Fuzzy match: check each word in the keyword against material names
        string[] words = keyword.Split(' ');
        foreach (Material mat in wallMaterials)
        {
            if (mat == null) continue;
            string matName = mat.name.ToLower();
            foreach (string word in words)
            {
                if (word.Length > 2 && matName.Contains(word))
                    return mat;
            }
        }
        return null;
    }

    /// <summary>
    /// Reset all wall panels to invisible.
    /// </summary>
    public void ClearAllWalls()
    {
        foreach (var kvp in wallPanels)
        {
            if (kvp.Value != null)
            {
                Renderer rend = kvp.Value.GetComponent<Renderer>();
                SetMaterialAlpha(rend.material, 0f);
            }
        }
        Debug.Log("[WallPanel] Cleared all wall overlays.");
    }

    // --- Material helper methods ---

    private void SetupTransparentMaterial(Material mat)
    {
        mat.SetFloat("_Mode", 3); // Transparent
        mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        mat.SetInt("_ZWrite", 0);
        mat.DisableKeyword("_ALPHATEST_ON");
        mat.EnableKeyword("_ALPHABLEND_ON");
        mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
        mat.renderQueue = 3000;
    }

    private void SetMaterialAlpha(Material mat, float alpha)
    {
        if (mat.HasProperty("_Color"))
        {
            Color c = mat.color;
            c.a = alpha;
            mat.color = c;
        }
    }

    /// <summary>
    /// Returns a list of available wall material names for the AI to reference.
    /// </summary>
    public string GetAvailableMaterialNames()
    {
        if (wallMaterials == null || wallMaterials.Length == 0) return "none";
        var names = new List<string>();
        foreach (var mat in wallMaterials)
        {
            if (mat != null) names.Add(mat.name);
        }
        return string.Join(", ", names);
    }
}
