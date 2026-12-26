namespace ADOFAI.EditorTweaks.ChartRendering.Features.Replay
{
    internal static class ReplayOptions
    {
        public const string ModePure = "pure";
        public const string ModeRender = "render";

        public static string NormalizeMode(string? mode)
        {
            return mode == ModeRender ? ModeRender : ModePure;
        }
    }
}