using UnityEngine;

namespace MechChess.GestureRun
{
    /// <summary>
    /// Turns a stream of hand landmarks into game actions. Pure logic (no Unity objects) so it can be
    /// unit tested with synthetic hands.
    ///   Jump  = flick the open hand upwards (palm rises ≥ JumpRise palm-lengths within JumpWindow s).
    ///   Throw = close an open hand into a fist.
    /// Landmarks: MediaPipe 21-point layout, normalised view space with y up.
    /// </summary>
    public class HandGestures
    {
        public const float JumpRise = 0.40f;      // in palm lengths: a short, quick tug is enough (puppet strings)
        public const float JumpWindow = 0.22f;    // seconds; slow drifts never reach the rise inside this window
        public const float JumpCooldown = 0.40f;
        public const float ThrowCooldown = 0.30f;
        const int History = 32;

        public bool Fist { get; private set; }
        public bool Open { get; private set; }
        public float PalmSize { get; private set; }
        public Vector2 PalmCentre { get; private set; }

        readonly float[] _t = new float[History];
        readonly float[] _y = new float[History];
        int _count, _head;
        float _lastJump = -10f, _lastThrow = -10f;
        bool _armedThrow;
        int _fistFrames;

        public void Reset()
        {
            _count = 0; _head = 0; _fistFrames = 0;
            _armedThrow = false; Fist = false; Open = false;
        }

        /// Returns true for the frames on which a jump / throw fires.
        public void Feed(float time, bool visible, Vector2[] lm, out bool jump, out bool throwAxe)
        {
            jump = false; throwAxe = false;
            if (!visible || lm == null || lm.Length < 21) { Reset(); return; }

            PalmCentre = (lm[0] + lm[5] + lm[9] + lm[17]) * 0.25f;
            PalmSize = Mathf.Max(1e-4f, Vector2.Distance(lm[0], lm[9]));

            int curled = 0, extended = 0;
            for (int f = 0; f < 4; f++)
            {
                int mcp = 5 + 4 * f, pip = mcp + 1, tip = mcp + 3;
                float dTip = Vector2.Distance(lm[tip], lm[0]);
                float dPip = Vector2.Distance(lm[pip], lm[0]);
                float dMcp = Vector2.Distance(lm[mcp], lm[0]);
                if (dTip < dPip * 1.05f) curled++;
                else if (dTip > dMcp * 1.45f) extended++;
            }
            bool fistNow = curled >= 3;
            Open = extended >= 3;
            _fistFrames = fistNow ? _fistFrames + 1 : 0;
            Fist = _fistFrames >= 2; // two consecutive frames filters single-frame noise

            if (Open) _armedThrow = true;
            if (Fist && _armedThrow && time - _lastThrow >= ThrowCooldown)
            {
                throwAxe = true;
                _armedThrow = false;
                _lastThrow = time;
            }

            // jump: compare the newest palm height against the lowest point inside the window
            _t[_head] = time; _y[_head] = PalmCentre.y;
            _head = (_head + 1) % History;
            if (_count < History) _count++;
            float minY = float.MaxValue;
            for (int i = 0; i < _count; i++)
            {
                int k = (_head - 1 - i + History) % History;
                if (time - _t[k] > JumpWindow) break;
                if (_y[k] < minY) minY = _y[k];
            }
            float rise = (PalmCentre.y - minY) / PalmSize;
            if (rise >= JumpRise && time - _lastJump >= JumpCooldown)
            {
                jump = true;
                _lastJump = time;
                _count = 0; // the next jump needs a fresh flick
            }
        }
    }
}
