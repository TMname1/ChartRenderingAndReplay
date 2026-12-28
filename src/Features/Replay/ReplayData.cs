using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace ADOFAI.EditorTweaks.ChartRendering.Features.Replay
{
    // .replay file = gzip-compressed JSON. Hit margins are stored by enum NAME so files stay
    // readable across game versions that renumber the HitMargin enum (3.4.0 split Perfect).
    [Serializable]
    public sealed class ReplayFile
    {
        public int formatVersion = 1;
        public ReplayMeta meta = new ReplayMeta();
        public List<ReplayKeyEvent> keys = new List<ReplayKeyEvent>();
        public List<ReplayJudgement> judgements = new List<ReplayJudgement>();
    }

    [Serializable]
    public sealed class ReplayMeta
    {
        public int startingFloorId;
        public int endingFloorId;
        public int totalFloorCount;
        // X-accuracy fraction (0..1): weighted average of hit margins, never exceeds 1.
        public double accuracy;
        public string artist = string.Empty;
        public string song = string.Empty;
        public string author = string.Empty;
        public string levelPath = string.Empty;
        public string gameVersion = string.Empty;
        public string modVersion = string.Empty;
        public string recordedAt = string.Empty;
        public bool noFail;
        // True when the recording ended by landing on the level portal (a full/cleared run). The
        // winning press happens on the last regular tile (endingFloorId) and lands on the portal
        // floor one step later; render ranges must include that floor or the final press is lost.
        public bool endedByPortal;
        public int holdBehavior;
        public int hitMarginLimit;
        public double calibrationMs;
        public float pitch = 1f;
        public int difficulty;
    }

    [Serializable]
    public sealed class ReplayKeyEvent
    {
        // Song seconds in conductor time (pitch-adjusted), same domain as songposition_minusi.
        public double t;
        // Unity KeyCode integer value.
        public int k;
        public bool up;
        // Floor seqID delta since the previous key event; absolute floors are reconstructed on load.
        public int df;
        public bool auto;
        public bool locked;
    }

    [Serializable]
    public sealed class ReplayJudgement
    {
        public string margin = string.Empty;
        public bool hasError;
        public double error;
        public int df;
    }

    // Serialization is done by hand rather than JsonUtility: Unity's serializer drops the nested
    // custom types (meta / keys / judgements) when they come from a mod assembly loaded at runtime,
    // which produced files containing only formatVersion. Writing and reading the JSON explicitly
    // keeps every field regardless of the runtime's serializer registration.
    internal static class ReplayCodec
    {
        public const string FileExtension = ".replay";

        public static void Save(ReplayFile replay, string path)
        {
            string json = Write(replay);
            byte[] raw = Encoding.UTF8.GetBytes(json);
            using (FileStream file = File.Create(path))
            using (GZipStream gzip = new GZipStream(file, System.IO.Compression.CompressionLevel.Optimal))
            {
                gzip.Write(raw, 0, raw.Length);
            }
        }

        public static ReplayFile? Load(string path)
        {
            using (FileStream file = File.OpenRead(path))
            using (GZipStream gzip = new GZipStream(file, CompressionMode.Decompress))
            using (MemoryStream buffer = new MemoryStream())
            {
                gzip.CopyTo(buffer);
                string json = Encoding.UTF8.GetString(buffer.ToArray());
                return Read(json);
            }
        }

        private static string Write(ReplayFile replay)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"formatVersion\":").Append(replay.formatVersion.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"meta\":{");
            ReplayMeta m = replay.meta ?? new ReplayMeta();
            sb.Append("\"startingFloorId\":").Append(m.startingFloorId.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"endingFloorId\":").Append(m.endingFloorId.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"totalFloorCount\":").Append(m.totalFloorCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"accuracy\":").Append(m.accuracy.ToString("R", CultureInfo.InvariantCulture));
            sb.Append(",\"artist\":"); WriteString(sb, m.artist);
            sb.Append(",\"song\":"); WriteString(sb, m.song);
            sb.Append(",\"author\":"); WriteString(sb, m.author);
            sb.Append(",\"levelPath\":"); WriteString(sb, m.levelPath);
            sb.Append(",\"gameVersion\":"); WriteString(sb, m.gameVersion);
            sb.Append(",\"modVersion\":"); WriteString(sb, m.modVersion);
            sb.Append(",\"recordedAt\":"); WriteString(sb, m.recordedAt);
            sb.Append(",\"noFail\":").Append(m.noFail ? "true" : "false");
            sb.Append(",\"endedByPortal\":").Append(m.endedByPortal ? "true" : "false");
            sb.Append(",\"holdBehavior\":").Append(m.holdBehavior.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"hitMarginLimit\":").Append(m.hitMarginLimit.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"calibrationMs\":").Append(m.calibrationMs.ToString("R", CultureInfo.InvariantCulture));
            sb.Append(",\"pitch\":").Append(m.pitch.ToString("R", CultureInfo.InvariantCulture));
            sb.Append(",\"difficulty\":").Append(m.difficulty.ToString(CultureInfo.InvariantCulture));
            sb.Append("},\"keys\":[");
            for (int i = 0; i < replay.keys.Count; i++)
            {
                ReplayKeyEvent k = replay.keys[i];
                if (i > 0) sb.Append(',');
                sb.Append("{\"t\":").Append(k.t.ToString("R", CultureInfo.InvariantCulture));
                sb.Append(",\"k\":").Append(k.k.ToString(CultureInfo.InvariantCulture));
                sb.Append(",\"up\":").Append(k.up ? "true" : "false");
                sb.Append(",\"df\":").Append(k.df.ToString(CultureInfo.InvariantCulture));
                sb.Append(",\"auto\":").Append(k.auto ? "true" : "false");
                sb.Append(",\"locked\":").Append(k.locked ? "true" : "false");
                sb.Append('}');
            }
            sb.Append("],\"judgements\":[");
            for (int i = 0; i < replay.judgements.Count; i++)
            {
                ReplayJudgement j = replay.judgements[i];
                if (i > 0) sb.Append(',');
                sb.Append("{\"margin\":"); WriteString(sb, j.margin);
                sb.Append(",\"hasError\":").Append(j.hasError ? "true" : "false");
                sb.Append(",\"error\":").Append(j.error.ToString("R", CultureInfo.InvariantCulture));
                sb.Append(",\"df\":").Append(j.df.ToString(CultureInfo.InvariantCulture));
                sb.Append('}');
            }
            sb.Append("]}");
            return sb.ToString();
        }

        private static void WriteString(StringBuilder sb, string? value)
        {
            sb.Append('"');
            foreach (char c in value ?? string.Empty)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        private static ReplayFile? Read(string json)
        {
            if (MiniJson.Parse(json) is not Dictionary<string, object> root)
            {
                return null;
            }
            ReplayFile replay = new ReplayFile
            {
                formatVersion = GetInt(root, "formatVersion"),
                meta = ReadMeta(GetObject(root, "meta")),
                keys = new List<ReplayKeyEvent>(),
                judgements = new List<ReplayJudgement>()
            };
            if (replay.formatVersion != 1)
            {
                return null;
            }
            if (root.TryGetValue("keys", out object? keysValue) && keysValue is List<object> keys)
            {
                foreach (object item in keys)
                {
                    if (item is Dictionary<string, object> k)
                    {
                        replay.keys.Add(new ReplayKeyEvent
                        {
                            t = GetDouble(k, "t"),
                            k = GetInt(k, "k"),
                            up = GetBool(k, "up"),
                            df = GetInt(k, "df"),
                            auto = GetBool(k, "auto"),
                            locked = GetBool(k, "locked")
                        });
                    }
                }
            }
            if (root.TryGetValue("judgements", out object? judgementsValue) && judgementsValue is List<object> judgements)
            {
                foreach (object item in judgements)
                {
                    if (item is Dictionary<string, object> j)
                    {
                        replay.judgements.Add(new ReplayJudgement
                        {
                            margin = GetString(j, "margin"),
                            hasError = GetBool(j, "hasError"),
                            error = GetDouble(j, "error"),
                            df = GetInt(j, "df")
                        });
                    }
                }
            }
            return replay;
        }

        private static ReplayMeta ReadMeta(Dictionary<string, object>? m)
        {
            ReplayMeta meta = new ReplayMeta();
            if (m == null)
            {
                return meta;
            }
            meta.startingFloorId = GetInt(m, "startingFloorId");
            meta.endingFloorId = GetInt(m, "endingFloorId");
            meta.totalFloorCount = GetInt(m, "totalFloorCount");
            meta.accuracy = GetDouble(m, "accuracy");
            meta.artist = GetString(m, "artist");
            meta.song = GetString(m, "song");
            meta.author = GetString(m, "author");
            meta.levelPath = GetString(m, "levelPath");
            meta.gameVersion = GetString(m, "gameVersion");
            meta.modVersion = GetString(m, "modVersion");
            meta.recordedAt = GetString(m, "recordedAt");
            meta.noFail = GetBool(m, "noFail");
            meta.endedByPortal = GetBool(m, "endedByPortal");
            meta.holdBehavior = GetInt(m, "holdBehavior");
            meta.hitMarginLimit = GetInt(m, "hitMarginLimit");
            meta.calibrationMs = GetDouble(m, "calibrationMs");
            meta.pitch = (float)GetDouble(m, "pitch");
            if (meta.pitch == 0f) meta.pitch = 1f;
            meta.difficulty = GetInt(m, "difficulty");
            return meta;
        }

        private static Dictionary<string, object>? GetObject(Dictionary<string, object> d, string key)
            => d.TryGetValue(key, out object? value) ? value as Dictionary<string, object> : null;

        private static string GetString(Dictionary<string, object> d, string key)
            => d.TryGetValue(key, out object? value) && value is string s ? s : string.Empty;

        private static int GetInt(Dictionary<string, object> d, string key)
            => d.TryGetValue(key, out object? value) && value is double n ? (int)n : 0;

        private static double GetDouble(Dictionary<string, object> d, string key)
            => d.TryGetValue(key, out object? value) && value is double n ? n : 0.0;

        private static bool GetBool(Dictionary<string, object> d, string key)
            => d.TryGetValue(key, out object? value) && value is bool b && b;

        public static string MakeFileName(ReplayMeta meta)
        {
            string info = CleanRichText(meta.artist);
            string song = CleanRichText(meta.song);
            string basis = info.Length > 0 && song.Length > 0 ? info + " - " + song
                : song.Length > 0 ? song
                : info.Length > 0 ? info
                : "level";
            foreach (char invalid in Path.GetInvalidFileNameChars())
            {
                basis = basis.Replace(invalid, '_');
            }
            basis = basis.Trim().TrimEnd('.');
            if (basis.Length > 80)
            {
                basis = basis.Substring(0, 80).TrimEnd();
            }
            if (basis.Length == 0)
            {
                basis = "level";
            }

            int startPercent = FloorPercent(meta.startingFloorId, meta.totalFloorCount);
            int endPercent = FloorPercent(meta.endingFloorId, meta.totalFloorCount);
            double accuracy = Math.Max(0.0, Math.Min(100.0, meta.accuracy * 100.0));
            string accText = accuracy.ToString("0.##", CultureInfo.InvariantCulture);
            return $"{basis} - [{startPercent}%-{endPercent}%] {accText}%{FileExtension}";
        }

        private static int FloorPercent(int floorId, int totalFloorCount)
        {
            if (totalFloorCount <= 1)
            {
                return 100;
            }
            int clamped = Math.Max(0, Math.Min(floorId, totalFloorCount - 1));
            return (int)Math.Round(clamped * 100.0 / (totalFloorCount - 1), MidpointRounding.AwayFromZero);
        }

        // Song / artist strings can carry Unity rich-text tags (<color=#...>, <b>, ...); strip them so
        // they do not leak into file names as "_color=#FFF0FF_" fragments.
        private static string CleanRichText(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }
            string stripped = Regex.Replace(value, "<[^>]*>", string.Empty);
            return stripped.Trim();
        }
    }

    // Minimal JSON reader for the fixed .replay schema: objects, arrays, strings, numbers, bools, null.
    internal static class MiniJson
    {
        public static object? Parse(string json)
        {
            int index = 0;
            object? value = ParseValue(json, ref index);
            return value;
        }

        private static object? ParseValue(string s, ref int i)
        {
            SkipWhitespace(s, ref i);
            if (i >= s.Length) return null;
            char c = s[i];
            switch (c)
            {
                case '{': return ParseObject(s, ref i);
                case '[': return ParseArray(s, ref i);
                case '"': return ParseString(s, ref i);
                case 't': i += 4; return true;
                case 'f': i += 5; return false;
                case 'n': i += 4; return null;
                default: return ParseNumber(s, ref i);
            }
        }

        private static Dictionary<string, object> ParseObject(string s, ref int i)
        {
            Dictionary<string, object> result = new Dictionary<string, object>();
            i++; // {
            SkipWhitespace(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return result; }
            while (i < s.Length)
            {
                SkipWhitespace(s, ref i);
                string key = ParseString(s, ref i);
                SkipWhitespace(s, ref i);
                i++; // :
                object? value = ParseValue(s, ref i);
                result[key] = value ?? null!;
                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') { i++; break; }
                break;
            }
            return result;
        }

        private static List<object> ParseArray(string s, ref int i)
        {
            List<object> result = new List<object>();
            i++; // [
            SkipWhitespace(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return result; }
            while (i < s.Length)
            {
                result.Add(ParseValue(s, ref i) ?? null!);
                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') { i++; break; }
                break;
            }
            return result;
        }

        private static string ParseString(string s, ref int i)
        {
            StringBuilder sb = new StringBuilder();
            i++; // opening quote
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') break;
                if (c == '\\' && i < s.Length)
                {
                    char e = s[i++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 <= s.Length)
                            {
                                string hex = s.Substring(i, 4);
                                i += 4;
                                sb.Append((char)Convert.ToInt32(hex, 16));
                            }
                            break;
                        default: sb.Append(e); break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static double ParseNumber(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '-' || s[i] == '+' || s[i] == '.' || s[i] == 'e' || s[i] == 'E'))
            {
                i++;
            }
            double.TryParse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double value);
            return value;
        }

        private static void SkipWhitespace(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }
    }

    internal static class ReplayMarginCompat
    {
        // The "perfect" margin was split in 3.4.0; prefer the middle bucket when it exists.
        public static HitMargin Perfect => Resolve("XPerfect", Resolve("Perfect", default));

        // 3.4.0 exposes the official x-accuracy weight table; older versions fall back to fixed weights.
        public static IReadOnlyDictionary<HitMargin, double>? OfficialWeights { get; } =
            typeof(HitMargin).Assembly
                .GetType("HitMarginHelper")
                ?.GetField("PlayerHitMarginWeights", BindingFlags.Public | BindingFlags.Static)
                ?.GetValue(null) as IReadOnlyDictionary<HitMargin, double>;

        public static double GetXAccuracy(ReplayFile replay)
        {
            double sum = 0.0;
            int count = 0;
            foreach (ReplayJudgement judgement in replay.judgements)
            {
                double? weight = GetXAccuracyWeight(judgement.margin);
                if (weight == null)
                {
                    continue;
                }
                sum += weight.Value;
                count++;
            }
            return count == 0 ? 0.0 : sum / count;
        }

        private static double? GetXAccuracyWeight(string marginName)
        {
            if (marginName == ReplayConstants.HoldExtraPress)
            {
                return null;
            }
            if (marginName == ReplayConstants.HoldPreMiss)
            {
                marginName = nameof(HitMargin.FailMiss);
            }

            if (OfficialWeights != null)
            {
                HitMargin margin = FromName(marginName);
                return OfficialWeights.TryGetValue(margin, out double weight) ? weight : (double?)null;
            }

            return marginName switch
            {
                "Perfect" or "XPerfect" or "PerfectMinus" or "PerfectPlus" or "Auto" => 1.0,
                "EarlyPerfect" or "LatePerfect" => 0.75,
                "VeryEarly" or "VeryLate" => 0.4,
                "TooEarly" or "TooLate" => 0.2,
                _ => 0.0
            };
        }

        // 3.4.0 split HitMargin.Perfect into PerfectMinus / XPerfect / PerfectPlus and shifted the
        // values after it. Files store names; resolve against the running game with sane fallbacks.
        public static string ToName(HitMargin margin)
        {
            string name = margin.ToString();
            return name == "Perfect" ? "XPerfect" : name;
        }

        public static HitMargin FromName(string name)
        {
            if (Enum.TryParse(name, out HitMargin parsed) && Enum.IsDefined(typeof(HitMargin), parsed))
            {
                return parsed;
            }
            if (name == "XPerfect" || name == "PerfectMinus" || name == "PerfectPlus")
            {
                return Resolve("Perfect", Resolve("XPerfect", default));
            }
            if (name == "Midspin")
            {
                return Resolve("Auto", default);
            }
            if (name == "FailedFloor")
            {
                return Resolve("FailMiss", default);
            }
            return default;
        }

        private static HitMargin Resolve(string name, HitMargin fallback)
        {
            return Enum.TryParse(name, out HitMargin parsed) && Enum.IsDefined(typeof(HitMargin), parsed)
                ? parsed
                : fallback;
        }
    }
}