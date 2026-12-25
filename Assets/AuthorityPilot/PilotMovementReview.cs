using System;
using System.Threading.Tasks;
using UnityEngine;

namespace AuthorityPilot
{
    public sealed partial class PilotGame
    {
        private static readonly Vector3 ReviewSpawn = new Vector3(22.47f, .20f, 9.78f);
        private bool movementReview, lowerStance;
        private bool directLiveInput = true;
        private int inputFrame = -1;
        private Action exitDirectReview;
        internal bool HasMoveAndLookTouches => moveFinger >= 0 && lookFinger >= 0;

        internal void StartDirectMovementReview(UnityEngine.SceneManagement.Scene scene, PilotAvatar motor, float facing, Action onExit,
            bool liveInput = true)
        {
            Destroy(transform.Find("Local tracked player").gameObject);
            avatar = motor;
            yaw = facing;
            pitch = 0f;
            directLiveInput = liveInput;
            exitDirectReview = onExit;
            movementReview = loaded = true;
            ActivateBattleScene(scene);
            PositionCamera();
        }

        internal MoveInput ReadDirectMovementInput()
        {
            if (!directLiveInput) return new MoveInput(0, Vector2.zero, yaw, 0);
            var input = new MoveInput(0, ReadMoveAxis(), yaw, ReadMoveFlags());
            jump = false;
            return input;
        }
#if FUSION_2_1_OR_NEWER
        private Action exitFusionReview;
        private AuthorityFusion.FusionMovementPlayer fusionPlayer;

        internal void BindFusionPlayer(AuthorityFusion.FusionMovementPlayer player)
        {
            Destroy(transform.Find("Local tracked player").gameObject);
            fusionPlayer = player;
            avatar = player.Motor;
            yaw = player.Facing;
            pitch = 0f;
            PositionCamera();
        }

        internal AuthorityFusion.FusionMoveCommand ReadFusionInput() => new()
        {
            Axis = ReadMoveAxis(),
            Yaw = yaw,
            Buttons = ReadMoveFlags()
        };

        internal void StartFusionMovementReview(UnityEngine.SceneManagement.Scene scene, Action onExit)
        {
            exitFusionReview = onExit;
            movementReview = true;
            ActivateBattleScene(scene);
            ResetReviewPosition();
            loaded = true;
        }
#endif

        private async Task StartMovementReview()
        {
            if (working || session != null)
                return;
            working = movementReview = true;
            status = "正在载入场景…";
            try
            {
                var scene = await LoadBattleScene();
                if (this == null || !movementReview)
                    return;
                ActivateBattleScene(scene);
                ResetReviewPosition();
                loaded = true;
                status = "";
            }
            catch (Exception error)
            {
                EndMovementReview(error.Message);
            }
            finally
            {
                working = false;
            }
        }

        private void ResetReviewPosition()
        {
            duck = jump = false;
            elapsed = 0f;
            yaw = 270f;
            pitch = 0f;
            avatar.StartMovementReview(ReviewSpawn, lowerStance);
            PositionCamera();
        }

        // The network pump may run before MonoBehaviour.Update. Whichever runs first owns this
        // frame's look, edges and local feedback, even if the transport catches up several ticks.
        internal void SampleDirectFrame()
        {
            if (!loaded || !movementReview || !directLiveInput || exitDirectReview == null ||
                inputFrame == Time.frameCount) return;
            inputFrame = Time.frameCount;
            GatherLook();
        }

        private void UpdateMovementReview()
        {
            if (exitDirectReview != null)
            {
                SampleDirectFrame();
                return;
            }
            GatherLook();
#if FUSION_2_1_OR_NEWER
            if (fusionPlayer != null)
                return;
#endif
            if (Input.GetKeyDown(KeyCode.Tab))
            {
                lowerStance = !lowerStance;
                ResetReviewPosition();
            }
            if (Input.GetKeyDown(KeyCode.F6))
                ResetReviewPosition();
            Vector2 axis = ReadMoveAxis();
            byte flags = ReadMoveFlags();
            elapsed = Mathf.Min(elapsed + Time.unscaledDeltaTime, PilotAvatar.Step * 3f);
            while (elapsed >= PilotAvatar.Step)
            {
                elapsed -= PilotAvatar.Step;
                avatar.StepInput(new MoveInput(0, axis, yaw, flags));
            }
        }

        private void EndMovementReview(string reason)
        {
            movementReview = false;
            if (exitDirectReview != null)
            {
                Cursor.lockState = CursorLockMode.None;
                exitDirectReview();
                return;
            }
#if FUSION_2_1_OR_NEWER
            if (exitFusionReview != null)
            {
                Cursor.lockState = CursorLockMode.None;
                exitFusionReview();
                return;
            }
#endif
            avatar.StopMovementReview();
            Disconnect(reason);
        }

        private void DrawMovementReview(float w, float h)
        {
            if (!loaded)
            {
                Fill(new Rect(0, 0, w, h), Ink);
                Text(new Rect(0, h / 2f - 22, w, 44), status, bodyText, Paper, TextAnchor.MiddleCenter);
                return;
            }
            Fill(new Rect(18, 18, 273, 65), Glass);
            string title = exitDirectReview != null ? "本机 UDP 权威移动" : "单人手感验收";
            string hint = exitDirectReview != null
                ? "右键锁定视角 / WASD 移动 / Ctrl 下蹲 / 空格跳跃"
                : "右键锁定视角 / Ctrl 下蹲 / Tab 切换体型 / F6 回出生点";
#if FUSION_2_1_OR_NEWER
            if (fusionPlayer != null)
            {
                title = "Fusion 权威移动";
                hint = "右键锁定视角 / WASD 移动 / Ctrl 下蹲 / 空格跳跃";
            }
#endif
            Text(new Rect(28, 23, 253, 24), title, bodyText, Paper);
            Text(new Rect(28, 49, 253, 25), $"碰撞体 {avatar.BodyHeight:0.00} · 视点 {avatar.EyeHeight:0.00}", smallText, Quiet);
            Fill(new Rect(w / 2f - 1, h / 2f - 1, 3, 3), Paper);
            if (Cursor.lockState == CursorLockMode.Locked)
                return;
            if (ActionButton(new Rect(w - 136, 18, 118, 40), "返回大厅")) EndMovementReview("");
            Fill(new Rect(18, h - 65, 575, 47), Glass);
            Text(new Rect(28, h - 62, 548, 42), hint, smallText, Paper);
        }

#if UNITY_EDITOR || DEBUG
        private async Task RunMovementReviewProbe()
        {
            try
            {
                await StartMovementReview();
                if (!loaded || !movementReview ||
                    UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != LegacyAtlasScene ||
                    LightmapSettings.lightmaps.Length != 1)
                    throw new InvalidOperationException("The movement review did not activate its lighting scene");
                string[] args = Environment.GetCommandLineArgs();
                int capture = Array.IndexOf(args, "-pilotReviewCapture");
                if (capture >= 0 && capture + 1 < args.Length)
                    CaptureMovementReview(args[capture + 1]);
                VerifyMovementReviewMotion();
                EndMovementReview("");
                Debug.Log("[Movement review] PASS legacy atlas, movement, both standing heights, crouch height and return");
                Application.Quit(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                Application.Quit(1);
            }
        }

        internal void VerifyMovementReviewMotion()
        {
            CheckReviewHeight(1.70f, 1.5236f);
            var start = avatar.Position;
            for (int tick = 0; tick < 3; tick++)
                avatar.StepInput(new MoveInput(0, Vector2.up, yaw, 2));
            avatar.UpdateReviewEye(.1f);
            CheckReviewHeight(1.14f, 1f);
            if (Vector3.Distance(start, avatar.Position) < .06f)
                throw new InvalidOperationException("Movement review did not move from its spawn");
            lowerStance = true;
            ResetReviewPosition();
            CheckReviewHeight(1.65f, 1.5125f);
        }

        internal void CaptureMovementReview(string path)
        {
            const int width = 1280, height = 720;
            var frame = new RenderTexture(width, height, 24);
            var pixels = new Texture2D(width, height, TextureFormat.RGB24, false);
            var prior = RenderTexture.active;
            try
            {
                view.targetTexture = frame;
                view.Render();
                RenderTexture.active = frame;
                pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                System.IO.File.WriteAllBytes(path, pixels.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = prior;
                view.targetTexture = null;
                Destroy(frame);
                Destroy(pixels);
            }
        }

        private void CheckReviewHeight(float body, float eye)
        {
            if (Mathf.Abs(avatar.BodyHeight - body) > .001f || Mathf.Abs(avatar.EyeHeight - eye) > .001f)
                throw new InvalidOperationException($"Expected body {body} and eye {eye}, got {avatar.BodyHeight} and {avatar.EyeHeight}");
        }
#endif
    }
}
