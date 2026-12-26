using System.Collections.Generic;

namespace ADOFAI.EditorTweaks.ChartRendering.Features.ChartRendering
{
    // Update checking is disabled in the Replay fork: the upstream manifest tracks the original
    // AETC releases, which do not apply to this mod. The public surface is kept so callers compile.
    internal static class ChartUpdateChecker
    {
        public const string AuroraUrl = "https://www.adofaitools.top/tools/adofai-mod-manager";

        public static int ChangeCount => 0;

        public static bool IsAvailable => false;

        public static string Latest => string.Empty;

        public static string DownloadUrl => string.Empty;

        public static void StartIfDue()
        {
        }

        public static void ApplyToMainThread()
        {
        }

        public static Dictionary<string, object> BuildState()
        {
            return new Dictionary<string, object>
            {
                ["status"] = "disabled",
                ["latest"] = string.Empty,
                ["current"] = Main.Mod?.Info?.Version ?? "0.0.0",
                ["url"] = string.Empty,
                ["notes"] = string.Empty,
                ["auroraUrl"] = AuroraUrl
            };
        }
    }
}