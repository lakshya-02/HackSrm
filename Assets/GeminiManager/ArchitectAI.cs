// ArchitectAI.cs
// Central AI brain: manages conversation with Gemini, parses actions, executes placement/wall commands
// Integrates RoomScanner data, WallPanel system, and furniture spawning

using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

public class ArchitectAI : MonoBehaviour
{
    public static ArchitectAI Instance { get; private set; }

    [Header("Gemini API")]
    public TextAsset jsonApi;
    private string apiKey;
    private string apiEndpoint = "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.0-flash:generateContent";

    [Header("Furniture Prefabs")]
    public GameObject[] furniturePrefabs; // bookshelf, chair, coffee table, kitchen island, sofa, single sofa, table

    [Header("Furniture Materials")]
    public Material[] furnitureMaterials; // For applying textures to spawned furniture

    [Header("Status")]
    public string lastUserMessage = "";
    public string lastAIResponse = "";
    public bool isProcessing = false;

    // Conversation history for context
    private List<ConversationMessage> conversationHistory = new List<ConversationMessage>();

    // Track all spawned objects for undo
    private Stack<GameObject> spawnedObjectStack = new Stack<GameObject>();
    private GameObject lastSpawnedObject;

    // ElevenLabs TTS reference (assigned at runtime or Inspector)
    private ElevenLabsTTS tts;

    // Callback when AI responds
    public System.Action<string> OnAIResponse;
    // Callback when an action is executed
    public System.Action<string> OnActionExecuted;

    private void Awake()
    {
        Instance = this;
    }

    private void Start()
    {
        UnityAndGeminiKey parsed = JsonUtility.FromJson<UnityAndGeminiKey>(jsonApi.text);
        apiKey = parsed.key;

        tts = FindObjectOfType<ElevenLabsTTS>();

        // Add system context once room is loaded
        if (RoomScanner.Instance != null && RoomScanner.Instance.isRoomLoaded)
        {
            InitializeConversation();
        }
        else
        {
            StartCoroutine(WaitForRoomAndInitialize());
        }
    }

    private IEnumerator WaitForRoomAndInitialize()
    {
        float timeout = 30f;
        float elapsed = 0f;
        while (RoomScanner.Instance == null || !RoomScanner.Instance.isRoomLoaded)
        {
            elapsed += Time.deltaTime;
            if (elapsed > timeout)
            {
                Debug.LogWarning("[ArchitectAI] Room scan timeout. Initializing with no room data.");
                break;
            }
            yield return null;
        }
        InitializeConversation();

        // Create wall panels after room is loaded
        if (WallPanel.Instance != null)
        {
            WallPanel.Instance.CreateWallPanels();
        }
    }

    private void InitializeConversation()
    {
        string systemPrompt = BuildSystemPrompt();
        conversationHistory.Clear();
        conversationHistory.Add(new ConversationMessage { role = "user", text = systemPrompt });
        conversationHistory.Add(new ConversationMessage { role = "model", text = "I understand. I'm your AI interior design architect. I can see your room layout and I'm ready to help you design your space. What would you like to do?" });
        Debug.Log("[ArchitectAI] Conversation initialized with room context.");
    }

    private string BuildSystemPrompt()
    {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("You are a professional mixed reality interior design architect assistant named 'Aria'.");
        sb.AppendLine("The user is wearing a Meta Quest headset and can see their real room through passthrough.");
        sb.AppendLine("You help them design their space by suggesting furniture placement and wall finishes.");
        sb.AppendLine();

        // Room data
        if (RoomScanner.Instance != null && RoomScanner.Instance.isRoomLoaded)
        {
            sb.AppendLine("=== ROOM DATA (from headset room scan) ===");
            sb.AppendLine(RoomScanner.Instance.roomDescription);
        }
        else
        {
            sb.AppendLine("Room has not been scanned yet. Work with what the user describes.");
        }

        // Available furniture
        sb.AppendLine();
        sb.AppendLine("=== AVAILABLE VIRTUAL FURNITURE ===");
        if (furniturePrefabs != null)
        {
            foreach (var prefab in furniturePrefabs)
            {
                if (prefab != null) sb.AppendLine($"- {prefab.name}");
            }
        }

        // Available materials for furniture
        sb.AppendLine();
        sb.AppendLine("=== AVAILABLE FURNITURE MATERIALS ===");
        if (furnitureMaterials != null)
        {
            foreach (var mat in furnitureMaterials)
            {
                if (mat != null) sb.AppendLine($"- {mat.name}");
            }
        }

        // Available wall materials
        sb.AppendLine();
        sb.AppendLine("=== AVAILABLE WALL FINISHES ===");
        if (WallPanel.Instance != null)
        {
            sb.AppendLine(WallPanel.Instance.GetAvailableMaterialNames());
        }

        // Instructions for response format
        sb.AppendLine();
        sb.AppendLine("=== RESPONSE RULES ===");
        sb.AppendLine("1. Keep responses to 1-3 sentences. Be concise and professional.");
        sb.AppendLine("2. When suggesting an action, append an ACTION tag at the end of your response.");
        sb.AppendLine("3. Action format: [ACTION:COMMAND param1 param2]");
        sb.AppendLine("4. Available commands:");
        sb.AppendLine("   [ACTION:SPAWN object_name WALL direction] - Spawn furniture near a wall (direction: north/south/east/west)");
        sb.AppendLine("   [ACTION:SPAWN object_name CENTER] - Spawn furniture in center of room");
        sb.AppendLine("   [ACTION:SPAWN object_name ON_OBJECT real_object_label] - Spawn on a detected real object (e.g., on a table)");
        sb.AppendLine("   [ACTION:WALL_TEXTURE direction material_keyword] - Change a wall's texture (direction: north/south/east/west/all)");
        sb.AppendLine("   [ACTION:FURNITURE_MATERIAL material_keyword] - Apply material to last spawned furniture");
        sb.AppendLine("   [ACTION:UNDO] - Remove last spawned object");
        sb.AppendLine("   [ACTION:CLEAR_WALLS] - Reset all wall textures");
        sb.AppendLine("5. Only use ONE action per response. If the user wants multiple things, do them one at a time.");
        sb.AppendLine("6. Use exact furniture names from the available list above.");
        sb.AppendLine("7. When the user mentions real objects they own (like vases, lamps, etc.), suggest placing them ON detected real surfaces.");
        sb.AppendLine("8. Give design reasoning briefly — why something looks good there.");

        return sb.ToString();
    }

    /// <summary>
    /// Process a user voice message through the AI architect.
    /// </summary>
    public void ProcessUserMessage(string userMessage)
    {
        if (isProcessing)
        {
            Debug.LogWarning("[ArchitectAI] Already processing a message. Please wait.");
            return;
        }

        lastUserMessage = userMessage;
        conversationHistory.Add(new ConversationMessage { role = "user", text = userMessage });

        StartCoroutine(SendToGemini());
    }

    private IEnumerator SendToGemini()
    {
        isProcessing = true;
        string url = $"{apiEndpoint}?key={apiKey}";

        // Build the conversation JSON
        string jsonData = BuildConversationJson();
        byte[] jsonToSend = Encoding.UTF8.GetBytes(jsonData);

        using (UnityWebRequest www = new UnityWebRequest(url, "POST"))
        {
            www.uploadHandler = new UploadHandlerRaw(jsonToSend);
            www.downloadHandler = new DownloadHandlerBuffer();
            www.SetRequestHeader("Content-Type", "application/json");

            yield return www.SendWebRequest();

            if (www.result != UnityWebRequest.Result.Success)
            {
                Debug.LogError("[ArchitectAI] Gemini error: " + www.error);
                isProcessing = false;
                yield break;
            }

            Response response = JsonUtility.FromJson<Response>(www.downloadHandler.text);
            if (response.candidates != null && response.candidates.Length > 0 &&
                response.candidates[0].content.parts.Length > 0)
            {
                string rawResponse = response.candidates[0].content.parts[0].text;
                rawResponse = rawResponse.Trim().Replace("*", "").Replace("`", "");

                Debug.Log("[ArchitectAI] Gemini says: " + rawResponse);

                // Extract speech text (everything before [ACTION:...])
                string speechText = rawResponse;
                string actionTag = "";

                int actionIndex = rawResponse.IndexOf("[ACTION:");
                if (actionIndex >= 0)
                {
                    speechText = rawResponse.Substring(0, actionIndex).Trim();
                    int endIndex = rawResponse.IndexOf("]", actionIndex);
                    if (endIndex > actionIndex)
                    {
                        actionTag = rawResponse.Substring(actionIndex + 8, endIndex - actionIndex - 8).Trim();
                    }
                }

                lastAIResponse = speechText;

                // Add to conversation history
                conversationHistory.Add(new ConversationMessage { role = "model", text = rawResponse });

                // Speak via ElevenLabs TTS (if available — added last)
                if (tts != null && !string.IsNullOrEmpty(speechText))
                {
                    tts.Speak(speechText);
                }

                // Notify listeners
                OnAIResponse?.Invoke(speechText);

                // Execute action if present
                if (!string.IsNullOrEmpty(actionTag))
                {
                    ExecuteAction(actionTag);
                }
            }
            else
            {
                Debug.Log("[ArchitectAI] Gemini returned no text.");
            }

            isProcessing = false;
        }
    }

    private string BuildConversationJson()
    {
        StringBuilder sb = new StringBuilder();
        sb.Append("{\"contents\": [");

        for (int i = 0; i < conversationHistory.Count; i++)
        {
            var msg = conversationHistory[i];
            // Escape special characters in the text
            string escapedText = msg.text
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\n", "\\n")
                .Replace("\r", "\\r")
                .Replace("\t", "\\t");

            sb.Append($"{{\"role\": \"{msg.role}\", \"parts\": [{{\"text\": \"{escapedText}\"}}]}}");
            if (i < conversationHistory.Count - 1) sb.Append(",");
        }

        sb.Append("]}");
        return sb.ToString();
    }

    // ========== ACTION EXECUTION ==========

    private void ExecuteAction(string actionTag)
    {
        Debug.Log("[ArchitectAI] Executing action: " + actionTag);

        string[] parts = actionTag.Split(' ');
        if (parts.Length == 0) return;

        string command = parts[0].ToUpper();

        switch (command)
        {
            case "SPAWN":
                ExecuteSpawn(parts);
                break;
            case "WALL_TEXTURE":
                ExecuteWallTexture(parts);
                break;
            case "FURNITURE_MATERIAL":
                ExecuteFurnitureMaterial(parts);
                break;
            case "UNDO":
                ExecuteUndo();
                break;
            case "CLEAR_WALLS":
                ExecuteClearWalls();
                break;
            default:
                Debug.LogWarning("[ArchitectAI] Unknown action command: " + command);
                break;
        }
    }

    private void ExecuteSpawn(string[] parts)
    {
        // [ACTION:SPAWN object_name WALL direction]
        // [ACTION:SPAWN object_name CENTER]
        // [ACTION:SPAWN object_name ON_OBJECT label]
        if (parts.Length < 3)
        {
            Debug.LogWarning("[ArchitectAI] SPAWN action requires at least: SPAWN object_name placement");
            return;
        }

        // Object name might have spaces, so we need to figure out where placement starts
        // Look for known placement keywords
        int placementIndex = -1;
        string placementType = "";
        for (int i = 2; i < parts.Length; i++)
        {
            string upper = parts[i].ToUpper();
            if (upper == "WALL" || upper == "CENTER" || upper == "ON_OBJECT")
            {
                placementIndex = i;
                placementType = upper;
                break;
            }
        }

        // Build object name from parts between SPAWN and placement keyword
        string objectName;
        if (placementIndex > 1)
        {
            objectName = string.Join(" ", parts, 1, placementIndex - 1).ToLower().Trim();
        }
        else
        {
            objectName = parts[1].ToLower().Trim();
            placementType = parts.Length > 2 ? parts[2].ToUpper() : "CENTER";
        }

        // Find matching prefab
        GameObject prefab = FindPrefab(objectName);
        if (prefab == null)
        {
            Debug.LogWarning($"[ArchitectAI] No prefab found matching '{objectName}'");
            OnActionExecuted?.Invoke($"Could not find furniture: {objectName}");
            return;
        }

        // Determine spawn position
        Vector3 spawnPos;
        Quaternion spawnRot = Quaternion.Euler(-90f, 0f, 0f); // Default FBX rotation

        switch (placementType)
        {
            case "WALL":
                string direction = placementIndex + 1 < parts.Length ? parts[placementIndex + 1].ToLower() : "north";
                WallInfo? wall = RoomScanner.Instance?.FindWallByDirection(direction);
                if (wall.HasValue)
                {
                    spawnPos = RoomScanner.Instance.GetPositionNearWall(wall.Value, 0.4f);
                    // Face away from wall
                    spawnRot = Quaternion.LookRotation(wall.Value.rotation * Vector3.back) * Quaternion.Euler(-90f, 0f, 0f);
                }
                else
                {
                    spawnPos = GetDefaultSpawnPosition();
                }
                break;

            case "ON_OBJECT":
                string targetLabel = placementIndex + 1 < parts.Length ? parts[placementIndex + 1].ToLower() : "table";
                DetectedRealObject? realObj = RoomScanner.Instance?.FindRealObject(targetLabel);
                if (realObj.HasValue)
                {
                    // Place on top of the real object
                    spawnPos = realObj.Value.position + Vector3.up * 0.05f;
                }
                else
                {
                    spawnPos = GetDefaultSpawnPosition();
                }
                break;

            case "CENTER":
            default:
                spawnPos = GetRoomCenterPosition();
                break;
        }

        // Ground to floor
        if (RoomScanner.Instance != null && RoomScanner.Instance.isRoomLoaded && placementType != "ON_OBJECT")
        {
            spawnPos.y = RoomScanner.Instance.GetFloorY();
        }

        // Spawn
        GameObject spawned = Instantiate(prefab, spawnPos, spawnRot);
        lastSpawnedObject = spawned;
        spawnedObjectStack.Push(spawned);

        Debug.Log($"[ArchitectAI] Spawned '{prefab.name}' at {spawnPos} ({placementType})");
        OnActionExecuted?.Invoke($"Placed {prefab.name}");
    }

    private void ExecuteWallTexture(string[] parts)
    {
        // [ACTION:WALL_TEXTURE direction material_keyword]
        if (parts.Length < 3 || WallPanel.Instance == null)
        {
            Debug.LogWarning("[ArchitectAI] WALL_TEXTURE requires: direction material_keyword");
            return;
        }

        string direction = parts[1].ToLower();
        string materialKeyword = string.Join(" ", parts, 2, parts.Length - 2).ToLower();

        Material mat = WallPanel.Instance.FindMaterialByKeyword(materialKeyword);
        if (mat == null)
        {
            // Try furniture materials as fallback
            mat = FindFurnitureMaterial(materialKeyword);
        }

        if (mat == null)
        {
            Debug.LogWarning($"[ArchitectAI] No wall material found for '{materialKeyword}'");
            OnActionExecuted?.Invoke($"No material found for: {materialKeyword}");
            return;
        }

        if (direction == "all")
        {
            WallPanel.Instance.ApplyMaterialToAllWalls(mat);
            OnActionExecuted?.Invoke($"Applied {mat.name} to all walls");
        }
        else
        {
            bool success = WallPanel.Instance.ApplyMaterialToWallByDirection(direction, mat);
            OnActionExecuted?.Invoke(success ? $"Applied {mat.name} to {direction} wall" : $"No {direction} wall found");
        }
    }

    private void ExecuteFurnitureMaterial(string[] parts)
    {
        // [ACTION:FURNITURE_MATERIAL material_keyword]
        if (parts.Length < 2 || lastSpawnedObject == null)
        {
            Debug.LogWarning("[ArchitectAI] FURNITURE_MATERIAL requires a keyword and a spawned object.");
            return;
        }

        string keyword = string.Join(" ", parts, 1, parts.Length - 1).ToLower();
        Material mat = FindFurnitureMaterial(keyword);

        if (mat == null)
        {
            Debug.LogWarning($"[ArchitectAI] No furniture material found for '{keyword}'");
            return;
        }

        Renderer[] renderers = lastSpawnedObject.GetComponentsInChildren<Renderer>();
        foreach (Renderer rend in renderers)
        {
            rend.material = mat;
        }
        Debug.Log($"[ArchitectAI] Applied material '{mat.name}' to {renderers.Length} renderer(s)");
        OnActionExecuted?.Invoke($"Applied {mat.name} to furniture");
    }

    private void ExecuteUndo()
    {
        if (spawnedObjectStack.Count > 0)
        {
            GameObject obj = spawnedObjectStack.Pop();
            if (obj != null)
            {
                string name = obj.name;
                Destroy(obj);
                Debug.Log($"[ArchitectAI] Undone: destroyed {name}");
                OnActionExecuted?.Invoke($"Removed {name}");

                // Update lastSpawnedObject
                lastSpawnedObject = spawnedObjectStack.Count > 0 ? spawnedObjectStack.Peek() : null;
            }
        }
        else
        {
            Debug.Log("[ArchitectAI] Nothing to undo.");
            OnActionExecuted?.Invoke("Nothing to undo");
        }
    }

    private void ExecuteClearWalls()
    {
        if (WallPanel.Instance != null)
        {
            WallPanel.Instance.ClearAllWalls();
            OnActionExecuted?.Invoke("Cleared all wall textures");
        }
    }

    // ========== HELPERS ==========

    private GameObject FindPrefab(string name)
    {
        if (furniturePrefabs == null) return null;

        // Exact match first
        foreach (var prefab in furniturePrefabs)
        {
            if (prefab != null && prefab.name.ToLower() == name)
                return prefab;
        }

        // Contains match
        foreach (var prefab in furniturePrefabs)
        {
            if (prefab != null && (prefab.name.ToLower().Contains(name) || name.Contains(prefab.name.ToLower())))
                return prefab;
        }

        // Fuzzy: check each word
        string[] words = name.Split(' ');
        foreach (var prefab in furniturePrefabs)
        {
            if (prefab == null) continue;
            string pName = prefab.name.ToLower();
            foreach (string word in words)
            {
                if (word.Length > 2 && pName.Contains(word))
                    return prefab;
            }
        }

        return null;
    }

    private Material FindFurnitureMaterial(string keyword)
    {
        if (furnitureMaterials == null) return null;
        keyword = keyword.ToLower();

        foreach (var mat in furnitureMaterials)
        {
            if (mat != null && mat.name.ToLower().Contains(keyword))
                return mat;
        }
        // Fuzzy
        string[] words = keyword.Split(' ');
        foreach (var mat in furnitureMaterials)
        {
            if (mat == null) continue;
            string mName = mat.name.ToLower();
            foreach (string word in words)
            {
                if (word.Length > 2 && mName.Contains(word))
                    return mat;
            }
        }
        return null;
    }

    private Vector3 GetDefaultSpawnPosition()
    {
        Vector3 pos = Camera.main.transform.position + Camera.main.transform.forward * 1.5f;
        if (RoomScanner.Instance != null && RoomScanner.Instance.isRoomLoaded)
        {
            pos.y = RoomScanner.Instance.GetFloorY();
        }
        return pos;
    }

    private Vector3 GetRoomCenterPosition()
    {
        if (RoomScanner.Instance != null && RoomScanner.Instance.isRoomLoaded)
        {
            // Average of all wall positions gives rough room center
            Vector3 center = Vector3.zero;
            int count = 0;
            foreach (var wall in RoomScanner.Instance.walls)
            {
                center += wall.position;
                count++;
            }
            if (count > 0)
            {
                center /= count;
                center.y = RoomScanner.Instance.GetFloorY();
                return center;
            }
        }
        return GetDefaultSpawnPosition();
    }

    /// <summary>
    /// Delete a specific spawned object.
    /// </summary>
    public void DeleteObject(GameObject obj)
    {
        if (obj != null)
        {
            // Remove from stack (rebuild without this object)
            var temp = new Stack<GameObject>();
            while (spawnedObjectStack.Count > 0)
            {
                var item = spawnedObjectStack.Pop();
                if (item != obj && item != null) temp.Push(item);
            }
            while (temp.Count > 0) spawnedObjectStack.Push(temp.Pop());

            Destroy(obj);
            lastSpawnedObject = spawnedObjectStack.Count > 0 ? spawnedObjectStack.Peek() : null;
            Debug.Log("[ArchitectAI] Deleted object: " + obj.name);
        }
    }

    /// <summary>
    /// Get all spawned objects.
    /// </summary>
    public GameObject[] GetAllSpawnedObjects()
    {
        return spawnedObjectStack.ToArray();
    }
}

[System.Serializable]
public class ConversationMessage
{
    public string role; // "user" or "model"
    public string text;
}
