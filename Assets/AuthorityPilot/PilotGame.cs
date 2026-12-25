using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AuthorityPilot
{
    public sealed partial class PilotGame : MonoBehaviour
    {
        private const string BakedScene = "S_bloodstrike_Baked";
        private const string LegacyAtlasScene = "S_bloodstrike_LegacyAtlas";
        private readonly ConcurrentQueue<Action> events = new ConcurrentQueue<Action>();
        private readonly Queue<MoveInput> pending = new Queue<MoveInput>();
        private readonly Dictionary<int, Transform> remotes = new Dictionary<int, Transform>();
        private readonly List<int> removed = new List<int>();
        private readonly HashSet<int> present = new HashSet<int>();
        private PilotSession session;
        private PilotAvatar avatar;
        private Camera view;
        private Task sending = Task.CompletedTask;
        private string host = "127.0.0.1", port = "18080", accountName = "pilot1", password = "pilot", join = "";
        private string status = "";
        private bool working, inRoom, loaded, duck, jump, touchFire;
        private bool tickScheduledUdpShots;
        private ShotInput? queuedUdpShot;
        private int life, sequence, shotSequence;
        private float shotFeedbackUntil;
        private string shotFeedback;
        private float elapsed, yaw, pitch, health, nextShot, respawnAt = -1f, hitUntil, lastCorrection;
        private long latestFrame = -1, displayedFrame = -1;
        private long displayedNextFrame = -1;
        private int displayedBlend;

        private readonly struct ShotInput
        {
            public readonly long Seen, Next;
            public readonly int Blend;
            public readonly float Yaw, Pitch;
            public readonly double RequestedAt;

            public ShotInput(long seen, long next, int blend, float yaw, float pitch)
            {
                Seen = seen;
                Next = next;
                Blend = blend;
                Yaw = yaw;
                Pitch = pitch;
                RequestedAt = Time.realtimeSinceStartupAsDouble;
            }
        }
        private int moveFinger = -1, lookFinger = -1;
        private Vector2 moveOrigin, touchAxis;

        private void Awake()
        {
            Application.runInBackground = true;
            var eye = new GameObject("Pilot camera");
            eye.transform.SetParent(transform, false);
            view = eye.AddComponent<Camera>();
            eye.AddComponent<AudioListener>();
            view.nearClipPlane = .05f;
            view.fieldOfView = 65;
            view.clearFlags = CameraClearFlags.SolidColor;
            view.backgroundColor = new Color(.12f, .16f, .20f);
            var obj = new GameObject("Local tracked player");
            obj.transform.SetParent(transform, false);
            obj.transform.position = new Vector3(0f, -50f, 0f);
            avatar = new PilotAvatar(obj);
        }

        private async void Connect(bool enterRoom = false)
        {
            if (working || session != null)
                return;
            if (!int.TryParse(port, out int bootstrap) || bootstrap < 1 || bootstrap > 65535 ||
                string.IsNullOrWhiteSpace(accountName) || string.IsNullOrWhiteSpace(host))
            {
                status = "请输入服务器地址、有效端口和账号。";
                return;
            }
            working = true;
            status = "正在登录…";
            var owner = new PilotSession();
            session = owner;
            owner.RoomOpened += () => Post(owner, () => _ = LoadMap(owner));
            owner.RoomPacket += (type, body) => Post(owner, () => HandlePacket(type, body));
            owner.ShotReceipt += receipt => Post(owner, () =>
            {
                ObserveDevelopmentReceipt(receipt);
                if (receipt == PilotDatagrams.ShotExpired || receipt == PilotDatagrams.LocalShotTimeout)
                {
                    shotFeedback = receipt == PilotDatagrams.ShotExpired ? "Shot expired" : "Shot unconfirmed";
                    shotFeedbackUntil = Time.unscaledTime + .7f;
                }
            });
            owner.Closed += reason => Post(owner, () =>
            {
                if (matchResult != null)
                    status = "大厅连接已断开。";
                else
                    Disconnect(reason);
            });
            try
            {
                await owner.Login(host.Trim(), bootstrap, accountName.Trim(), password);
                if (session != owner)
                    return;
                signedIn = true;
                SelectLoadout(owner.LoadoutIndex);
                status = "";
            }
            catch (Exception exception)
            {
                if (session == owner)
                    Disconnect(exception.Message);
            }
            finally
            {
                if (session == owner)
                    working = false;
            }
            if (enterRoom && session == owner && signedIn)
                await RequestRoom(string.IsNullOrWhiteSpace(join));
        }

        private async Task RequestRoom(bool create)
        {
            if (working || !signedIn || session.RoomId > 0)
                return;
            int roomId = 0;
            if (!create && (!int.TryParse(join, out roomId) || roomId <= 0))
            {
                status = "请输入有效的房间号。";
                return;
            }
            var owner = session;
            working = true;
            status = "正在进入房间…";
            try
            {
                await owner.EnterLobbyRoom(roomId);
                if (session == owner)
                {
                    hosting = create;
                    status = "";
                }
            }
            catch (Exception exception)
            {
                if (session == owner)
                    status = exception.Message;
            }
            finally
            {
                if (session == owner)
                    working = false;
            }
        }

        private void Post(PilotSession owner, Action action)
        {
            events.Enqueue(() => { if (session == owner) action(); });
        }

        private async Task LoadMap(PilotSession owner)
        {
            inRoom = true;
            status = "正在载入血战回廊…";
            var scene = await LoadBattleScene();
            if (session != owner || this == null)
                return;
            ActivateBattleScene(scene);
            loaded = true;
            status = "等待服务器分配出生点…";
        }

        private static async Task<Scene> LoadBattleScene()
        {
            string name = "S_bloodstrike";
            if (Application.CanStreamedLevelBeLoaded(LegacyAtlasScene)) name = LegacyAtlasScene;
            else if (Application.CanStreamedLevelBeLoaded(BakedScene)) name = BakedScene;
            var scene = SceneManager.GetSceneByName(name);
            if (!scene.isLoaded)
            {
                var op = SceneManager.LoadSceneAsync(name, LoadSceneMode.Additive);
                while (!op.isDone)
                    await Task.Yield();
                scene = SceneManager.GetSceneByName(name);
            }
            return scene;
        }

        private void ActivateBattleScene(Scene scene)
        {
            SceneManager.SetActiveScene(scene);
            windowsVisuals = null;
            foreach (var root in scene.GetRootGameObjects())
            {
                if (root.TryGetComponent<PilotWindowsVisuals>(out var preset)) windowsVisuals = preset;
                var legacy = root.GetComponent<PilotLegacyLightmap>();
                if (legacy != null) legacy.Apply();
                foreach (var camera in root.GetComponentsInChildren<Camera>(true))
                    camera.enabled = false;
                foreach (var listener in root.GetComponentsInChildren<AudioListener>(true))
                    listener.enabled = false;
            }
            SetBattleLighting(windowsVisuals == null && scene.name != BakedScene && scene.name != LegacyAtlasScene);
            if (windowsVisuals != null) windowsVisuals.Apply(view, scene);
        }

        private void Update()
        {
            while (events.TryDequeue(out var action))
            {
                try { action(); }
                catch (Exception exception) { Disconnect(exception.Message); }
            }
            UpdateDevelopmentProbe();
            if (movementReview)
            {
                if (loaded) UpdateMovementReview();
                return;
            }
            if (!inRoom || !loaded || matchEnding || matchResult != null)
                return;
            if (respawnAt >= 0f && Time.unscaledTime >= respawnAt)
            {
                respawnAt = -1f;
                _ = Observe(session.Relive());
            }
            if (life == 0)
                return;
            GatherLook();
            DevelopmentProbeTrigger();
            bool udp = session.UsesBattleUdp;
            if (udp)
            {
                if (!queuedUdpShot.HasValue && CanFire())
                    queuedUdpShot = CaptureShot();
                touchFire = false;
            }
            elapsed = Mathf.Min(elapsed + Time.unscaledDeltaTime, PilotAvatar.Step * 3f);
            if (!sending.IsCompleted)
                return;
            if (udp && !tickScheduledUdpShots && queuedUdpShot.HasValue && pending.Count < 48 &&
                elapsed >= 0f && elapsed < PilotAvatar.Step)
            {
                // Borrow the next movement slot. Normal ticks repay the time spent here.
                elapsed -= PilotAvatar.Step;
                SendMove(udp, early: true);
            }
            while (elapsed >= PilotAvatar.Step && pending.Count < 48)
            {
                elapsed -= PilotAvatar.Step;
                SendMove(udp, early: false);
            }
        }

        private void LateUpdate()
        {
            if (!loaded || matchEnding || matchResult != null)
                return;
            if (movementReview)
            {
                if (!avatar.IsAvailable) return;
                avatar.UpdateReviewEye(Time.unscaledDeltaTime);
                PositionCamera();
                if (directWeaponSelect != null)
                {
                    UpdateViewWeapon();
                    BakeActiveHands();
                }
                return;
            }
            if (session.ViewReadyForShots)
                PresentRemotePlayback();
            if (life == 0)
            {
                UpdateViewWeapon();
                return;
            }
            PositionCamera();
            UpdateViewWeapon();
            BakeActiveHands();
            if (!session.ViewReadyForShots)
                displayedFrame = latestFrame;
            ObserveDevelopmentRender();
        }

        private void PositionCamera() => view.transform.SetPositionAndRotation(
            CameraPosition(), Quaternion.Euler(-pitch, yaw, 0f));

        private bool CanFire() =>
            (touchFire || (Cursor.lockState == CursorLockMode.Locked && Input.GetMouseButton(0))) &&
            activeWeapon > 0 && displayedFrame >= 0 && Time.unscaledTime >= nextShot;

        private ShotInput CaptureShot() => new ShotInput(displayedFrame, displayedNextFrame, displayedBlend, yaw, pitch);

        private void SendMove(bool udp, bool early)
        {
            Vector2 axis = ReadMoveAxis();
            DevelopmentProbeInput(ref axis);
            byte flags = ReadMoveFlags();
            jump = false;
            long seen = -1, seenNext = -1;
            int blend = 0;
            float aimYaw = yaw, aimPitch = pitch;
            ShotInput? shot = queuedUdpShot;
            queuedUdpShot = null;
            if (!shot.HasValue && !udp && CanFire())
                shot = CaptureShot();
            if (shot.HasValue)
            {
                var request = shot.Value;
                seen = request.Seen;
                seenNext = request.Next;
                blend = request.Blend;
                aimYaw = request.Yaw;
                aimPitch = request.Pitch;
                ++shotSequence;
                ObserveDevelopmentShot(blend > 0, early,
                    (float)((Time.realtimeSinceStartupAsDouble - request.RequestedAt) * 1000));
                nextShot = Time.unscaledTime + .16f;
                RecoilViewWeapon();
            }
            touchFire = false;
            var input = new MoveInput(++sequence, axis, aimYaw, flags);
            pending.Enqueue(input);
            avatar.StepInput(input);
            ObserveDevelopmentMove();
            sending = Observe(SendInOrder(sending, session, life, input, aimPitch, seen, shotSequence, seenNext, blend));
        }

        private Vector2 ReadMoveAxis()
        {
            var keyboard = new Vector2((Input.GetKey(KeyCode.D) ? 1 : 0) - (Input.GetKey(KeyCode.A) ? 1 : 0),
                (Input.GetKey(KeyCode.W) ? 1 : 0) - (Input.GetKey(KeyCode.S) ? 1 : 0));
            return Vector2.ClampMagnitude(keyboard + touchAxis, 1f);
        }

        private byte ReadMoveFlags() => (byte)(((jump || Input.GetKey(KeyCode.Space)) ? 1 : 0) |
            ((duck || Input.GetKey(KeyCode.LeftControl)) ? 2 : 0) | (Input.GetKey(KeyCode.LeftShift) ? 4 : 0));

        private async Task SendInOrder(Task previous, PilotSession owner, int generation, MoveInput input,
            float aimPitch, long seen, int shot, long seenNext, int blend)
        {
            await previous;
            if (session == owner && life == generation && !matchEnding && matchResult == null)
                await owner.Move(generation, input.Sequence, input.Axis.x, input.Axis.y,
                    input.Yaw, aimPitch, input.Flags, seen, shot, seenNext, blend);
        }

        private void GatherLook()
        {
            var actions = new FrameActions
            {
                Capture = Input.GetMouseButtonDown(1), Release = Input.GetKeyDown(KeyCode.Escape),
                Pressed = Input.GetMouseButtonDown(0), Held = Input.GetMouseButton(0),
                Primary = Input.GetKeyDown(KeyCode.Alpha1), Secondary = Input.GetKeyDown(KeyCode.Alpha2),
                Reload = Input.GetKeyDown(KeyCode.R)
            };
            if (actions.Release) Cursor.lockState = CursorLockMode.None;
            else if (actions.Capture) Cursor.lockState = CursorLockMode.Locked;
            actions.Locked = Cursor.lockState == CursorLockMode.Locked;
            SampleAutomation(ref actions);
            if (actions.Reload) RequestBattleReload();
            if (actions.Primary) SelectBattleWeapon(PilotSession.Primary);
            if (actions.Secondary) SelectBattleWeapon(PilotSession.Secondary);
            if (Cursor.lockState == CursorLockMode.Locked)
            {
                yaw += Input.GetAxisRaw("Mouse X") * 2.3f;
                pitch += Input.GetAxisRaw("Mouse Y") * 2.3f;
            }
            for (int i = 0, count = Input.touchCount; i < count; i++)
            {
                var touch = Input.GetTouch(i);
                if (HandleOriginalHudTouch(touch))
                    continue;
                if (touch.phase == TouchPhase.Began)
                {
                    if (touch.position.x < Screen.width * .48f && moveFinger < 0)
                    {
                        moveFinger = touch.fingerId;
                        moveOrigin = touch.position;
                    }
                    else if (touch.position.y > Screen.height * .24f && lookFinger < 0)
                        lookFinger = touch.fingerId;
                }
                bool ended = touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled;
                if (touch.fingerId == moveFinger)
                {
                    touchAxis = ended ? Vector2.zero :
                        Vector2.ClampMagnitude((touch.position - moveOrigin) / (Screen.height * .12f), 1f);
                    if (ended) moveFinger = -1;
                }
                else if (touch.fingerId == lookFinger)
                {
                    yaw += touch.deltaPosition.x * .12f;
                    pitch += touch.deltaPosition.y * .12f;
                    if (ended) lookFinger = -1;
                }
            }
            yaw = Mathf.Repeat(yaw, 360f);
            pitch = Mathf.Clamp(pitch, -89f, 89f);
            PollDirectTrigger(actions);
        }

        private void HandlePacket(int type, WireReader body)
        {
            if (HandleMatchPacket(type, body) || matchEnding || matchResult != null)
                return;
            switch (type)
            {
                case PilotSession.MotionFrame: ApplyMotion(body); break;
                case PilotSession.AmmoState: ApplyAmmo(body); break;
                case PilotSession.Spawn:
                    if (body.Int() == session.RoleId)
                    {
                        body.Skip(6);
                        float w = body.Short() / 20000f, x = body.Short() / 20000f;
                        float y = body.Short() / 20000f, z = body.Short() / 20000f;
                        yaw = new Quaternion(x, y, z, w).eulerAngles.y;
                        actorId = body.Int();
                        health = body.Float();
                        body.Skip(12);
                        spawnedLoadout = PilotSession.Loadout.Read(body, body.Count(8));
                        body.Skip(12);
                        maxHealth = body.Float();
                        activeWeapon = 0;
                        displayedAmmo = default;
                        if (spawnedLoadout.ItemAt(session.StartingWeaponSlot) <= 0)
                        {
                            int other = session.StartingWeaponSlot == PilotSession.Primary ? PilotSession.Secondary : PilotSession.Primary;
                            if (spawnedLoadout.ItemAt(other) > 0)
                                _ = Observe(session.SelectWeapon(other));
                        }
                    }
                    break;
                case PilotSession.ReloadStarted:
                    if (body.Int() == session.RoleId && body.Int() == activeWeapon)
                        PlayWeaponAction("Reload");
                    break;
                case PilotSession.ReloadStopped:
                    if (body.Int() == session.RoleId && body.Int() == activeWeapon &&
                        weaponAnimation != null && weaponAnimation.IsPlaying("Reload"))
                        weaponAnimation.Play("Idle");
                    break;
                case PilotSession.Kill:
                    if (body.Int() == session.RoleId)
                    {
                        ResetLife();
                        UpdateViewWeapon();
                        health = 0;
                    }
                    break;
                case PilotSession.WaitRelive:
                    respawnAt = Time.unscaledTime + body.Int();
                    break;
                case PilotSession.Shoot:
                    body.Skip(12);
                    int count = body.Count(36);
                    bool hit = false;
                    for (int index = 0; index < count; index++)
                    {
                        int target = body.Int();
                        float damage = body.Float();
                        body.Skip(28);
                        if (target == session.RoleId)
                            health = Mathf.Max(0f, health - damage);
                        hit |= damage > 0;
                    }
                    bool ownShot = body.Int() == session.RoleId;
                    ObserveDevelopmentSettlement(ownShot);
                    if (ownShot && hit)
                        hitUntil = Time.unscaledTime + .22f;
                    break;
            }
        }

        private void ApplyMotion(WireReader body)
        {
            long stamp = body.Long();
            int ack = body.Int();
            int count = body.Count(41);
            if (stamp <= latestFrame || !loaded)
                return;
            if (body.Remaining != count * 41)
                throw new System.IO.InvalidDataException("Invalid authority snapshot");
            latestFrame = stamp;
            bool local = false;
            var captured = session.ViewReadyForShots ? new RemoteFrame(stamp) : null;
            if (captured == null)
                present.Clear();
            for (int index = 0; index < count; index++)
            {
                int role = body.Int(), generation = body.Int();
                var position = new Vector3(body.Float(), body.Float(), body.Float());
                body.Float(); float velocityY = body.Float(); body.Float();
                float heading = body.Float();
                body.Float();
                byte flags = body.Byte();
                if (role == session.RoleId)
                {
                    local = true;
                    if (generation != life)
                    {
                        ResetLife();
                        life = generation;
                    }
                    sequence = Math.Max(sequence, ack);
                    while (pending.Count > 0 && pending.Peek().Sequence <= ack)
                        pending.Dequeue();
                    Vector3 before = avatar.Position;
                    avatar.Restore(position, velocityY, flags);
                    foreach (var input in pending)
                        avatar.StepInput(input);
                    lastCorrection = Vector3.Distance(before, avatar.Position);
                }
                else
                {
                    float height = (flags & 2) != 0 ? PilotAvatar.CrouchHeight : PilotAvatar.StandHeight;
                    if (captured != null)
                        captured.Poses.Add(role, new RemotePose(generation, position, heading, height));
                    else
                        DrawRemote(role, position, heading, height);
                }
            }
            if (!local && life != 0)
                ResetLife();
            if (captured == null)
                RemoveAbsentRemotes();
            else
                EnqueueRemoteFrame(captured);
            ObserveDevelopmentFrame(ack);
        }

        private void RemoveAbsentRemotes()
        {
            removed.Clear();
            foreach (int role in remotes.Keys)
                if (!present.Contains(role))
                    removed.Add(role);
            foreach (int role in removed)
            {
                Destroy(remotes[role].gameObject);
                remotes.Remove(role);
            }
        }

        private void DrawRemote(int role, Vector3 position, float heading, float height)
        {
            present.Add(role);
            if (!remotes.TryGetValue(role, out Transform marker))
            {
                var capsule = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                capsule.name = $"Remote combatant {role}";
                capsule.transform.SetParent(transform, false);
                var visualCollider = capsule.GetComponent<CapsuleCollider>();
                if (visualCollider != null) visualCollider.enabled = false;
                ApplyPreviewSurface(capsule.GetComponent<Renderer>(), new Color(.43f, .55f, .59f));
                remotes.Add(role, marker = capsule.transform);
            }
            marker.localScale = new Vector3(.7f, height / 2f, .7f);
            marker.SetPositionAndRotation(position + Vector3.up * (height / 2f),
                Quaternion.Euler(0, heading, 0));
        }

        private void ResetLife()
        {
            fireFinger = -1;
            life = sequence = shotSequence = 0;
            pending.Clear();
            elapsed = lastCorrection = 0f;
            displayedFrame = -1;
            displayedNextFrame = -1;
            displayedBlend = 0;
            queuedUdpShot = null;
            shotFeedbackUntil = 0f;
            duck = jump = touchFire = false;
        }

        private async Task Observe(Task task)
        {
            var owner = session;
            try { await task; }
            catch (Exception exception)
            {
                if (session == owner && !matchEnding && matchResult == null)
                    Disconnect(exception.Message);
            }
        }

        private void Disconnect(string reason)
        {
            if (session != null) session.Dispose();
            session = null;
            status = reason;
            working = inRoom = loaded = false;
            respawnAt = -1;
            latestFrame = -1;
            moveFinger = lookFinger = -1;
            touchAxis = Vector2.zero;
            ResetLife();
            ResetPresentation();
            SetBattleLighting(false);
            foreach (var marker in remotes.Values) Destroy(marker.gameObject);
            remotes.Clear();
            ClearRemotePlayback();
            Cursor.lockState = CursorLockMode.None;
        }

        private void OnDestroy()
        {
            ReleaseHandRigs();
            session?.Dispose();
            if (previewMaterial != null) Destroy(previewMaterial);
        }

        partial void UpdateDevelopmentProbe();
        partial void DevelopmentProbeTrigger();
        partial void DevelopmentProbeInput(ref Vector2 axis);
        partial void ObserveDevelopmentFrame(int ack);
        partial void ObserveDevelopmentRender();
        partial void ObserveDevelopmentMove();
        partial void ObserveDevelopmentShot(bool blended, bool early, float waitMs);
        partial void ObserveDevelopmentSettlement(bool ownShot);
        partial void ObserveDevelopmentReceipt(byte result);

    }
}
