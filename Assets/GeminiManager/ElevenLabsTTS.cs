// ElevenLabsTTS.cs
// Text-to-speech using the official com.rest.elevenlabs Unity SDK package.
// Authentication is handled via the ElevenLabsConfiguration scriptable object in Resources/.
// No manual API key management needed.

using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using ElevenLabs;
using ElevenLabs.Models;
using ElevenLabs.TextToSpeech;
using ElevenLabs.Voices;

public class ElevenLabsTTS : MonoBehaviour
{
    public static ElevenLabsTTS Instance { get; private set; }

    [Header("ElevenLabs SDK Configuration")]
    [Tooltip("Optional: drag the ElevenLabsConfiguration asset from Resources. If empty, the SDK auto-loads it.")]
    public ElevenLabsConfiguration configuration;

    [Tooltip("Voice ID — Rachel: 21m00Tcm4TlvDq8ikWAM, Adam: pNInz6obpgDQGcFmaJgB. Leave empty to use the first available voice.")]
    public string voiceId = "21m00Tcm4TlvDq8ikWAM";

    [Header("Voice Settings")]
    [Range(0f, 1f)]
    public float stability = 0.5f;
    [Range(0f, 1f)]
    public float similarityBoost = 0.75f;
    [Range(0f, 1f)]
    public float style = 0.0f;

    [Header("Audio")]
    public AudioSource audioSource;

    [Header("Status")]
    public bool isSpeaking = false;

    private ElevenLabsClient client;
    private Voice selectedVoice;
    private CancellationTokenSource currentCts;

    private void Awake()
    {
        Instance = this;

        // Auto-create AudioSource if not assigned
        if (audioSource == null)
        {
            audioSource = gameObject.AddComponent<AudioSource>();
            audioSource.playOnAwake = false;
            audioSource.spatialBlend = 0f; // 2D sound
        }
    }

    private async void Start()
    {
        try
        {
            // Create the ElevenLabs client — auth is loaded from the scriptable object automatically
            if (configuration != null)
            {
                client = new ElevenLabsClient(configuration);
            }
            else
            {
                // SDK auto-loads ElevenLabsConfiguration from Resources/
                client = new ElevenLabsClient();
            }

            Debug.Log("[ElevenLabs] SDK client initialized. Auth valid: " + client.HasValidAuthentication);

            if (!client.HasValidAuthentication)
            {
                Debug.LogError("[ElevenLabs] Invalid authentication. Ensure your API key is set in the ElevenLabsConfiguration asset in Resources/.");
                return;
            }

            // Resolve the voice
            if (!string.IsNullOrEmpty(voiceId))
            {
                selectedVoice = new Voice(voiceId, "CustomVoice");
                Debug.Log($"[ElevenLabs] Using voice ID: {voiceId}");
            }
            else
            {
                // Fetch the first available voice
                var allVoices = await client.VoicesEndpoint.GetAllVoicesAsync();
                if (allVoices != null && allVoices.Count > 0)
                {
                    selectedVoice = allVoices[0];
                    Debug.Log($"[ElevenLabs] Auto-selected voice: {selectedVoice.Name} ({selectedVoice.Id})");
                }
                else
                {
                    Debug.LogError("[ElevenLabs] No voices available on this account.");
                }
            }
        }
        catch (System.Exception ex)
        {
            Debug.LogError($"[ElevenLabs] Initialization failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Speak the given text using ElevenLabs TTS via the official SDK.
    /// If already speaking, the previous speech is interrupted.
    /// </summary>
    public async void Speak(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            Debug.LogWarning("[ElevenLabs] Empty text, nothing to speak.");
            return;
        }

        if (client == null || !client.HasValidAuthentication)
        {
            Debug.LogWarning("[ElevenLabs] Client not ready. Skipping TTS. Text was: " + text);
            return;
        }

        if (selectedVoice == null)
        {
            Debug.LogWarning("[ElevenLabs] No voice selected. Skipping TTS.");
            return;
        }

        // Interrupt current speech
        StopSpeaking();

        // Truncate very long text to avoid timeouts
        if (text.Length > 500)
        {
            text = text.Substring(0, 500);
            Debug.Log("[ElevenLabs] Text truncated to 500 chars for TTS.");
        }

        currentCts = new CancellationTokenSource();

        try
        {
            isSpeaking = true;

            Debug.Log($"[ElevenLabs] Requesting TTS for: \"{(text.Length > 60 ? text.Substring(0, 60) + "..." : text)}\"");

            var voiceSettings = new ElevenLabs.Voices.VoiceSettings(
                stability: stability,
                similarityBoost: similarityBoost,
                style: style
            );

            var request = new TextToSpeechRequest(
                voice: selectedVoice,
                text: text,
                voiceSettings: voiceSettings,
                model: Model.FlashV2,
                outputFormat: OutputFormat.PCM_24000
            );

            var voiceClip = await client.TextToSpeechEndpoint.TextToSpeechAsync(request, currentCts.Token);

            if (currentCts.IsCancellationRequested) return;

            AudioClip clip = voiceClip.AudioClip;
            if (clip == null)
            {
                Debug.LogWarning("[ElevenLabs] AudioClip was null from SDK response.");
                isSpeaking = false;
                return;
            }

            audioSource.clip = clip;
            audioSource.Play();

            Debug.Log($"[ElevenLabs] Playing TTS audio ({clip.length:F1}s)");

            // Wait for audio to finish
            await WaitForAudioAsync(clip.length, currentCts.Token);

            isSpeaking = false;

            // Dispose the VoiceClip native data
            voiceClip.Dispose();
        }
        catch (TaskCanceledException)
        {
            Debug.Log("[ElevenLabs] TTS cancelled.");
        }
        catch (System.Exception ex)
        {
            Debug.LogError($"[ElevenLabs] TTS Error: {ex.Message}");
            isSpeaking = false;
        }
    }

    /// <summary>
    /// Stop speaking immediately.
    /// </summary>
    public void StopSpeaking()
    {
        currentCts?.Cancel();
        currentCts?.Dispose();
        currentCts = null;

        if (audioSource != null)
        {
            audioSource.Stop();
        }
        isSpeaking = false;
    }

    /// <summary>
    /// Async wait wrapper to allow cancellation while audio plays.
    /// </summary>
    private async Task WaitForAudioAsync(float seconds, CancellationToken token)
    {
        float elapsed = 0f;
        while (elapsed < seconds)
        {
            if (token.IsCancellationRequested) return;
            await Task.Yield();
            elapsed += Time.deltaTime;
        }
    }

    private void OnDestroy()
    {
        StopSpeaking();
    }
}
