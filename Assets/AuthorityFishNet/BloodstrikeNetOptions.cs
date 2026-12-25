using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikeSession
    {
        internal bool Prediction { get; private set; } = true;
        internal bool AllowRewind { get; private set; } = true;
        internal bool Smooth { get; private set; } = true;
        internal BufferMode Buffer { get; private set; } = BufferMode.Adaptive;
        // Instrumentation must not change the simulated timeline. All Windows clients use this path.
        internal BufferMode ActiveBuffer => Application.platform == RuntimePlatform.WindowsPlayer ? Buffer : BufferMode.Fixed;
        internal bool TrackCorrection => !Application.isBatchMode && Application.platform == RuntimePlatform.WindowsPlayer;
        private float visualPeak, correctionTestAt;
        private bool correctionTestPending;
        private Vector3 testFeet;
        private int testCount;
        private float lastCameraJump;
        private bool testSmooth;
        private readonly Vector2[] trace = new Vector2[128];
        private float traceStart;
        private int traceCount;

        private void SampleVisualTrace()
        {
            if (traceCount == 0 || traceCount >= trace.Length || trace[traceCount - 1].x >= 283f) return;
            float t = Mathf.Clamp01((Time.unscaledTime - traceStart) / .3f);
            trace[traceCount++] = new Vector2(35 + 248*t, 322 - 46 * Mathf.Clamp01(view.VisualError.magnitude / .55f));
            if (t >= 1)
                Debug.Log($"[CA Compare] decay smooth={testSmooth} elapsedMs={(Time.unscaledTime-traceStart)*1000:F1} finalOffset={view.VisualError.magnitude:F4}");
        }

        private void ToggleFeature(int key)
        {
            visible = true;
            page = key == 8 ? 3 : key == 9 ? 4 : 2;
            switch (key)
            {
                case 7:
                    Prediction = !Prediction;
                    view.ClearVisualError();
                    break;
                case 8:
                    Buffer = (BufferMode)(((int)Buffer + 1) % 3);
                    break;
                case 9:
                    AllowRewind = !AllowRewind;
                    break;
                case 10:
                    Smooth = !Smooth;
                    view.ClearVisualError();
                    break;
                case 11:
                    InjectError();
                    break;
            }
            Debug.Log($"[CA Compare] F{key} predict={Prediction} buffer={Buffer} rewind={AllowRewind} smooth={Smooth}");
        }

        private const float ProbeError = .55f;

        private void InjectError()
        {
            if (!Prediction || !demoOwner.IsCombatAlive || correctionTestPending) return;
            var m = demoOwner.Motor;
            Vector3 dir = Vector3.ProjectOnPlane(view.BattleCamera.transform.right, Vector3.up).normalized;
            if (OnStage) dir=Vector3.forward;
            var world = map.GetPhysicsScene();
            testFeet = m.Position;
            for (int side = 1; side >= -1; side -= 2)
            {
                if (world.CapsuleCast(testFeet + Vector3.up * .37f, testFeet + Vector3.up * (m.BodyHeight - .34f),
                    .32f, dir * side, out _, ProbeError, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) continue;
                view.ClearVisualError();
                peak = visualPeak = recovery = 0;
                traceCount = 0;
                Array.Clear(corrections, 0, corrections.Length);
                m.Restore(testFeet + dir * (ProbeError * side), m.VerticalVelocity, m.MovementFlags, m.BodyHeight);
                correctionTestPending = true;
                correctionTestAt = Time.unscaledTime;
                testSmooth = Smooth;
                return;
            }
            Debug.LogWarning("[CA Compare] no free lateral space for correction probe");
        }

        private void ObserveVisualCorrection(Vector3 before, Vector3 after)
        {
            if (view == null) return;
            var shift = before - after;
            if (Prediction && Smooth && demoOwner != null && demoOwner.IsCombatAlive)
                view.AddVisualError(shift);
            else view.ClearVisualError();
            if (!Demo) return;
            visualPeak = Mathf.Max(visualPeak, view.VisualError.magnitude);
            if (!correctionTestPending || shift.magnitude < .25f) return;
            correctionTestPending = false;
            correctionFrom=before;
            correctionTo=after;
            testCount++;
            traceCount = 1;
            traceStart = Time.unscaledTime;
            trace[0] = new Vector2(35, 322 - 46 * Mathf.Clamp01(view.VisualError.magnitude / .55f));
            lastCameraJump = (shift-view.VisualError).magnitude;
            if (testSmooth) onResidual = view.VisualError.magnitude;
            else offResidual = view.VisualError.magnitude;
            Debug.Log($"[CA Compare] correction smooth={testSmooth} logical={shift.magnitude:F3} visualRemaining={view.VisualError.magnitude:F3} instantJump={lastCameraJump:F3} residual={Vector3.Distance(after,testFeet):F3}");
        }
    }
}
