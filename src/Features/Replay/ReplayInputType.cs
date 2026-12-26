using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ADOFAI.EditorTweaks.ChartRendering.Features.Replay
{
    // Stands in for the game's keyboard input type while a replay plays, so judgments run through
    // the game's own pipeline with recorded key states instead of OS-level key simulation.
    internal sealed class ReplayInputType : RDInputType
    {
        private static readonly KeyCode[] LeftHandKeys =
        {
            KeyCode.Q, KeyCode.W, KeyCode.E, KeyCode.R, KeyCode.T,
            KeyCode.CapsLock, KeyCode.A, KeyCode.S, KeyCode.D, KeyCode.F, KeyCode.G,
            KeyCode.LeftShift, KeyCode.Z, KeyCode.X, KeyCode.C, KeyCode.V, KeyCode.B
        };

        private static readonly KeyCode[] RightHandKeys =
        {
            KeyCode.Y, KeyCode.U, KeyCode.I, KeyCode.O, KeyCode.P,
            KeyCode.LeftBracket, KeyCode.RightBracket,
            KeyCode.H, KeyCode.J, KeyCode.K, KeyCode.L, KeyCode.Semicolon, KeyCode.Quote,
            KeyCode.N, KeyCode.M, KeyCode.Comma, KeyCode.Period, KeyCode.Slash,
            KeyCode.RightShift, KeyCode.Return
        };

        private static readonly KeyCode[] ConfirmKeys = { KeyCode.Space, KeyCode.Return, KeyCode.KeypadEnter };

        private static readonly KeyCode[] AllMainKeys = Enumerable.Range(0, 320)
            .Select(code => (KeyCode)code)
            .Where(code => code != KeyCode.Escape)
            .ToArray();

        // Self-defined cache tokens: MarkUpdate invalidates the per-state counts so the next
        // simulation step recomputes them from the current replay key states.
        private const int StaleToken = 0x524550;
        private const int FreshToken = 0x524551;

        private ReplayInputType()
        {
            schemeIndex = 0;
            isActive = true;
        }

        public static ReplayInputType Instance { get; } = new ReplayInputType();

        public static List<RDInputType> SingletonList { get; } = new List<RDInputType> { Instance };

        public void MarkUpdate()
        {
            dummyCount.lastFrameUpdated = StaleToken;
            pressCount.lastFrameUpdated = StaleToken;
            releaseCount.lastFrameUpdated = StaleToken;
            heldCount.lastFrameUpdated = StaleToken;
            isReleaseCount.lastFrameUpdated = StaleToken;
        }

        public override int Main(ButtonState state)
        {
            var stateCount = GetStateCount(state);
            if (stateCount.lastFrameUpdated == FreshToken)
            {
                return stateCount.keys.Count;
            }
            stateCount.lastFrameUpdated = FreshToken;

            IEnumerable<KeyCode> keys = state switch
            {
                ButtonState.WentDown => ReplayPlayback.GetKeysDown(),
                ButtonState.WentUp => ReplayPlayback.GetKeysUp(),
                ButtonState.IsDown => ReplayPlayback.GetKeysHeld(),
                ButtonState.IsUp => AllMainKeys.Where(key => !ReplayPlayback.GetKeyUnchecked(key)),
                _ => Enumerable.Empty<KeyCode>()
            };

            stateCount.keys = keys.Select(key => new AnyKeyCode(key)).ToList();
            return stateCount.keys.Count;
        }

        public override bool Restart(ButtonState state) => Check(KeyCode.R, state);

        public override bool Cancel(ButtonState state) => Check(KeyCode.Escape, state);

        public override bool Back(ButtonState state) => Check(KeyCode.Escape, state);

        public override bool Quit(ButtonState state) => Check(KeyCode.Q, state);

        public override bool Left(ButtonState state) => Check(KeyCode.LeftArrow, state);

        public override bool Right(ButtonState state) => Check(KeyCode.RightArrow, state);

        public override bool Up(ButtonState state) => Check(KeyCode.UpArrow, state);

        public override bool Down(ButtonState state) => Check(KeyCode.DownArrow, state);

        public override bool LeftAlt(ButtonState state) => Check(KeyCode.LeftShift, state);

        public override bool RightAlt(ButtonState state) => Check(KeyCode.RightShift, state);

        public override bool UpAlt(ButtonState state) => false;

        public override bool DownAlt(ButtonState state) => false;

        public override bool Action1(ButtonState state) => CheckAny(LeftHandKeys, state);

        public override bool Action2(ButtonState state) => CheckAny(RightHandKeys, state);

        public override bool Confirm(ButtonState state) => CheckAny(ConfirmKeys, state);

        public override bool FaceUp(ButtonState state) => Check(KeyCode.S, state);

        public override bool FaceLeft(ButtonState state) => Check(KeyCode.A, state);

        private static bool Check(KeyCode key, ButtonState state)
        {
            return state switch
            {
                ButtonState.WentDown => ReplayPlayback.GetKeyDownUnchecked(key),
                ButtonState.WentUp => ReplayPlayback.GetKeyUpUnchecked(key),
                ButtonState.IsDown => ReplayPlayback.GetKeyUnchecked(key),
                ButtonState.IsUp => !ReplayPlayback.GetKeyUnchecked(key),
                _ => false
            };
        }

        private static bool CheckAny(KeyCode[] keys, ButtonState state)
        {
            return state switch
            {
                ButtonState.WentDown => keys.Any(ReplayPlayback.GetKeyDownUnchecked),
                ButtonState.WentUp => keys.Any(ReplayPlayback.GetKeyUpUnchecked),
                ButtonState.IsDown => keys.Any(ReplayPlayback.GetKeyUnchecked),
                ButtonState.IsUp => keys.Any(key => !ReplayPlayback.GetKeyUnchecked(key)),
                _ => false
            };
        }
    }
}