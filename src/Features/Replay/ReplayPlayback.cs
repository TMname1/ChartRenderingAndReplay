using System;
using System.Collections.Generic;
using System.Linq;
using ADOFAI.EditorTweaks.ChartRendering.Features.ChartRendering;
using UnityEngine;

namespace ADOFAI.EditorTweaks.ChartRendering.Features.Replay
{
    internal static class ReplayTiming
    {
        // SkyHook timestamps are DateTime ticks captured on the audio thread; align them to DSP time.
        public static double TickToDsp(long ticks)
        {
            return (ticks + ((long)(AudioSettings.dspTime * 10000000.0) - DateTime.Now.Ticks)) / 10000000.0;
        }

        public static double DspToSongSeconds(double dsp)
        {
            scrConductor conductor = scrConductor.instance;
            return conductor.song.pitch
                * (dsp - conductor.dspTimeSongPosZero - scrConductor.calibration_i)
                - conductor.adjustedCountdownTicks * conductor.crotchetAtStart
                + conductor.addoffset;
        }

        // Recorded key timestamps use DspToSongSeconds, whose zero point is shifted from the
        // conductor song position that drives the planet's angle (conductor.songposition_minusi)
        // and the render's forced visual clock by this constant. Pure playback compares two
        // DspToSongSeconds values so the shift cancels; the render must add it back when it
        // compares key timestamps against the visual clock, or every press lands late.
        public static double ReplayClockOffset(scrConductor conductor)
        {
            return conductor.addoffset - conductor.adjustedCountdownTicks * conductor.crotchetAtStart;
        }

        // While rendering, AETC forces the conductor clock to video time; scheduling against it
        // makes replay input land on the exact rendered frame. The forced clock is in conductor
        // song-position units, so shift it into the replay timestamp domain first.
        public static double SongSeconds
        {
            get
            {
                scrConductor conductor = scrConductor.instance;
                return ChartRenderVisualClock.TryGetSongPosition(out double forced)
                    ? forced + ReplayClockOffset(conductor)
                    : DspToSongSeconds(conductor.dspTime);
            }
        }
    }

    internal static class ReplayPlayback
    {
        private static readonly System.Reflection.MethodInfo SimulatedUpdateMethod =
            HarmonyLib.AccessTools.Method(typeof(scrPlayer), nameof(scrPlayer.Simulated_PlayerControl_Update));

        public static ReplayFile? Loaded { get; private set; }

        public static string LoadedPath { get; private set; } = string.Empty;

        public static bool IsPlaying { get; private set; }

        // Set by the render bridge so playback can end the render task cleanly when the run ends.
        public static Api.Rendering.ChartRenderTask? RenderTask { get; set; }

        private static Queue<(ReplayKeyEvent key, int floor)>? keyEvents;
        private static Queue<(ReplayKeyEvent key, int floor)>? receiverEvents;
        // Margins and error meters are consumed at different game call sites, so they need
        // separate queues that stay index-aligned with each other.
        private static Queue<(string margin, int floor)>? margins;
        private static Queue<(double? error, int floor)>? errors;

        private static Dictionary<int, bool> keyStates = new Dictionary<int, bool>();
        private static Dictionary<int, bool> receiverStates = new Dictionary<int, bool>();
        private static readonly HashSet<int> keysDown = new HashSet<int>();
        private static readonly HashSet<int> keysUp = new HashSet<int>();
        private static bool anyKeyDown;

        public static bool AllowGameToUpdateInput { get; private set; }

        public static bool NextCheckFailMiss { get; set; }

        public static bool AllowAuto { get; private set; }

        public static string? Load(string path, out string? error)
        {
            error = null;
            try
            {
                ReplayFile? replay = ReplayCodec.Load(path);
                if (replay == null)
                {
                    error = "不是有效的 .replay 文件。";
                    return null;
                }

                if (IsPlaying)
                {
                    EndPlaying();
                }
                ReplayRecorder.EndRecording(ReplayEndReason.Restart);
                Loaded = replay;
                LoadedPath = path;
                Main.Log($"[Replay] Loaded {path}: {replay.keys.Count} keys, {replay.judgements.Count} judgements, start floor {replay.meta.startingFloorId}.");
                return path;
            }
            catch (Exception exception)
            {
                error = exception.GetBaseException().Message;
                Main.Mod?.Logger.Error("[Replay] Load failed: " + exception);
                return null;
            }
        }

        public static void Unload()
        {
            if (IsPlaying)
            {
                EndPlaying();
            }
            Loaded = null;
            LoadedPath = string.Empty;
        }

        public static void StartPlaying(int floorId)
        {
            ReplayFile? replay = Loaded;
            if (replay == null || !Main.Settings.ReplayPlaybackEnabled)
            {
                return;
            }

            IsPlaying = true;
            keyStates = new Dictionary<int, bool>();
            receiverStates = new Dictionary<int, bool>();
            AllowGameToUpdateInput = false;
            NextCheckFailMiss = false;
            AllowAuto = false;
            ReplayInputType.Instance.MarkUpdate();

            // Key timestamps and the conductor/render clocks all use absolute song-position time.
            // Starting from another floor only selects a suffix of the event streams; their timestamps
            // must not be shifted by the floor entry-time difference a second time.
            List<(ReplayKeyEvent key, int floor)> keys = WithAbsoluteFloors(replay.keys, replay.meta.startingFloorId);
            keys.Sort((a, b) => a.key.t.CompareTo(b.key.t));
            keyEvents = new Queue<(ReplayKeyEvent, int)>(keys.Where(item => item.floor >= floorId));

            List<(ReplayKeyEvent key, int floor)> receivers = WithAbsoluteFloors(replay.keys, replay.meta.startingFloorId);
            DeduplicateReleases(receivers);
            receivers.Sort((a, b) => a.key.t.CompareTo(b.key.t));
            receiverEvents = new Queue<(ReplayKeyEvent, int)>(receivers.Where(item => item.floor >= floorId));

            margins = new Queue<(string, int)>();
            errors = new Queue<(double?, int)>();
            int judgementFloor = replay.meta.startingFloorId;
            foreach (ReplayJudgement judgement in replay.judgements)
            {
                judgementFloor += judgement.df;
                if (judgementFloor < floorId)
                {
                    continue;
                }
                margins.Enqueue((judgement.margin, judgementFloor));
                errors.Enqueue((judgement.hasError ? judgement.error : (double?)null, judgementFloor));
            }

            Main.Log($"[Replay] Playback started at floor {floorId}.");
        }

        public static void EndPlaying()
        {
            if (IsPlaying)
            {
                Main.Log("[Replay] Playback ended.");
            }

            IsPlaying = false;
            keyEvents = null;
            receiverEvents = null;
            margins = null;
            errors = null;
            keyStates.Clear();
            receiverStates.Clear();
            keysDown.Clear();
            keysUp.Clear();
            anyKeyDown = false;
            NextCheckFailMiss = false;
            AllowAuto = false;
            AllowGameToUpdateInput = false;

            Api.Rendering.ChartRenderTask? task = RenderTask;
            RenderTask = null;
            if (task != null && task.State == Api.Rendering.ChartRenderTaskState.Rendering)
            {
                task.RequestFinish();
            }
        }

        public static void UpdateKeyStates()
        {
            if (!IsPlaying)
            {
                return;
            }

            double songSeconds = ReplayTiming.SongSeconds;
            UpdateReceiverStates(songSeconds);

            Dictionary<int, bool> lastStates = keyStates;
            keysDown.Clear();
            keysUp.Clear();
            anyKeyDown = false;

            try
            {
                if (ProcessAutoFloorsAndFailMiss())
                {
                    return;
                }

                Queue<(ReplayKeyEvent key, int floor)>? events = keyEvents;
                if (events != null && events.Count == 0)
                {
                    events = keyEvents = null;
                }

                if (events == null)
                {
                    // Out of recorded input: let the game run on its own (auto / fail-miss checks).
                    NextCheckFailMiss = true;
                    AllowGameToUpdateInput = true;
                    AllowAuto = true;
                    ReplayInputType.Instance.MarkUpdate();
                    SimulatedUpdate();
                    AllowGameToUpdateInput = false;
                    return;
                }

                while (events.Count != 0)
                {
                    (ReplayKeyEvent key, int _) = events.Peek();
                    scrController controller = scrController.instance;
                    scrFloor? nextFloor = controller.currFloor.nextfloor;
                    bool autoFloor = nextFloor != null && nextFloor.auto;

                    if (!key.auto && autoFloor)
                    {
                        break;
                    }
                    if (!key.locked && !controller.playerOne.responsive)
                    {
                        break;
                    }
                    if (key.t > songSeconds)
                    {
                        break;
                    }

                    events.Dequeue();
                    Dictionary<int, bool> states = new Dictionary<int, bool>(lastStates) { [key.k] = !key.up };

                    // Publish the new held-key state before simulating the update: the game's
                    // CountValidKeysPressed reads held keys through RDInput (not Input.GetKey), and
                    // it must see the key that is being pressed right now, otherwise the hit is
                    // rejected and the ball never advances.
                    keyStates = states;

                    keysDown.Clear();
                    keysUp.Clear();
                    anyKeyDown = false;
                    foreach (KeyValuePair<int, bool> state in states)
                    {
                        bool previous = lastStates.TryGetValue(state.Key, out bool value) && value;
                        if (state.Value && !previous)
                        {
                            keysDown.Add(state.Key);
                            anyKeyDown = true;
                        }
                        if (!state.Value && previous)
                        {
                            keysUp.Add(state.Key);
                        }
                    }

                    NextCheckFailMiss = false;
                    AllowAuto = false;

                    if (!key.auto && !key.locked)
                    {
                        AllowGameToUpdateInput = true;
                        ReplayInputType.Instance.MarkUpdate();
                        SimulatedUpdate();
                    }

                    keysDown.Clear();
                    keysUp.Clear();
                    anyKeyDown = false;
                    AllowGameToUpdateInput = false;
                    lastStates = states;

                    if (ProcessAutoFloorsAndFailMiss())
                    {
                        return;
                    }
                }
            }
            finally
            {
                keysDown.Clear();
                keysUp.Clear();
                anyKeyDown = false;
                keyStates = lastStates;
            }
        }

        public static void OnHitMargin(ref HitMargin result)
        {
            if (!IsPlaying || margins == null)
            {
                return;
            }
            if (margins.Count == 0)
            {
                margins = null;
                errors = null;
                return;
            }

            (string margin, int floor) = margins.Dequeue();
            int floorId = scrController.instance.currFloor.seqID;
            if (floorId != floor)
            {
                Main.Mod?.Logger.Warning($"[Replay] Judgement floor mismatch: expected {floor}, at {floorId}.");
            }

            result = MapMarginForTracker(margin);

            // Midspin judgements have no error meter display; keep the error queue aligned.
            if (scrController.instance.playerOne.midspinInfiniteMargin && errors != null && errors.Count != 0)
            {
                errors.Dequeue();
            }
        }

        public static void OnGetHitMargin(ref HitMargin result)
        {
            if (!IsPlaying || margins == null || margins.Count == 0)
            {
                return;
            }

            (string margin, int _) = margins.Peek();
            if (margin == ReplayConstants.HoldExtraPress)
            {
                margins.Dequeue();
            }

            result = margin switch
            {
                nameof(HitMargin.FailMiss) => HitMargin.TooLate,
                nameof(HitMargin.FailOverload) => HitMargin.TooEarly,
                nameof(HitMargin.Auto) => ReplayMarginCompat.Perfect,
                ReplayConstants.HoldPreMiss => HitMargin.TooEarly,
                ReplayConstants.HoldExtraPress => HitMargin.TooEarly,
                _ => ReplayMarginCompat.FromName(margin)
            };
        }

        public static void OnErrorMeter(ref double result)
        {
            if (!IsPlaying || errors == null)
            {
                return;
            }
            if (errors.Count == 0)
            {
                errors = null;
                return;
            }

            (double? error, int floor) = errors.Dequeue();
            if (!error.HasValue)
            {
                return;
            }

            int floorId = scrController.instance.currFloor.seqID;
            if (floorId != floor)
            {
                Main.Mod?.Logger.Warning($"[Replay] Error meter floor mismatch: expected {floor}, at {floorId}.");
            }
            result = error.Value;
        }

        // Input.GetKey consumers (key viewers such as JKV) poll outside the simulation window, so
        // they read the persistent receiver timeline instead of the transient simulation states.
        public static bool OnGetKey(KeyCode keyCode, ref bool result)
        {
            if (!IsPlaying)
            {
                return true;
            }
            if (keyCode == KeyCode.Escape)
            {
                return true;
            }
            result = receiverStates.TryGetValue((int)keyCode, out bool down) && down;
            return false;
        }

        public static bool OnGetKeyDown(KeyCode keyCode, ref bool result)
        {
            if (!IsPlaying)
            {
                return true;
            }
            if (keyCode == KeyCode.Escape)
            {
                return true;
            }
            result = keysDown.Contains((int)keyCode);
            return false;
        }

        public static bool OnGetKeyUp(KeyCode keyCode, ref bool result)
        {
            if (!IsPlaying)
            {
                return true;
            }
            if (keyCode == KeyCode.Escape)
            {
                return true;
            }
            result = keysUp.Contains((int)keyCode);
            return false;
        }

        public static bool GetKeyDownUnchecked(KeyCode key) => key != KeyCode.Escape && keysDown.Contains((int)key);

        public static bool GetKeyUpUnchecked(KeyCode key) => key != KeyCode.Escape && keysUp.Contains((int)key);

        public static bool GetKeyUnchecked(KeyCode key) => key != KeyCode.Escape && keyStates.TryGetValue((int)key, out bool down) && down;

        public static bool AnyKeyDown => anyKeyDown;

        public static IEnumerable<KeyCode> GetKeysDown() => keysDown.Select(code => (KeyCode)code);

        public static IEnumerable<KeyCode> GetKeysUp() => keysUp.Select(code => (KeyCode)code);

        public static IEnumerable<KeyCode> GetKeysHeld() => keyStates.Where(pair => pair.Value).Select(pair => (KeyCode)pair.Key);

        private static void SimulatedUpdate()
        {
            SimulatedUpdateMethod.Invoke(scrController.instance.playerOne, new object?[] { null });
        }

        private static List<(ReplayKeyEvent key, int floor)> WithAbsoluteFloors(List<ReplayKeyEvent> keys, int startingFloor)
        {
            List<(ReplayKeyEvent, int)> result = new List<(ReplayKeyEvent, int)>(keys.Count);
            int floor = startingFloor;
            foreach (ReplayKeyEvent key in keys)
            {
                floor += key.df;
                result.Add((key, floor));
            }
            return result;
        }

        // Rapid re-taps can record several releases for one press; receivers only need the last.
        private static void DeduplicateReleases(List<(ReplayKeyEvent key, int floor)> events)
        {
            List<(ReplayKeyEvent, int)> filtered = new List<(ReplayKeyEvent, int)>(events.Count);
            Dictionary<int, bool> down = new Dictionary<int, bool>();
            for (int i = events.Count - 1; i >= 0; i--)
            {
                (ReplayKeyEvent key, int floor) = events[i];
                if (key.up)
                {
                    bool isDown = !down.TryGetValue(key.k, out bool value) || value;
                    if (!isDown)
                    {
                        continue;
                    }
                    down[key.k] = false;
                }
                else
                {
                    down[key.k] = true;
                }
                filtered.Add((key, floor));
            }
            filtered.Reverse();
            events.Clear();
            events.AddRange(filtered);
        }

        private static void UpdateReceiverStates(double songSeconds)
        {
            Queue<(ReplayKeyEvent key, int floor)>? events = receiverEvents;
            if (events == null)
            {
                return;
            }

            while (events.Count != 0)
            {
                (ReplayKeyEvent key, int _) = events.Peek();
                if (key.t > songSeconds)
                {
                    break;
                }
                events.Dequeue();
                receiverStates[key.k] = !key.up;
            }
        }

        private static bool ProcessAutoFloorsAndFailMiss()
        {
            scrController controller = scrController.instance;
            for (scrFloor? next = controller.currFloor.nextfloor; next != null && next.auto; next = controller.currFloor.nextfloor)
            {
                int floorId = controller.currFloor.seqID;
                NextCheckFailMiss = false;
                AllowGameToUpdateInput = true;
                AllowAuto = true;
                ReplayInputType.Instance.MarkUpdate();
                SimulatedUpdate();
                AllowGameToUpdateInput = false;
                if (controller.currFloor.seqID == floorId)
                {
                    break;
                }
            }

            while (margins != null && margins.Count != 0)
            {
                (string margin, int _) = margins.Peek();
                if (margin != nameof(HitMargin.FailMiss))
                {
                    break;
                }

                int countBefore = margins.Count;
                NextCheckFailMiss = true;
                AllowGameToUpdateInput = true;
                AllowAuto = false;
                ReplayInputType.Instance.MarkUpdate();
                SimulatedUpdate();
                NextCheckFailMiss = false;
                AllowGameToUpdateInput = false;

                if (margins == null || margins.Count == countBefore)
                {
                    return true;
                }
            }

            return false;
        }

        private static HitMargin MapMarginForTracker(string margin)
        {
            return margin switch
            {
                ReplayConstants.HoldPreMiss => HitMargin.FailMiss,
                ReplayConstants.HoldExtraPress => HitMargin.TooEarly,
                _ => ReplayMarginCompat.FromName(margin)
            };
        }
    }
}