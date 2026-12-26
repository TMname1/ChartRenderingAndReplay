using System;
using System.IO;
using System.Linq;
using ADOFAI.EditorTweaks.Api.Rendering;
using ADOFAI.EditorTweaks.ChartRendering.Features.ChartRendering;
using UnityEngine;

namespace ADOFAI.EditorTweaks.ChartRendering.Features.Replay
{
    // WebUI actions. All methods must run on the Unity main thread (WebUiHost dispatches there).
    internal static class ReplayRenderBridge
    {
        public static void TryAutoLoad()
        {
            string path = Main.Settings.ReplayFilePath;
            if (Main.Settings.ReplayPlaybackEnabled && !string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                ReplayPlayback.Load(path, out _);
            }
        }

        public static string? StartPurePlayback()
        {
            if (!Main.Settings.ReplayPlaybackEnabled)
            {
                return "回放功能未开启。";
            }
            ReplayFile? replay = ReplayPlayback.Loaded;
            if (replay == null)
            {
                return "请先加载 .replay 回放文件。";
            }
            if (ChartRenderService.IsActive)
            {
                return "渲染进行中，无法开始回放。";
            }

            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.floors == null || editor.floors.Count <= 1)
            {
                return "编辑器没有加载可播放的关卡。";
            }

            string? rangeError = ResolveStartFloor(editor, replay, out int startFloor);
            if (rangeError != null)
            {
                return rangeError;
            }

            editor.SelectFloor(editor.floors[startFloor], cameraJump: false);
            GCS.checkpointNum = startFloor;
            RDC.auto = false;
            editor.Play();
            RDC.auto = false;
            return null;
        }

        public static string? StartReplayRender()
        {
            if (!Main.Settings.ReplayPlaybackEnabled)
            {
                return "回放功能未开启。";
            }
            ReplayFile? replay = ReplayPlayback.Loaded;
            if (replay == null)
            {
                return "请先加载 .replay 回放文件。";
            }

            scnEditor editor = scnEditor.instance;
            if (editor == null || editor.floors == null || editor.floors.Count <= 1)
            {
                return "编辑器没有加载可播放的关卡。";
            }

            string? rangeError = ResolveStartFloor(editor, replay, out int startFloor);
            if (rangeError != null)
            {
                return rangeError;
            }

            ChartRenderAvailability availability = ChartRenderApi.GetAvailability();
            if (!availability.Available)
            {
                return availability.Message ?? "渲染功能当前不可用。";
            }
            if (ChartRenderApi.CurrentTask != null)
            {
                return "已有渲染任务在进行中。";
            }

            // The replay timeline is anchored to its own start floor, so the render must cover the
            // replay span; the conductor reports absolute song position at any start floor.
            int endFloor = Math.Min(replay.meta.endingFloorId, editor.floors.Count - 1);
            if (endFloor <= startFloor)
            {
                endFloor = startFloor + 1;
            }
            if (endFloor >= editor.floors.Count)
            {
                return "回放范围不足以渲染视频（至少需要两格）。";
            }

            ChartRenderRequest request = ChartRenderApi.CreateRequestFromCurrentSettings();
            request.PlaybackMode = ChartRenderPlaybackMode.RestartWithoutAutoPlay;
            request.ShowBuiltInProgressUi = true;
            request.Range = ChartRenderRangeRequest.Floors(startFloor, endFloor);

            ChartRenderStartResult result = ChartRenderApi.Start(request);
            if (!result.Success || result.Task == null)
            {
                return result.Message ?? "渲染启动失败。";
            }

            ReplayPlayback.RenderTask = result.Task;
            Main.Log("[Replay] Render-with-replay task started.");
            return null;
        }

        // Picks the floor to start from: the selected floor when it lies inside the replay range,
        // otherwise the replay's own starting floor. A selection outside the range is rejected.
        private static string? ResolveStartFloor(scnEditor editor, ReplayFile replay, out int startFloor)
        {
            int replayStart = replay.meta.startingFloorId;
            int replayEnd = Math.Max(replay.meta.endingFloorId, replayStart);
            startFloor = Mathf.Clamp(replayStart, 0, editor.floors.Count - 1);

            if (editor.selectedFloors != null && editor.selectedFloors.Count > 0)
            {
                int selected = editor.selectedFloors[0].seqID;
                if (selected < replayStart || selected > replayEnd)
                {
                    return $"所选方块（第 {selected + 1} 格）不在回放范围内（第 {replayStart + 1}–{replayEnd + 1} 格），无法回放或渲染。";
                }
                startFloor = Mathf.Clamp(selected, 0, editor.floors.Count - 1);
            }
            return null;
        }

        public static string? StartConfiguredAction()
        {
            return Main.Settings.ReplayMode == ReplayOptions.ModeRender
                ? StartReplayRender()
                : StartPurePlayback();
        }
    }
}