using System;
using System.Collections.Generic;
using UnityEngine;

namespace ADOFAI.EditorTweaks.ChartRendering.Features.Replay
{
    // Plays one random built-in keyboard click through a hidden AudioSource so the Web UI can
    // audition the simulated click volume. Must run on the Unity main thread.
    internal static class ReplayKeyboardSoundPreview
    {
        private static AudioSource? source;
        private static readonly Dictionary<float[], AudioClip> ClipCache = new Dictionary<float[], AudioClip>();
        private static readonly System.Random Rng = new System.Random();

        public static bool Play(int volumePercent, out string? error)
        {
            error = null;
            try
            {
                if (ReplayKeyboardAudio.VolumeScale(volumePercent) <= 0f)
                {
                    return true;
                }

                if (!ReplayKeyboardAudio.TryGetRandomClick(out float[] samples, out int sampleRate))
                {
                    error = "没有可用的键盘音效资源。";
                    return false;
                }

                if (source == null)
                {
                    GameObject host = new GameObject("ADOFAI.EditorTweaks.ChartRendering.Replay.KeyboardSoundPreview");
                    UnityEngine.Object.DontDestroyOnLoad(host);
                    source = host.AddComponent<AudioSource>();
                    source.playOnAwake = false;
                    source.loop = false;
                    source.spatialBlend = 0f;
                    source.ignoreListenerPause = true;
                    source.volume = 1f;
                }

                if (!ClipCache.TryGetValue(samples, out AudioClip? clip) || clip == null)
                {
                    float[] sourceSamples = samples;
                    clip = AudioClip.Create("ReplayKeyboardClick", sourceSamples.Length, 1, sampleRate, false, data =>
                    {
                        int count = Math.Min(data.Length, sourceSamples.Length);
                        Array.Copy(sourceSamples, 0, data, 0, count);
                    });
                    ClipCache[sourceSamples] = clip;
                }

                float gain = ReplayKeyboardAudio.BaseVolume * ReplayKeyboardAudio.VolumeScale(volumePercent)
                    * (0.8f + (float)Rng.NextDouble() * 0.4f);
                source.PlayOneShot(clip, Mathf.Clamp01(gain));
                return true;
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return false;
            }
        }
    }
}
