using UnityEngine;

[RequireComponent(typeof(AudioSource))]
public class DistanceFadeAudio : MonoBehaviour
{
    [Header("Слушатель")]
    [SerializeField] private Transform listener;

    [Header("Дистанции (в юнитах мира)")]
    [SerializeField] private float minDistance = 2f;
    [SerializeField] private float maxDistance = 20f;

    [Header("Громкость")]
    [SerializeField, Range(0f, 1f)] private float multiplier = 1f;

    private AudioSource source;
    private float baseVolume;

    private void Awake()
    {
        source = GetComponent<AudioSource>();
        if (source != null) baseVolume = source.volume;
        if (listener == null)
            listener = FindAudioListener();
    }

    private void Update()
    {
        if (source == null) return;
        if (listener == null)
        {
            listener = FindAudioListener();
            if (listener == null)
            {
                // Do not leave a stale, possibly silent distance fade behind
                // when the listener is temporarily missing.
                source.volume = Mathf.Clamp01(baseVolume * GameAudio.GetChannelVolume(source));
                return;
            }
        }

        float dist = Vector3.Distance(transform.position, listener.position);
        float t = Mathf.InverseLerp(minDistance, maxDistance, dist);
        float channel = GameAudio.GetChannelVolume(source);
        source.volume = Mathf.Clamp01(baseVolume * (1f - t) * multiplier * channel);
    }

    private static Transform FindAudioListener()
    {
        AudioListener l = Object.FindAnyObjectByType<AudioListener>();
        return l != null ? l.transform : null;
    }
}
