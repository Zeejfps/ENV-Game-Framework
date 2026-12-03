using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GLFW
{
    /// <summary>
    ///     Represents the state of a gamepad, laid out as GLFW's <c>GLFWgamepadstate</c>: 15 button bytes, then 6 floats.
    ///     It is blittable, so <see cref="Glfw.GetGamepadState" /> fills it in place, with nothing to marshal under Native AOT
    ///     and nothing allocated per call.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct GamePadState
    {
        private ButtonStates states;

        private AxisValues axes;

        /// <summary>
        ///     Gets the state of the specified <paramref name="button" />.
        /// </summary>
        /// <param name="button">The button to retrieve the state of.</param>
        /// <returns>The button state, either <see cref="InputState.Press" /> or <see cref="InputState.Release" />.</returns>
        public readonly InputState GetButtonState(GamePadButton button) { return states[(int) button]; }

        /// <summary>
        ///     Gets the value of the specified <paramref name="axis" />.
        /// </summary>
        /// <param name="axis">The axis to retrieve the value of.</param>
        /// <returns>The axis value, in the range of <c>-1.0</c> and <c>1.0</c> inclusive.</returns>
        public readonly float GetAxis(GamePadAxis axis) { return axes[(int) axis]; }

        [InlineArray(15)]
        private struct ButtonStates
        {
            private InputState _first;
        }

        [InlineArray(6)]
        private struct AxisValues
        {
            private float _first;
        }
    }
}
