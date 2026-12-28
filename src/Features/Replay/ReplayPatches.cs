using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ADOFAI;
using HarmonyLib;
using MonsterLove.StateMachine;
using SkyHook;
using UnityEngine;
using EventType = SkyHook.EventType;

namespace ADOFAI.EditorTweaks.ChartRendering.Features.Replay
{
    // All replay Harmony patches live here (nested classes are collected by PatchManager).
    internal static class ReplayPatches
    {
        private static readonly ConcurrentQueue<SkyHookEvent> KeyQueue = new ConcurrentQueue<SkyHookEvent>();

        private static bool inSwitchChosen;
        private static bool inUpdateHoldBehavior;

        private static readonly AccessTools.FieldRef<StateEngine, StateMapping> DestinationState =
            AccessTools.FieldRefAccess<StateEngine, StateMapping>("destinationState");

        private static readonly Func<scrPlayer, bool> NextTileIsHold =
            AccessTools.MethodDelegate<Func<scrPlayer, bool>>(
                AccessTools.DeclaredPropertyGetter(typeof(scrPlayer), "_nextTileIsHold"));

        private static readonly Func<scrPlayer, double> HoldMargin =
            AccessTools.MethodDelegate<Func<scrPlayer, double>>(
                AccessTools.DeclaredPropertyGetter(typeof(scrPlayer), "_holdMargin"));

        private static bool CanRecordOrPlay()
        {
            return !ADOBase.isOfficialLevel && !RDC.auto;
        }

        [HarmonyPatch(typeof(scnGame), nameof(scnGame.Play))]
        internal static class GamePlayPatch
        {
            private static void Prefix(int seqID)
            {
                if (!CanRecordOrPlay())
                {
                    return;
                }
                ReplayPlayback.StartPlaying(seqID);
                if (Main.Settings.ReplayRecordEnabled)
                {
                    ReplayRecorder.StartRecording(seqID);
                }
            }
        }

        // AETC's RestartWithoutAutoPlay render mode restarts through Start_Rewind, which does not
        // call scnGame.Play; attach the replay here as well.
        [HarmonyPatch(typeof(scrController), "Start_Rewind")]
        internal static class StartRewindPatch
        {
            private static void Postfix()
            {
                if (!CanRecordOrPlay() || ReplayPlayback.Loaded == null)
                {
                    return;
                }
                if (ReplayPlayback.IsPlaying)
                {
                    ReplayPlayback.EndPlaying();
                }
                // Start_Rewind fires both during the initial scnGame.Play and on genuine restarts.
                // At this moment currFloor.seqID is still 0 (the player has not been repositioned),
                // so it must not be used as the playback floor. The checkpoint is where the game is
                // actually restarting to.
                Main.Log(
                    $"[Replay] Start_Rewind hook: seqID={scrController.instance.currFloor.seqID}, "
                    + $"checkpointNum={GCS.checkpointNum}");
                ReplayPlayback.StartPlaying(Math.Max(0, GCS.checkpointNum));
            }
        }

        [HarmonyPatch(typeof(scrController), nameof(scrController.FailAction))]
        internal static class FailActionPatch
        {
            private static void Prefix(scrController __instance, bool hitbox = false)
            {
                if (!__instance.gameworld || ADOBase.isOfficialLevel)
                {
                    return;
                }

                if (!hitbox && (
                    RDC.auto
                    || (__instance.currFloor.nextfloor != null && __instance.currFloor.nextfloor.auto && !RDC.useOldAuto)
                    || (!__instance.gameworld && !__instance.currFloor.freeroam)
                    || __instance.noFail
                    || (__instance.currFloor.isSafe && GCS.hitMarginLimit == HitMarginLimit.None)))
                {
                    return;
                }

                ReplayRecorder.EndRecording(ReplayEndReason.Death);
                ReplayPlayback.EndPlaying();
            }
        }

        // In no-fail mode the game swallows every would-be death inside scrPlayer.Die (overload,
        // missed floor, hold fail, hitbox, ...). Mark the run when Die is reached with no-fail on
        // and the same call would actually have killed the player with no-fail off. The "skip on
        // fail" auto-save filter uses this; with no-fail off nothing is marked, so the filter has
        // no effect.
        [HarmonyPatch(typeof(scrPlayer), nameof(scrPlayer.Die))]
        internal static class PlayerDiePatch
        {
            private static void Prefix(scrPlayer __instance, bool overload, bool hitbox)
            {
                if (!ReplayRecorder.IsRecording)
                {
                    return;
                }
                scrController controller = scrController.instance;
                if (controller == null || !controller.noFail)
                {
                    return;
                }

                // scrPlayer.Die checks these before letting the hit kill the player; the same
                // checks keep a no-fail error from counting as fatal.
                if (!hitbox)
                {
                    scrFloor? floor = __instance.currFloor;
                    if (floor != null)
                    {
                        bool nextAuto = floor.nextfloor != null && floor.nextfloor.auto;
                        int lives = scrLivesCounter.instance?.lives ?? 0;
                        if (((__instance.auto || nextAuto) && !RDC.useOldAuto)
                            || (RDC.debug && !overload)
                            || (!controller.gameworld && !floor.freeroam)
                            || (floor.isSafe && GCS.hitMarginLimit == HitMarginLimit.None)
                            || __instance.missCooldownActive
                            || lives > 0)
                        {
                            return;
                        }
                    }
                }

                ReplayRecorder.MarkFailOccurred(hitbox ? "hitbox" : overload ? "overload" : "miss");
            }
        }

        [HarmonyPatch(typeof(scrController), nameof(scrController.QuitToMainMenu))]
        internal static class QuitPatch
        {
            private static void Prefix()
            {
                ReplayPlayback.Unload();
                ReplayRecorder.EndRecording(ReplayEndReason.Quit);
                ReplayPlayback.EndPlaying();
            }
        }

        [HarmonyPatch(typeof(scrController), nameof(scrController.OnLandOnPortal))]
        internal static class PortalPatch
        {
            private static void Prefix()
            {
                ReplayRecorder.EndRecording(ReplayEndReason.Portal);
                ReplayPlayback.EndPlaying();
            }
        }

        [HarmonyPatch(typeof(scnEditor), "ResetScene")]
        internal static class EditorResetPatch
        {
            private static void Prefix()
            {
                ReplayRecorder.EndRecording(ReplayEndReason.EditorReset);
                ReplayPlayback.EndPlaying();
            }
        }

        [HarmonyPatch(typeof(scnEditor), "ClearAllFloorOffsets")]
        internal static class ClearOffsetsPatch
        {
            private static void Prefix()
            {
                ReplayPlayback.Unload();
                ReplayRecorder.EndRecording(ReplayEndReason.EditorReset);
                ReplayPlayback.EndPlaying();
            }
        }

        [HarmonyPatch(typeof(LevelData), nameof(LevelData.LoadLevel))]
        internal static class LoadLevelPatch
        {
            private static void Prefix()
            {
                ReplayPlayback.Unload();
            }
        }

        [HarmonyPatch(typeof(AsyncInputManager), "Setup")]
        internal static class AsyncSetupPatch
        {
            private static void Prefix(List<KeyLabel> ___MouseKeys)
            {
                SkyHookManager.KeyUpdated.AddListener(keyEvent =>
                {
                    try
                    {
                        if (___MouseKeys.Contains(keyEvent.Label))
                        {
                            return;
                        }
                        KeyQueue.Enqueue(keyEvent);
                    }
                    catch (Exception exception)
                    {
                        Main.Mod?.Logger.Error("[Replay] Async key event failed: " + exception);
                    }
                });
            }
        }

        [HarmonyPatch(typeof(scrController), nameof(scrController.UpdateInput))]
        internal static class UpdateInputPatch
        {
            private static void Prefix()
            {
                ReplayFile? recording = ReplayRecorder.Current;
                if (recording == null)
                {
                    return;
                }

                scrController controller = scrController.instance;
                if (!AsyncInputManager.isActive
                    || !Persistence.GetChosenAsynchronousInput()
                    || !Application.isFocused
                    || (controller.currFloor.seqID <= recording.meta.startingFloorId && (
                        controller.state != States.PlayerControl
                        || (States)DestinationState(controller.stateMachine).state != States.PlayerControl
                        || !controller.playerOne.responsive)))
                {
                    while (KeyQueue.TryDequeue(out _))
                    {
                    }
                    return;
                }

                ReplayRecorder.OnIterationStart(controller.playerOne.keyTimes.Count);

                List<SkyHookEvent> sorted = new List<SkyHookEvent>();
                while (KeyQueue.TryDequeue(out SkyHookEvent key))
                {
                    sorted.Add(key);
                }
                sorted.Sort((a, b) => a.GetTimeInTicks().CompareTo(b.GetTimeInTicks()));

                HashSet<ushort>? limiter = RDInput.useKeyLimiter ? Persistence.keyLimiterKeys.asyncKeysCache : null;
                foreach (SkyHookEvent key in sorted)
                {
                    if (limiter != null && limiter.Count > 0 && !limiter.Contains((ushort)key.Key))
                    {
                        continue;
                    }
                    ReplayRecorder.OnKeyEvent(
                        key.Key,
                        key.Type == EventType.KeyReleased,
                        ReplayTiming.DspToSongSeconds(ReplayTiming.TickToDsp(key.GetTimeInTicks())));
                }
            }
        }

        [HarmonyPatch(typeof(scrController), "PlayerControl_Update")]
        internal static class PlayerControlUpdatePatch
        {
            private static void Prefix()
            {
                if (scrController.instance.paused)
                {
                    while (KeyQueue.TryDequeue(out _))
                    {
                    }
                    return;
                }

                if (ReplayPlayback.IsPlaying)
                {
                    ReplayPlayback.UpdateKeyStates();
                }
                else if (!AsyncInputManager.isActive && !Persistence.GetChosenAsynchronousInput())
                {
                    // Sync input mode is not recorded; drop any stale async events.
                    while (KeyQueue.TryDequeue(out _))
                    {
                    }
                }
            }
        }

        [HarmonyPatch(typeof(scrMarginTracker), nameof(scrMarginTracker.AddHit))]
        internal static class MarginTrackerPatch
        {
            private static void Prefix(ref HitMargin hit)
            {
                if (ReplayRecorder.IsRecording)
                {
                    ReplayRecorder.OnHitMargin(hit, inUpdateHoldBehavior);
                }
                if (ReplayPlayback.IsPlaying)
                {
                    ReplayPlayback.OnHitMargin(ref hit);
                }
            }
        }

        [HarmonyPatch(typeof(scrPlanet), nameof(scrPlanet.SwitchChosen))]
        internal static class SwitchChosenPatch
        {
            private static void Prefix(scrPlanet __instance)
            {
                inSwitchChosen = true;
                scrController controller = scrController.instance;
                if (!controller.gameworld || !ReplayRecorder.IsRecording || controller.playerOne.midspinInfiniteMargin)
                {
                    return;
                }

                bool nextFloorAuto = __instance.currfloor.nextfloor != null && __instance.currfloor.nextfloor.auto;
                float angleDiff = (float)(__instance.cachedAngle - __instance.targetExitAngle);
                if (!controller.playerOne.planetarySystem.isCW)
                {
                    angleDiff *= -1f;
                }
                if (RDC.auto || (nextFloorAuto && !RDC.useOldAuto))
                {
                    angleDiff = 0f;
                }
                ReplayRecorder.OnErrorMeter(angleDiff);
            }
        }

        // 3.4.0 replaced scrMisc.GetHitMargin with GetHitMarginInDeg / GetHitMarginInSec.
        [HarmonyPatch]
        internal static class GetHitMarginPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                MethodInfo? legacy = AccessTools.Method(typeof(scrMisc), "GetHitMargin");
                if (legacy != null)
                {
                    return new[] { legacy };
                }

                List<MethodBase> methods = new List<MethodBase>();
                foreach (string name in new[] { "GetHitMarginInDeg", "GetHitMarginInSec" })
                {
                    MethodInfo? method = AccessTools.Method(typeof(scrMisc), name);
                    if (method != null)
                    {
                        methods.Add(method);
                    }
                }
                return methods;
            }

            private static void Postfix(ref HitMargin __result)
            {
                if (!inSwitchChosen)
                {
                    return;
                }
                inSwitchChosen = false;
                if (ReplayPlayback.IsPlaying)
                {
                    ReplayPlayback.OnGetHitMargin(ref __result);
                }
            }
        }

        [HarmonyPatch(typeof(scrHitErrorMeter), nameof(scrHitErrorMeter.AddHit))]
        internal static class HitErrorMeterPatch
        {
            private static void Prefix(ref float angleDiff)
            {
                if (!ReplayPlayback.IsPlaying)
                {
                    return;
                }
                double result = angleDiff;
                ReplayPlayback.OnErrorMeter(ref result);
                angleDiff = (float)result;
            }
        }

        [HarmonyPatch(typeof(Input), nameof(Input.GetKey), typeof(KeyCode))]
        internal static class InputGetKeyPatch
        {
            private static bool Prefix(KeyCode key, ref bool __result)
            {
                return ReplayPlayback.OnGetKey(key, ref __result);
            }
        }

        [HarmonyPatch(typeof(Input), nameof(Input.GetKeyDown), typeof(KeyCode))]
        internal static class InputGetKeyDownPatch
        {
            private static bool Prefix(KeyCode key, ref bool __result)
            {
                return ReplayPlayback.OnGetKeyDown(key, ref __result);
            }
        }

        [HarmonyPatch(typeof(Input), nameof(Input.GetKeyUp), typeof(KeyCode))]
        internal static class InputGetKeyUpPatch
        {
            private static bool Prefix(KeyCode key, ref bool __result)
            {
                return ReplayPlayback.OnGetKeyUp(key, ref __result);
            }
        }

        [HarmonyPatch(typeof(scrPlayer), nameof(scrPlayer.ValidInputWasTriggered))]
        internal static class ValidInputPatch
        {
            private static bool Prefix(ref bool __result)
            {
                if (!ReplayPlayback.IsPlaying)
                {
                    return true;
                }
                scrController controller = scrController.instance;
                __result = !controller.exitingToMainMenu
                    && (ReplayPlayback.AnyKeyDown || RDInput.GetMain(ButtonState.IsDown) > 0)
                    && controller.playerOne.CountValidKeysPressed() > 0;
                return false;
            }
        }

        [HarmonyPatch]
        internal static class SimulatedUpdatePatch
        {
            private static MethodBase TargetMethod()
            {
                return AccessTools.Method(typeof(scrPlayer), nameof(scrPlayer.Simulated_PlayerControl_Update));
            }

            private static bool Prefix()
            {
                return !ReplayPlayback.IsPlaying || ReplayPlayback.AllowGameToUpdateInput;
            }

            private static void Postfix()
            {
                if (ReplayPlayback.IsPlaying)
                {
                    scrPlayer.shouldReplaceCamyToPos = false;
                }
            }
        }

        [HarmonyPatch(typeof(scrController), "ProcessKeyInputs")]
        internal static class ProcessKeyInputsPatch
        {
            private static bool Prefix()
            {
                return !ReplayPlayback.IsPlaying;
            }
        }

        [HarmonyPatch(typeof(scrPlanet), nameof(scrPlanet.AutoShouldHitNow))]
        internal static class AutoShouldHitPatch
        {
            private static bool Prefix(ref bool __result)
            {
                if (!ReplayPlayback.IsPlaying)
                {
                    return true;
                }
                bool allow = ReplayPlayback.AllowAuto;
                if (!allow)
                {
                    __result = false;
                }
                return allow;
            }
        }

        [HarmonyPatch(typeof(scrPlayer), "CheckPostHoldFail")]
        internal static class CheckPostHoldFailPatch
        {
            private static bool Prefix()
            {
                if (!ReplayPlayback.IsPlaying)
                {
                    return true;
                }
                bool allow = ReplayPlayback.NextCheckFailMiss;
                ReplayPlayback.NextCheckFailMiss = false;
                return allow;
            }
        }

        [HarmonyPatch(typeof(scrPlayer), nameof(scrPlayer.Hit))]
        internal static class HitPatch
        {
            private static void Prefix()
            {
                if (ReplayPlayback.IsPlaying && scrController.instance.noFailInfiniteMargin)
                {
                    ReplayPlayback.NextCheckFailMiss = false;
                }
            }

            private static void Postfix()
            {
                ReplayRecorder.OnPostHit();
            }
        }

        [HarmonyPatch(typeof(scrPlayer), "UpdateHoldBehavior")]
        internal static class UpdateHoldBehaviorPatch
        {
            private static void Prefix()
            {
                inUpdateHoldBehavior = true;
            }

            private static Exception? Finalizer(Exception? __exception)
            {
                inUpdateHoldBehavior = false;
                return __exception;
            }
        }

        [HarmonyPatch(typeof(scrPlayer), "UpdateHoldKeys")]
        internal static class UpdateHoldKeysPatch
        {
            private static void Prefix()
            {
                if (!ReplayRecorder.IsRecording)
                {
                    return;
                }

                scrController controller = scrController.instance;
                scrPlayer player = controller.playerOne;
                if (player.keyTimes.Count <= 0
                    || GCS.d_stationary
                    || (!((controller.currFloor.holdLength > -1 && !controller.strictHolds) || NextTileIsHold(player))
                        && controller.currFloor.holdLength != -1
                        && controller.currFloor.holdCompletion >= HoldMargin(player))
                    || (controller.gameworld && controller.currFloor.seqID >= ADOBase.lm.listFloors.Count - 1))
                {
                    return;
                }

                scrFloor? nextFloor = controller.currFloor.nextfloor;
                ReplayRecorder.OnMarkKeyEvent(nextFloor != null && nextFloor.auto, player.responsive);
            }
        }

        [HarmonyPatch(typeof(RDInput), nameof(RDInput.GetState))]
        internal static class RDInputGetStatePatch
        {
            private static void Prefix(out List<RDInputType> __state)
            {
                __state = RDInput.inputs;
                if (ReplayPlayback.IsPlaying)
                {
                    RDInput.inputs = ReplayInputType.SingletonList;
                }
            }

            private static Exception? Finalizer(Exception? __exception, List<RDInputType> __state)
            {
                RDInput.inputs = __state;
                return __exception;
            }
        }

        [HarmonyPatch(typeof(RDInput), nameof(RDInput.GetMain))]
        internal static class RDInputGetMainPatch
        {
            private static void Prefix(out List<RDInputType> __state)
            {
                __state = RDInput.inputs;
                if (ReplayPlayback.IsPlaying)
                {
                    RDInput.inputs = ReplayInputType.SingletonList;
                }
            }

            private static Exception? Finalizer(Exception? __exception, List<RDInputType> __state)
            {
                RDInput.inputs = __state;
                return __exception;
            }
        }

        [HarmonyPatch(typeof(RDInput), nameof(RDInput.GetStateKeys))]
        internal static class RDInputGetStateKeysPatch
        {
            private static void Prefix(out List<RDInputType> __state)
            {
                __state = RDInput.inputs;
                if (ReplayPlayback.IsPlaying)
                {
                    RDInput.inputs = ReplayInputType.SingletonList;
                }
            }

            private static Exception? Finalizer(Exception? __exception, List<RDInputType> __state)
            {
                RDInput.inputs = __state;
                return __exception;
            }
        }
    }
}