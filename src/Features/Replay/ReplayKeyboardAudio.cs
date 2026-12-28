using System;
using System.Collections.Generic;
using System.IO;
using ADOFAI.EditorTweaks.ChartRendering.Features.ChartRendering;

namespace ADOFAI.EditorTweaks.ChartRendering.Features.Replay
{
    // Mixes a simulated mechanical-keyboard key-down click into the captured render audio, driven by
    // the loaded replay's key timeline. Runs on the render finalize worker thread, so it must stay
    // free of Unity main-thread APIs. Any failure is swallowed: the render then keeps the original
    // audio instead of failing because an optional sound could not be added.
    internal static class ReplayKeyboardAudio
    {
        private const string ResourceFolderName = "KeyboardSounds";
        private const int SourceSampleRate = 48000;
        public const float BaseVolume = 0.75f;
        private const int HeaderScanBytes = 65536;

        private static List<float[]>? cachedClicks;
        private static readonly object ClickLock = new object();
        private static readonly Random PreviewRandom = new Random();

        // Returns true when the mixed output file was written; false means the caller should keep
        // using the original captured audio (nothing to mix, no samples, or an unrecoverable error).
        // replayClockOffset converts recorded key timestamps (DspToSongSeconds domain) into the
        // conductor song-position domain that startSongPosition and the rendered frames use.
        public static bool MixIntoCapturedAudio(string capturedAudioPath, string outputAudioPath, double startSongPosition, double replayClockOffset, float pitch, int volumePercent)
        {
            try
            {
                ReplayFile? replay = ReplayPlayback.Loaded;
                if (replay == null || replay.keys.Count == 0)
                {
                    return false;
                }

                List<float[]>? clicks = LoadClicks();
                if (clicks == null || clicks.Count == 0)
                {
                    ChartRenderDiagnostics.Log("Keyboard sound: no built-in click samples were found; skipping.");
                    return false;
                }

                if (!File.Exists(capturedAudioPath))
                {
                    ChartRenderDiagnostics.Log("Keyboard sound: captured audio does not exist; skipping.");
                    return false;
                }

                int sampleRate;
                int channels;
                long dataOffset;
                long dataBytes;
                if (!TryReadCapturedWaveHeader(capturedAudioPath, out sampleRate, out channels, out dataOffset, out dataBytes)
                    || sampleRate <= 0 || channels <= 0 || dataBytes <= 0)
                {
                    ChartRenderDiagnostics.Log("Keyboard sound: could not parse the captured WAV header; skipping.");
                    return false;
                }

                long frames = dataBytes / (channels * sizeof(float));
                if (frames <= 0)
                {
                    return false;
                }

                List<ClickPlacement> placements = BuildPlacements(replay, clicks, startSongPosition, replayClockOffset, pitch, volumePercent, sampleRate, frames);
                if (placements.Count == 0)
                {
                    ChartRenderDiagnostics.Log("Keyboard sound: no key-down events landed inside the captured audio; skipping.");
                    return false;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(outputAudioPath) ?? string.Empty);
                using (FileStream input = File.OpenRead(capturedAudioPath))
                using (FileStream output = File.Create(outputAudioPath))
                {
                    CopyHeader(input, output, dataOffset);

                    const int chunkFrames = 1 << 18;
                    float[] chunk = new float[chunkFrames * channels];
                    int placementIndex = 0;
                    long framePos = 0;

                    while (framePos < frames)
                    {
                        int n = (int)Math.Min(chunkFrames, frames - framePos);
                        int floats = n * channels;
                        ReadFloats(input, chunk, floats);

                        while (placementIndex < placements.Count && placements[placementIndex].EndFrame <= framePos)
                        {
                            placementIndex++;
                        }

                        for (int i = placementIndex; i < placements.Count; i++)
                        {
                            ClickPlacement placement = placements[i];
                            if (placement.StartFrame >= framePos + n)
                            {
                                break;
                            }

                            long overlapStart = Math.Max(placement.StartFrame, framePos);
                            long overlapEnd = Math.Min(placement.EndFrame, framePos + n);
                            for (long frame = overlapStart; frame < overlapEnd; frame++)
                            {
                                int local = (int)(frame - framePos);
                                int sample = (int)(frame - placement.StartFrame);
                                float value = placement.Samples[sample] * placement.Gain;
                                for (int c = 0; c < channels; c++)
                                {
                                    int index = local * channels + c;
                                    float sum = chunk[index] + value;
                                    if (sum > 1f)
                                    {
                                        sum = 1f;
                                    }
                                    else if (sum < -1f)
                                    {
                                        sum = -1f;
                                    }

                                    chunk[index] = sum;
                                }
                            }
                        }

                        WriteFloats(output, chunk, floats);
                        framePos += n;
                    }
                }

                ChartRenderDiagnostics.Log("Keyboard sound: mixed " + placements.Count + " key-down clicks.");
                return true;
            }
            catch (Exception exception)
            {
                ChartRenderDiagnostics.Log("Keyboard sound: mixing failed (" + exception.Message + "); the original audio will be used.");
                TryDeleteQuietly(outputAudioPath);
                return false;
            }
        }

        private static List<ClickPlacement> BuildPlacements(
            ReplayFile replay,
            List<float[]> clicks,
            double startSongPosition,
            double replayClockOffset,
            float pitch,
            int volumePercent,
            int sampleRate,
            long frames)
        {
            List<ClickPlacement> placements = new List<ClickPlacement>();
            Random random = new Random();
            double safePitch = pitch <= 0.0 ? 1.0 : pitch;

            foreach (ReplayKeyEvent key in replay.keys)
            {
                if (key.up)
                {
                    continue;
                }

                double offsetSeconds = (key.t - replayClockOffset - startSongPosition) / safePitch;
                if (offsetSeconds < 0.0)
                {
                    continue;
                }

                long start = (long)Math.Round(offsetSeconds * sampleRate);
                if (start < 0 || start >= frames)
                {
                    continue;
                }

                float[] source = clicks[random.Next(clicks.Count)];
                float[] samples = sampleRate == SourceSampleRate
                    ? source
                    : ResampleLinear(source, SourceSampleRate, sampleRate);
                if (samples.Length == 0)
                {
                    continue;
                }

                float gain = BaseVolume * VolumeScale(volumePercent) * (0.8f + (float)random.NextDouble() * 0.4f);
                placements.Add(new ClickPlacement(start, start + samples.Length, samples, gain));
            }

            placements.Sort((a, b) => a.StartFrame.CompareTo(b.StartFrame));
            return placements;
        }

        public static float VolumeScale(int volumePercent)
        {
            return Math.Max(0, Math.Min(100, volumePercent)) / 100f;
        }

        // Picks one built-in click sample for the Web UI audition button. Returns false when the
        // resources are missing or failed to load.
        public static bool TryGetRandomClick(out float[] samples, out int sampleRate)
        {
            sampleRate = SourceSampleRate;
            samples = Array.Empty<float>();
            List<float[]>? clicks = LoadClicks();
            if (clicks == null || clicks.Count == 0)
            {
                return false;
            }

            lock (ClickLock)
            {
                samples = clicks[PreviewRandom.Next(clicks.Count)];
            }

            return samples.Length > 0;
        }

        private static List<float[]>? LoadClicks()
        {
            lock (ClickLock)
            {
                if (cachedClicks != null)
                {
                    return cachedClicks.Count == 0 ? null : cachedClicks;
                }

                List<float[]> result = new List<float[]>();
                string directory = Main.Mod == null
                    ? string.Empty
                    : Path.Combine(Main.Mod.Path, "Resources", ResourceFolderName);
                if (Directory.Exists(directory))
                {
                    foreach (string file in Directory.GetFiles(directory, "*.wav"))
                    {
                        if (TryReadClickWave(file, out float[] samples) && samples.Length > 0)
                        {
                            result.Add(samples);
                        }
                    }
                }

                cachedClicks = result;
                return result.Count == 0 ? null : result;
            }
        }

        private static bool TryReadClickWave(string path, out float[] samples)
        {
            samples = Array.Empty<float>();
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                if (!TryParseWaveHeader(bytes, bytes.Length, out int sampleRate, out int channels, out int dataOffset, out int dataBytes)
                    || channels <= 0 || dataBytes <= 0 || dataOffset < 0 || dataOffset + dataBytes > bytes.Length)
                {
                    return false;
                }

                int floatCount = dataBytes / sizeof(float);
                if (floatCount <= 0)
                {
                    return false;
                }

                float[] interleaved = new float[floatCount];
                Buffer.BlockCopy(bytes, dataOffset, interleaved, 0, dataBytes);

                int frameCount = floatCount / channels;
                float[] mono = new float[frameCount];
                for (int frame = 0; frame < frameCount; frame++)
                {
                    float sum = 0f;
                    for (int c = 0; c < channels; c++)
                    {
                        sum += interleaved[frame * channels + c];
                    }

                    mono[frame] = sum / channels;
                }

                samples = sampleRate == SourceSampleRate
                    ? mono
                    : ResampleLinear(mono, sampleRate, SourceSampleRate);
                return samples.Length > 0;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryReadCapturedWaveHeader(string path, out int sampleRate, out int channels, out long dataOffset, out long dataBytes)
        {
            sampleRate = 0;
            channels = 0;
            dataOffset = 0;
            dataBytes = 0;
            try
            {
                using (FileStream stream = File.OpenRead(path))
                {
                    int length = (int)Math.Min(stream.Length, HeaderScanBytes);
                    byte[] bytes = new byte[length];
                    int read = 0;
                    while (read < length)
                    {
                        int count = stream.Read(bytes, read, length - read);
                        if (count <= 0)
                        {
                            break;
                        }

                        read += count;
                    }

                    if (!TryParseWaveHeader(bytes, read, out int parsedRate, out int parsedChannels, out int parsedOffset, out int parsedBytes))
                    {
                        return false;
                    }

                    sampleRate = parsedRate;
                    channels = parsedChannels;
                    dataOffset = parsedOffset;
                    dataBytes = parsedBytes;
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        // Parses a PCM WAV (only IEEE float32 / format tag 3 is accepted) and reports the data chunk.
        private static bool TryParseWaveHeader(byte[] bytes, int length, out int sampleRate, out int channels, out int dataOffset, out int dataBytes)
        {
            sampleRate = 0;
            channels = 0;
            dataOffset = 0;
            dataBytes = 0;

            int position = 0;
            if (!TryReadFourCc(bytes, length, ref position, "RIFF"))
            {
                return false;
            }

            position += 4; // RIFF size
            if (!TryReadFourCc(bytes, length, ref position, "WAVE"))
            {
                return false;
            }

            bool hasFormat = false;
            while (position + 8 <= length)
            {
                string id = ReadFourCc(bytes, length, ref position);
                uint size = BitConverter.ToUInt32(bytes, position);
                position += 4;
                int chunkStart = position;

                if (id == "fmt " && size >= 16)
                {
                    ushort format = BitConverter.ToUInt16(bytes, position);
                    channels = BitConverter.ToUInt16(bytes, position + 2);
                    sampleRate = (int)BitConverter.ToUInt32(bytes, position + 4);
                    ushort bitsPerSample = BitConverter.ToUInt16(bytes, position + 14);
                    if (format != 3 || bitsPerSample != 32)
                    {
                        return false;
                    }

                    hasFormat = true;
                }
                else if (id == "data")
                {
                    dataOffset = chunkStart;
                    dataBytes = (int)Math.Min(int.MaxValue, size);
                    if (hasFormat)
                    {
                        return true;
                    }
                }

                long next = chunkStart + size;
                if ((next & 1) == 1)
                {
                    next++;
                }

                if (next > length || next < position)
                {
                    return false;
                }

                position = (int)next;
            }

            return false;
        }

        private static string ReadFourCc(byte[] bytes, int length, ref int position)
        {
            string value = System.Text.Encoding.ASCII.GetString(bytes, position, 4);
            position += 4;
            return value;
        }

        private static bool TryReadFourCc(byte[] bytes, int length, ref int position, string expected)
        {
            if (position + 4 > length)
            {
                return false;
            }

            string value = ReadFourCc(bytes, length, ref position);
            return value == expected;
        }

        private static float[] ResampleLinear(float[] input, int sourceRate, int targetRate)
        {
            if (sourceRate <= 0 || targetRate <= 0 || input.Length == 0)
            {
                return Array.Empty<float>();
            }

            if (sourceRate == targetRate)
            {
                return input;
            }

            double step = (double)sourceRate / targetRate;
            int outputLength = Math.Max(1, (int)Math.Round(input.Length / step));
            float[] output = new float[outputLength];
            for (int i = 0; i < outputLength; i++)
            {
                double position = i * step;
                int index = (int)position;
                double fraction = position - index;
                int next = Math.Min(index + 1, input.Length - 1);
                output[i] = (float)(input[index] * (1.0 - fraction) + input[next] * fraction);
            }

            return output;
        }

        private static void CopyHeader(Stream input, Stream output, long dataOffset)
        {
            input.Position = 0;
            byte[] buffer = new byte[8192];
            long remaining = dataOffset;
            while (remaining > 0)
            {
                int count = (int)Math.Min(buffer.Length, remaining);
                ReadExactly(input, buffer, count);
                output.Write(buffer, 0, count);
                remaining -= count;
            }
        }

        private static void ReadFloats(Stream stream, float[] destination, int count)
        {
            byte[] bytes = new byte[count * sizeof(float)];
            ReadExactly(stream, bytes, bytes.Length);
            Buffer.BlockCopy(bytes, 0, destination, 0, bytes.Length);
        }

        private static void WriteFloats(Stream stream, float[] source, int count)
        {
            byte[] bytes = new byte[count * sizeof(float)];
            Buffer.BlockCopy(source, 0, bytes, 0, bytes.Length);
            stream.Write(bytes, 0, bytes.Length);
        }

        private static void ReadExactly(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0)
                {
                    throw new EndOfStreamException("Unexpected end of WAV data.");
                }

                offset += read;
            }
        }

        private static void TryDeleteQuietly(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
            }
        }

        private readonly struct ClickPlacement
        {
            public ClickPlacement(long startFrame, long endFrame, float[] samples, float gain)
            {
                StartFrame = startFrame;
                EndFrame = endFrame;
                Samples = samples;
                Gain = gain;
            }

            public long StartFrame { get; }

            public long EndFrame { get; }

            public float[] Samples { get; }

            public float Gain { get; }
        }
    }
}
