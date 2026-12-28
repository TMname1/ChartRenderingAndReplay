using System;
using System.IO;

namespace ADOFAI.EditorTweaks.ChartRendering.Features.ChartRendering
{
    // Shifts a float32 PCM WAV in time without changing its duration: a positive shift delays the
    // audio (silence is inserted at the head, the tail is trimmed), a negative shift advances it.
    //
    // During a render the captured music runs on real audio time while the forced visual clock and
    // replay follow the calibrated conductor song position, which lags the music by the player's
    // input offset. Shifting the captured audio later by that offset puts music beats back on the
    // visual/hit/replay timeline, so the finished video is a zero-offset video.
    internal static class ChartRenderAudioAlignment
    {
        private const int BytesPerFloat = 4;
        private const int HeaderScanBytes = 65536;
        private const int CopyChunkBytes = 1 << 20;

        public static bool TryShiftFloatWav(string inputPath, string outputPath, double shiftSeconds, out string error)
        {
            error = string.Empty;
            try
            {
                if (string.IsNullOrEmpty(inputPath) || !File.Exists(inputPath))
                {
                    error = "input audio does not exist";
                    return false;
                }

                if (!TryReadFormat(inputPath, out int sampleRate, out int channels, out long dataOffset, out long dataBytes)
                    || sampleRate <= 0 || channels <= 0 || dataBytes <= 0)
                {
                    error = "unsupported or empty WAV";
                    return false;
                }

                long frameBytes = (long)channels * BytesPerFloat;
                long totalFrames = dataBytes / frameBytes;
                if (totalFrames <= 0)
                {
                    error = "empty WAV data";
                    return false;
                }

                long shiftFrames = (long)Math.Round(shiftSeconds * sampleRate);
                if (shiftFrames == 0)
                {
                    return false;
                }

                if (Math.Abs(shiftFrames) >= totalFrames)
                {
                    error = "shift exceeds audio length";
                    return false;
                }

                string outputDirectory = Path.GetDirectoryName(outputPath) ?? string.Empty;
                if (outputDirectory.Length > 0)
                {
                    Directory.CreateDirectory(outputDirectory);
                }
                using (FileStream input = File.OpenRead(inputPath))
                using (FileStream output = File.Create(outputPath))
                {
                    // The header is copied verbatim: the total data byte count is unchanged.
                    CopyRange(input, output, 0L, dataOffset);
                    if (shiftFrames > 0)
                    {
                        WriteZeros(output, shiftFrames * frameBytes);
                        CopyRange(input, output, dataOffset, (totalFrames - shiftFrames) * frameBytes);
                    }
                    else
                    {
                        long skipFrames = -shiftFrames;
                        CopyRange(input, output, dataOffset + skipFrames * frameBytes, (totalFrames - skipFrames) * frameBytes);
                        WriteZeros(output, skipFrames * frameBytes);
                    }
                }

                return true;
            }
            catch (Exception exception)
            {
                error = exception.Message;
                TryDeleteQuietly(outputPath);
                return false;
            }
        }

        private static bool TryReadFormat(string path, out int sampleRate, out int channels, out long dataOffset, out long dataBytes)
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

                    return TryParseFloatWaveHeader(bytes, read, out sampleRate, out channels, out dataOffset, out dataBytes)
                        && dataOffset >= 0
                        && dataBytes > 0
                        && dataOffset + dataBytes <= stream.Length;
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool TryParseFloatWaveHeader(byte[] bytes, int length, out int sampleRate, out int channels, out long dataOffset, out long dataBytes)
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

            position += 4;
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
                    dataBytes = size;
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

        private static void CopyRange(Stream input, Stream output, long offset, long count)
        {
            input.Position = offset;
            byte[] buffer = new byte[CopyChunkBytes];
            long remaining = count;
            while (remaining > 0)
            {
                int want = (int)Math.Min(buffer.Length, remaining);
                int read = input.Read(buffer, 0, want);
                if (read <= 0)
                {
                    throw new EndOfStreamException("Unexpected end of WAV data.");
                }

                output.Write(buffer, 0, read);
                remaining -= read;
            }
        }

        private static void WriteZeros(Stream output, long count)
        {
            byte[] buffer = new byte[CopyChunkBytes];
            long remaining = count;
            while (remaining > 0)
            {
                int want = (int)Math.Min(buffer.Length, remaining);
                output.Write(buffer, 0, want);
                remaining -= want;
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
    }
}
