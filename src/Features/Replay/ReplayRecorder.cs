using System;
using System.IO;
using UnityEngine;

namespace ADOFAI.EditorTweaks.ChartRendering.Features.Replay
{
    internal enum ReplayEndReason
    {
        Restart,
        Death,
        Portal,
        Quit,
        EditorReset
    }

    internal static class ReplayRecorder
    {
        public static ReplayFile? Current { get; private set; }

        private static ReplayFile? lastFinished;
        private static bool failOccurred;
        private static string failReason = string.Empty;
        private static bool endedByPortal;
        private static double? pendingErrorMeter;
        private static int lastFloorForKey;
        private static int lastFloorForJudgement;
        private static int iterationKeyIndex;

        public static bool IsRecording => Current != null;

        public static void StartRecording(int floorId)
        {
            FinishAndAutoSave(ReplayEndReason.Restart);
            if (ReplayPlayback.IsPlaying)
            {
                return;
            }

            scrController controller = scrController.instance;
            scnGame game = scnGame.instance;
            ReplayFile replay = new ReplayFile();
            replay.meta = new ReplayMeta
            {
                startingFloorId = floorId,
                totalFloorCount = game.levelData.isOldLevel ? game.levelData.pathData.Length : game.levelData.angleData.Count,
                artist = game.levelData.artist ?? string.Empty,
                song = game.levelData.song ?? string.Empty,
                author = game.levelData.author ?? string.Empty,
                levelPath = ADOBase.levelPath ?? string.Empty,
                gameVersion = Application.version,
                modVersion = Main.Mod?.Info.Version ?? string.Empty,
                recordedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                noFail = controller.noFail,
                holdBehavior = (int)Persistence.holdBehavior,
                hitMarginLimit = (int)Persistence.hitMarginLimit,
                calibrationMs = scrConductor.calibration_i * 1000.0,
                pitch = scrConductor.instance.song.pitch,
                difficulty = (int)GCS.difficulty
            };

            failOccurred = false;
            failReason = string.Empty;
            endedByPortal = false;
            pendingErrorMeter = null;
            lastFloorForKey = floorId;
            lastFloorForJudgement = floorId;
            iterationKeyIndex = 0;
            Current = replay;
            Main.Log($"[Replay] Recording started at floor {floorId}.");
        }

        public static void EndRecording(ReplayEndReason reason)
        {
            FinishAndAutoSave(reason);
        }

        // Manual save ignores every auto-save condition; works mid-run (snapshot) or on the last
        // finished run that the filters declined to save.
        public static string? ManualSave(out string? error)
        {
            error = null;
            ReplayFile? replay = Current ?? lastFinished;
            if (replay == null || (replay.keys.Count == 0 && replay.judgements.Count == 0))
            {
                error = "没有可保存的录制内容。";
                return null;
            }

            try
            {
                if (Current != null)
                {
                    CaptureRunStats(replay);
                }
                string directory = Main.Settings.ReplaySaveDirectory;
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, ReplayCodec.MakeFileName(replay.meta));
                ReplayCodec.Save(replay, path);
                Main.Log($"[Replay] Manually saved replay to {path}.");
                return path;
            }
            catch (Exception exception)
            {
                error = exception.GetBaseException().Message;
                Main.Mod?.Logger.Error("[Replay] Manual save failed: " + exception);
                return null;
            }
        }

        public static void OnKeyEvent(int virtualKey, bool isKeyUp, double songSeconds)
        {
            ReplayFile? replay = Current;
            if (replay == null)
            {
                return;
            }

            if (!ReplayKeyMap.TryMap(virtualKey, out KeyCode keyCode) || keyCode == KeyCode.Escape)
            {
                return;
            }

            scrController controller = scrController.instance;
            int floorId = controller.currFloor.seqID;
            scrFloor? nextFloor = controller.currFloor.nextfloor;

            replay.keys.Add(new ReplayKeyEvent
            {
                t = songSeconds,
                k = (int)keyCode,
                up = isKeyUp,
                df = floorId - lastFloorForKey,
                auto = nextFloor != null && nextFloor.auto,
                locked = !controller.playerOne.responsive
            });
            lastFloorForKey = floorId;
        }

        public static void OnErrorMeter(double errorMeter)
        {
            if (Current != null)
            {
                pendingErrorMeter = errorMeter;
            }
        }

        public static void OnHitMargin(HitMargin margin, bool inHoldBehavior)
        {
            ReplayFile? replay = Current;
            if (replay == null)
            {
                return;
            }

            scrController controller = scrController.instance;
            if (controller.playerOne.midspinInfiniteMargin)
            {
                pendingErrorMeter = null;
            }

            string marginName = inHoldBehavior && margin == HitMargin.FailMiss
                ? ReplayConstants.HoldPreMiss
                : ReplayMarginCompat.ToName(margin);
            AddJudgement(replay, marginName, pendingErrorMeter);
            pendingErrorMeter = null;
        }

        public static void OnPostHit()
        {
            ReplayFile? replay = Current;
            if (replay == null || pendingErrorMeter == null)
            {
                return;
            }

            AddJudgement(replay, ReplayConstants.HoldExtraPress, pendingErrorMeter);
            pendingErrorMeter = null;
        }

        // Only called while a no-fail run hits something that would have killed the player without
        // no-fail (missed floor, hold fail, fail-bar overload, hitbox, ...). With no-fail off the
        // "skip on fail" auto-save filter must have no effect, so nothing else marks this.
        public static void MarkFailOccurred(string reason)
        {
            if (Current == null)
            {
                return;
            }
            if (!failOccurred)
            {
                failOccurred = true;
                failReason = reason;
                Main.Log($"[Replay] No-fail run recorded a fatal error ({reason}).");
            }
        }

        public static void OnIterationStart(int stacked)
        {
            ReplayFile? replay = Current;
            if (replay == null)
            {
                return;
            }

            int index = replay.keys.Count;
            int remaining = stacked;
            while (index > 0 && remaining > 0)
            {
                index--;
                if (!replay.keys[index].up)
                {
                    remaining--;
                }
            }

            iterationKeyIndex = index;
        }

        public static void OnMarkKeyEvent(bool auto, bool responsive)
        {
            ReplayFile? replay = Current;
            if (replay == null)
            {
                return;
            }

            int index = iterationKeyIndex;
            if (index >= replay.keys.Count)
            {
                return;
            }

            do
            {
                replay.keys[index].auto = auto;
                replay.keys[index].locked = !responsive;
                index++;
            }
            while (index < replay.keys.Count && replay.keys[index].up);

            iterationKeyIndex = index;
        }

        private static void CaptureRunStats(ReplayFile replay)
        {
            int endingFloor = Math.Max(lastFloorForKey, lastFloorForJudgement);
            scrController? controller = scrController.instance;
            if (controller?.currFloor != null)
            {
                endingFloor = Math.Max(endingFloor, controller.currFloor.seqID);
            }
            replay.meta.endingFloorId = endingFloor;
            replay.meta.accuracy = ReplayMarginCompat.GetXAccuracy(replay);
        }

        private static void AddJudgement(ReplayFile replay, string marginName, double? errorMeter)
        {
            int floorId = scrController.instance.currFloor.seqID;
            replay.judgements.Add(new ReplayJudgement
            {
                margin = marginName,
                hasError = errorMeter.HasValue,
                error = errorMeter ?? 0.0,
                df = floorId - lastFloorForJudgement
            });
            lastFloorForJudgement = floorId;
        }

        private static void FinishAndAutoSave(ReplayEndReason reason)
        {
            ReplayFile? replay = Current;
            Current = null;
            if (replay == null)
            {
                return;
            }

            if (replay.keys.Count == 0 && replay.judgements.Count == 0)
            {
                lastFinished = null;
                return;
            }

            endedByPortal = reason == ReplayEndReason.Portal;
            replay.meta.endedByPortal = endedByPortal;
            lastFinished = replay;
            CaptureRunStats(replay);

            Settings settings = Main.Settings;
            bool fullClear = replay.meta.startingFloorId == 0 && endedByPortal;
            // The "strict" filter means the game's difficulty selector (Lenient / Normal / Strict),
            // not the hit-margin limit (None / PerfectsOnly / PurePerfectOnly), and it does not
            // depend on the accuracy of the run.
            bool strict = replay.meta.difficulty == (int)Difficulty.Strict;

            if (settings.ReplaySaveOnlyFullClear && !fullClear)
            {
                Main.Log("[Replay] Auto-save skipped: not a full clear.");
                return;
            }
            if (settings.ReplaySaveOnlyStrict && !strict)
            {
                Main.Log($"[Replay] Auto-save skipped: difficulty {replay.meta.difficulty} is not Strict.");
                return;
            }
            if (settings.ReplaySaveSkipOnFail && failOccurred)
            {
                Main.Log($"[Replay] Auto-save skipped: no-fail run had a would-be-fatal error ({failReason}).");
                return;
            }

            try
            {
                string directory = settings.ReplaySaveDirectory;
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, ReplayCodec.MakeFileName(replay.meta));
                ReplayCodec.Save(replay, path);
                Main.Log($"[Replay] Auto-saved replay to {path}.");
            }
            catch (Exception exception)
            {
                Main.Mod?.Logger.Error("[Replay] Auto-save failed: " + exception);
            }
        }
    }

    internal static class ReplayConstants
    {
        // Pseudo-margins stored in files for hold-tile events that are not real HitMargin values.
        public const string HoldPreMiss = "HoldPreMiss";
        public const string HoldExtraPress = "HoldExtraPress";
    }
}