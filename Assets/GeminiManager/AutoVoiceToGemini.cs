// AutoVoiceToGemini.cs
// Main VR controller script: handles voice input, object manipulation
// ALWAYS tries direct prefab/material matching first, then falls back to ArchitectAI
// Controls: B = toggle recording, A = delete grabbed object, Y = undo last spawn
// Right joystick Y = scale, Right joystick X = rotate (while grabbed)

using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Meta.WitAi.Dictation;
using Oculus.Voice.Dictation;
using TMPro;
using UnityEngine.Networking;
using System;
using System.Text;
using Meta.WitAi.Dictation.Data;
using UnityEngine.XR;

public class AutoVoiceToGemini : MonoBehaviour
{
    [Header("Meta Voice SDK")]
    public AppDictationExperience dictationExperience;

    [Header("Gemini JSON API")]
    public TextAsset jsonApi;

    [Header("Debug Prompt")]
    public string lastPromptText = "";

    [Header("Meshy Props")]
    [Tooltip("Drag ALL furniture prefabs here: chair, bookshelf, table, etc.")]
    public GameObject[] meshPrefabs;

    [Header("Material Options")]
    [Tooltip("Drag ALL materials here: dark brown, dark green, black, etc.")]
    public Material[] availableMaterials;

    [Header("UI Display (Optional)")]
    public TextMeshProUGUI statusText;
    public TextMeshProUGUI aiResponseText;

    [Header("Debug")]
    [Tooltip("Enable extra debug logs for texture application")]
    public bool verboseDebug = true;

    private string apiKey;
    private string apiEndpoint = "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.0-flash:generateContent";
    private bool isRecording = false;
    private GameObject lastSpawnedObject;
    private GameObject grabbedObject;
    private Stack<GameObject> spawnHistory = new Stack<GameObject>();

    private bool previousBButtonState = false;
    private bool previousAButtonState = false;
    private bool previousYButtonState = false;

    private void Start()
    {
        UnityAndGeminiKey parsed = JsonUtility.FromJson<UnityAndGeminiKey>(jsonApi.text);
        apiKey = parsed.key;
        dictationExperience.DictationEvents.OnFullTranscription.AddListener(OnDictationResult);

        // Log what we have assigned
        Debug.Log($"[VoiceGemini] Prefabs assigned: {(meshPrefabs != null ? meshPrefabs.Length : 0)}");
        Debug.Log($"[VoiceGemini] Materials assigned: {(availableMaterials != null ? availableMaterials.Length : 0)}");

        if (meshPrefabs != null)
        {
            foreach (var p in meshPrefabs)
                Debug.Log($"[VoiceGemini]   Prefab: {(p != null ? p.name : "NULL")}");
        }

        if (availableMaterials != null)
        {
            foreach (var m in availableMaterials)
                Debug.Log($"[VoiceGemini]   Material: {(m != null ? m.name : "NULL")}");
        }

        UpdateStatusText("Ready. Press B to speak.");
    }

    private void Update()
    {
        InputDevice rightHand = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        InputDevice leftHand = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);

        // ===== B BUTTON: Toggle voice recording =====
        bool bButtonPressed = false;
        rightHand.TryGetFeatureValue(CommonUsages.secondaryButton, out bButtonPressed);

        if (bButtonPressed && !previousBButtonState)
        {
            if (!isRecording)
            {
                Debug.Log("[VoiceGemini] Starting voice recording...");
                dictationExperience.Activate();
                isRecording = true;
                UpdateStatusText("Listening...");
            }
            else
            {
                Debug.Log("[VoiceGemini] Stopping voice recording...");
                dictationExperience.Deactivate();
                isRecording = false;
                UpdateStatusText("Processing...");
            }
        }
        previousBButtonState = bButtonPressed;

        // ===== A BUTTON: Delete grabbed object =====
        bool aButtonPressed = false;
        rightHand.TryGetFeatureValue(CommonUsages.primaryButton, out aButtonPressed);

        if (aButtonPressed && !previousAButtonState)
        {
            if (grabbedObject != null)
            {
                Debug.Log("[VoiceGemini] Deleting grabbed object: " + grabbedObject.name);
                Destroy(grabbedObject);
                grabbedObject = null;
                UpdateStatusText("Deleted object.");
            }
        }
        previousAButtonState = aButtonPressed;

        // ===== Y BUTTON: Undo last spawn =====
        bool yButtonPressed = false;
        leftHand.TryGetFeatureValue(CommonUsages.secondaryButton, out yButtonPressed);

        if (yButtonPressed && !previousYButtonState)
        {
            if (spawnHistory.Count > 0)
            {
                GameObject toRemove = spawnHistory.Pop();
                if (toRemove != null)
                {
                    Debug.Log("[VoiceGemini] Undo: removing " + toRemove.name);
                    Destroy(toRemove);
                    lastSpawnedObject = spawnHistory.Count > 0 ? spawnHistory.Peek() : null;
                    UpdateStatusText("Undone last spawn.");
                }
            }
        }
        previousYButtonState = yButtonPressed;

        // ===== JOYSTICK: Scale + Rotate while grabbed =====
        if (grabbedObject != null)
        {
            Vector2 thumbstick;
            if (rightHand.TryGetFeatureValue(CommonUsages.secondary2DAxis, out thumbstick))
            {
                float joystickY = thumbstick.y;
                if (Mathf.Abs(joystickY) > 0.1f)
                {
                    Vector3 currentScale = grabbedObject.transform.localScale;
                    float scaleFactor = 1 + joystickY * Time.deltaTime * 2f;
                    grabbedObject.transform.localScale = currentScale * scaleFactor;
                }

                float joystickX = thumbstick.x;
                if (Mathf.Abs(joystickX) > 0.1f)
                {
                    grabbedObject.transform.Rotate(Vector3.up, joystickX * Time.deltaTime * 120f, Space.World);
                }
            }
        }
    }

    public void SetGrabbedObject(GameObject obj)
    {
        grabbedObject = obj;
    }

    public void ClearGrabbedObject()
    {
        grabbedObject = null;
    }

    private void OnDictationResult(string finalText)
    {
        Debug.Log("[VoiceGemini] Final transcription: " + finalText);
        lastPromptText = finalText;
        UpdateStatusText("You: " + finalText);

        // ===== STEP 1: Try matching a prefab name (ALWAYS runs first) =====
        if (meshPrefabs != null)
        {
            foreach (GameObject prefab in meshPrefabs)
            {
                if (prefab == null) continue;
                if (finalText.ToLower().Contains(prefab.name.ToLower()))
                {
                    SpawnFurniture(prefab);
                    return;
                }
            }
        }

        // ===== STEP 2: Try direct material matching on last spawned object =====
        if (lastSpawnedObject != null && availableMaterials != null)
        {
            foreach (Material mat in availableMaterials)
            {
                if (mat == null) continue;
                // Check if any word in the speech matches any word in the material name
                string[] speechWords = finalText.ToLower().Split(' ');
                string matNameLower = mat.name.ToLower();

                foreach (string word in speechWords)
                {
                    if (word.Length > 2 && matNameLower.Contains(word))
                    {
                        ApplyMaterialToObject(lastSpawnedObject, mat);
                        UpdateStatusText("Applied: " + mat.name);
                        return;
                    }
                }
            }
        }

        // ===== STEP 3: If no direct match, send to Gemini for texture extraction =====
        if (lastSpawnedObject != null)
        {
            string prompt = finalText + " give me the texture feature you got from this sentence, and the subject in the prompt, and write down each in one word, and give me only the 2 words, separated with commas";
            StartCoroutine(SendPromptRequestToGemini(prompt));
        }
        // ===== STEP 4: If ArchitectAI exists, also send for conversational response =====
        else if (ArchitectAI.Instance != null)
        {
            ArchitectAI.Instance.ProcessUserMessage(finalText);
        }
        else
        {
            UpdateStatusText("Say a furniture name to spawn it first.");
        }
    }

    /// <summary>
    /// Spawns a furniture prefab in front of the camera, grounded to the floor.
    /// </summary>
    private void SpawnFurniture(GameObject prefab)
    {
        Vector3 spawnPos = Camera.main.transform.position + Camera.main.transform.forward * 1.5f;

        // Ground to floor if RoomScanner is available
        if (RoomScanner.Instance != null && RoomScanner.Instance.isRoomLoaded)
        {
            spawnPos.y = RoomScanner.Instance.GetFloorY();
        }

        Quaternion spawnRot = Quaternion.Euler(-90f, 0f, 0f);
        lastSpawnedObject = Instantiate(prefab, spawnPos, spawnRot);
        spawnHistory.Push(lastSpawnedObject);

        Debug.Log("[VoiceGemini] Spawned: " + prefab.name);
        UpdateStatusText("Spawned: " + prefab.name);

        // Debug: Log the spawned object hierarchy
        if (verboseDebug)
        {
            LogObjectHierarchy(lastSpawnedObject);
        }
    }

    /// <summary>
    /// Applies a material to ALL renderers in the object and its children.
    /// This is the KEY function for texture application.
    /// </summary>
    private void ApplyMaterialToObject(GameObject obj, Material mat)
    {
        if (obj == null)
        {
            Debug.LogError("[VoiceGemini] Cannot apply material - object is null!");
            return;
        }

        // Get ALL renderers (MeshRenderer, SkinnedMeshRenderer, etc.) in children
        Renderer[] renderers = obj.GetComponentsInChildren<Renderer>(true); // true = include inactive

        if (verboseDebug)
        {
            Debug.Log($"[VoiceGemini] Applying material '{mat.name}' to '{obj.name}'");
            Debug.Log($"[VoiceGemini] Found {renderers.Length} renderer(s)");
        }

        if (renderers.Length == 0)
        {
            Debug.LogError($"[VoiceGemini] NO RENDERERS found on '{obj.name}' or any children!");
            Debug.LogError("[VoiceGemini] Check that the prefab has MeshRenderer components.");
            LogObjectHierarchy(obj);
            return;
        }

        foreach (Renderer rend in renderers)
        {
            // Replace ALL materials on this renderer (some meshes have multiple material slots)
            Material[] newMats = new Material[rend.materials.Length];
            for (int i = 0; i < newMats.Length; i++)
            {
                newMats[i] = mat;
            }
            rend.materials = newMats;

            if (verboseDebug)
            {
                Debug.Log($"[VoiceGemini]   Applied to: {rend.gameObject.name} ({rend.GetType().Name}, {rend.materials.Length} slot(s))");
            }
        }

        Debug.Log($"[VoiceGemini] SUCCESS: Applied '{mat.name}' to {renderers.Length} renderer(s) on '{obj.name}'");
    }

    /// <summary>
    /// Debug: logs the full hierarchy of a GameObject to help diagnose renderer issues.
    /// </summary>
    private void LogObjectHierarchy(GameObject obj)
    {
        Debug.Log($"[VoiceGemini] === HIERARCHY of '{obj.name}' ===");
        foreach (Transform t in obj.GetComponentsInChildren<Transform>(true))
        {
            Renderer r = t.GetComponent<Renderer>();
            MeshFilter mf = t.GetComponent<MeshFilter>();
            Debug.Log($"[VoiceGemini]   {t.name} | Renderer: {(r != null ? r.GetType().Name : "NONE")} | MeshFilter: {(mf != null ? "YES" : "NONE")} | Active: {t.gameObject.activeSelf}");
        }
        Debug.Log("[VoiceGemini] === END HIERARCHY ===");
    }

    // ===== UI HELPERS =====

    private void UpdateStatusText(string text)
    {
        if (statusText != null) statusText.text = text;
    }

    private void UpdateAIResponseText(string text)
    {
        if (aiResponseText != null) aiResponseText.text = text;
    }

    // ===== GEMINI TEXTURE EXTRACTION (fallback when direct matching fails) =====

    private IEnumerator SendPromptRequestToGemini(string promptText)
    {
        string url = $"{apiEndpoint}?key={apiKey}";
        string jsonData = "{\"contents\": [{\"parts\": [{\"text\": \"" + promptText + "\"}]}]}";

        byte[] jsonToSend = Encoding.UTF8.GetBytes(jsonData);

        using (UnityWebRequest www = new UnityWebRequest(url, "POST"))
        {
            www.uploadHandler = new UploadHandlerRaw(jsonToSend);
            www.downloadHandler = new DownloadHandlerBuffer();
            www.SetRequestHeader("Content-Type", "application/json");

            yield return www.SendWebRequest();

            if (www.result != UnityWebRequest.Result.Success)
            {
                Debug.LogError("[VoiceGemini] Gemini Error: " + www.error);
                UpdateStatusText("API Error. Try again.");
            }
            else
            {
                Debug.Log("[VoiceGemini] Gemini response received.");
                Response response = JsonUtility.FromJson<Response>(www.downloadHandler.text);
                if (response.candidates != null && response.candidates.Length > 0 && response.candidates[0].content.parts.Length > 0)
                {
                    string result = response.candidates[0].content.parts[0].text;
                    Debug.Log("[VoiceGemini] Gemini raw: " + result);

                    // Clean up Gemini response
                    result = result.Trim().Replace("*", "").Replace("`", "").Replace("\n", "").Replace("\r", "");
                    Debug.Log("[VoiceGemini] Gemini cleaned: " + result);

                    string[] words = result.Split(',');
                    if (words.Length > 0 && lastSpawnedObject != null)
                    {
                        string textureWord = words[0].Trim().ToLower();
                        Debug.Log("[VoiceGemini] Searching for texture keyword: '" + textureWord + "'");

                        bool found = false;
                        foreach (Material mat in availableMaterials)
                        {
                            if (mat == null) continue;
                            if (mat.name.ToLower().Contains(textureWord))
                            {
                                ApplyMaterialToObject(lastSpawnedObject, mat);
                                UpdateStatusText("Applied: " + mat.name);
                                found = true;
                                break;
                            }
                        }

                        if (!found)
                        {
                            Debug.LogWarning($"[VoiceGemini] No material matches keyword '{textureWord}'");
                            UpdateStatusText($"No material found for: {textureWord}");
                        }
                    }
                }
                else
                {
                    Debug.Log("[VoiceGemini] Gemini returned no text.");
                    UpdateStatusText("No response from AI.");
                }
            }
        }
    }
}
