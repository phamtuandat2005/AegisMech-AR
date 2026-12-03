using MechChess.GestureRun;
using UnityEditor;
using UnityEngine;

namespace MechChess.EditorTests
{
    /// Checks the hand-gesture rules and the gold reward with synthetic hands (no webcam needed).
    /// Run from "AegisMech/Audit/Run Gesture Run Tests".
    public static class GestureRunAuditTest
    {
        // MediaPipe 21-point hand: wrist at (cx, cy), palm length 0.12, fingers pointing up.
        static Vector2[] Hand(float cx, float cy, bool fist)
        {
            var p = new Vector2[21];
            p[0] = new Vector2(cx, cy);
            for (int i = 1; i <= 4; i++) p[i] = new Vector2(cx - 0.03f * i, cy + 0.02f * i);
            float[] xs = { -0.04f, -0.013f, 0.013f, 0.04f };
            for (int f = 0; f < 4; f++)
            {
                int mcp = 5 + 4 * f;
                var m = new Vector2(cx + xs[f], cy + 0.12f);
                p[mcp] = m;
                p[mcp + 1] = m + new Vector2(0, fist ? 0.035f : 0.045f);
                p[mcp + 2] = m + new Vector2(0, fist ? 0.005f : 0.075f);
                p[mcp + 3] = m + new Vector2(0, fist ? -0.03f : 0.10f);
            }
            return p;
        }

        [MenuItem("AegisMech/Audit/Run Gesture Run Tests")]
        public static void Run()
        {
            int fails = 0;
            void Check(bool ok, string name)
            {
                if (ok) Debug.Log("[GestureRunAudit] PASS " + name);
                else { Debug.LogError("[GestureRunAudit] FAIL " + name); fails++; }
            }

            var g = new HandGestures();
            float t = 0;
            int jumps = 0, throws = 0;
            void Feed(Vector2[] h) { g.Feed(t += 0.033f, true, h, out bool j, out bool th); if (j) jumps++; if (th) throws++; }

            for (int i = 0; i < 30; i++) Feed(Hand(0.5f, 0.3f, false));
            Check(jumps == 0 && throws == 0 && g.Open, "open hand at rest does nothing");

            for (int i = 0; i < 10; i++) Feed(Hand(0.5f, 0.3f, true));
            Check(throws == 1 && jumps == 0, "open -> fist throws once, no jump");

            throws = 0;
            for (int i = 0; i < 5; i++) Feed(Hand(0.5f, 0.3f, false));
            for (int i = 0; i < 5; i++) Feed(Hand(0.5f, 0.3f, true));
            Check(throws == 1, "re-open then fist throws again");

            g.Reset(); jumps = 0;
            for (int i = 0; i < 5; i++) Feed(Hand(0.5f, 0.3f, false));
            for (int i = 1; i <= 6; i++) Feed(Hand(0.5f, 0.3f + 0.02f * i, false));
            Check(jumps == 1, "fast flick up jumps once");

            g.Reset(); jumps = 0;
            for (int i = 0; i < 15; i++) Feed(Hand(0.5f, 0.3f, false)); // rest > JumpCooldown after the previous jump
            for (int i = 1; i <= 4; i++) Feed(Hand(0.5f, 0.3f + 0.015f * i, false)); // half a palm in ~0.13 s
            Check(jumps == 1, "short quick tug jumps once");

            g.Reset(); jumps = 0;
            for (int i = 0; i < 60; i++) Feed(Hand(0.5f + Mathf.Sin(i * 0.9f) * 0.004f, 0.3f + Mathf.Cos(i * 1.3f) * 0.004f, false));
            Check(jumps == 0, "tracking jitter does not jump");

            g.Reset(); jumps = 0;
            for (int i = 0; i <= 45; i++) Feed(Hand(0.5f, 0.3f + 0.12f * i / 45f, false));
            Check(jumps == 0, "slow drift up does not jump");

            Check(GestureRunGame.PuppetLift(0.2f) == 0f && GestureRunGame.PuppetLift(0.9f) == 1f, "puppet lift clamps (resting hand = ground, high hand = max)");
            Check(Mathf.Abs(GestureRunGame.PuppetLift(0.55f) - 0.5f) < 1e-4f, "puppet lift is linear in between");
            Check(GestureRunGame.ComputeReward(500, 40, 10) == 120, "reward formula");
            Check(GestureRunGame.ComputeReward(100000, 5000, 900) == 999, "reward cap");

            Debug.Log(fails == 0 ? "[GestureRunAudit] ALL PASSED" : $"[GestureRunAudit] {fails} FAILED");
        }
    }
}
