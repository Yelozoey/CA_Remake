#if UNITY_EDITOR || DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace AuthorityPilot
{
    public sealed partial class PilotGame
    {
        private string probeReadyFile;
        private float probeNextReady;
        private bool probeEnabled;
        private bool probePassed;
        private string playablePath, playableRoom;
        private int playableSlot, playablePhase;
        private bool playablePeerSettled;
        private float playableNext;
        private int sampleSeconds, sentShots, blendedShots, peerShots, renderedFrames;
        private int earlyShots, sentMoves;
        private int udpFramesAtStart, udpQueued, udpExpired, udpRejected, udpTimeout;
        private double sampleStarted = -1, nextSampleShot, lastSnapshot = -1;
        private bool sampleLogged;

        partial void ObserveDevelopmentAmmo(int generation, int slot, int item, int clip, int reserve)
        {
            if (probeEnabled)
                Debug.Log($"[Authority ammo] life={generation} slot={slot} item={item} clip={clip} reserve={reserve}");
        }
        private Vector3 lastRenderedPosition;
        private int renderedRole;
        private readonly List<float> snapshotGaps = new List<float>();
        private readonly List<float> corrections = new List<float>();
        private readonly List<float> renderSteps = new List<float>();
        private readonly List<float> estimatedRtts = new List<float>();
        private readonly List<float> playbackTargets = new List<float>();
        private readonly List<float> playbackOffsets = new List<float>();
        private readonly List<float> shotSendWaits = new List<float>();

        private void Start()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            var activity = UnityEngine.Android.AndroidApplication.currentActivity;
            using var intent = activity?.Call<AndroidJavaObject>("getIntent");
            if (intent == null)
                return;
            int bootstrap = intent.Call<int>("getIntExtra", "authorityPilotPort", 0);
            int room = intent.Call<int>("getIntExtra", "authorityPilotRoom", 0);
            if (bootstrap < 1 || bootstrap > 65535 || room < 1)
                return;
            string requestedHost = intent.Call<string>("getStringExtra", "authorityPilotHost");
            host = "127.0.0.1";
            if (!string.IsNullOrEmpty(requestedHost))
            {
                if (!System.Net.IPAddress.TryParse(requestedHost, out var address) ||
                    address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                    return;
                host = address.ToString();
            }
            port = bootstrap.ToString(System.Globalization.CultureInfo.InvariantCulture);
            accountName = "andpilotguest";
            join = room.ToString(System.Globalization.CultureInfo.InvariantCulture);
            fixedUdpBuffer = intent.Call<bool>("getBooleanExtra", "authorityPilotFixedUdpBuffer", false);
            tickScheduledUdpShots = intent.Call<bool>("getBooleanExtra", "authorityPilotTickShots", false);
            ConfigureSample(intent.Call<int>("getIntExtra", "authorityPilotSampleSeconds", 0));
#else
            var arguments = Environment.GetCommandLineArgs();
            if (Array.IndexOf(arguments, "-pilotMovementReviewProbe") >= 0)
            {
                _ = RunMovementReviewProbe();
                return;
            }
            int first = Array.IndexOf(arguments, "-pilotProbe");
            if (first < 0 || first + 5 >= arguments.Length)
                return;
            host = arguments[first + 1];
            port = arguments[first + 2];
            accountName = arguments[first + 3];
            join = arguments[first + 4] == "0" ? "" : arguments[first + 4];
            probeReadyFile = arguments[first + 5];
            int playable = Array.IndexOf(arguments, "-pilotPlayable");
            if (playable >= 0 && playable + 2 < arguments.Length &&
                int.TryParse(arguments[playable + 2], out playableSlot))
            {
                playablePath = arguments[playable + 1];
                playableRoom = join;
                Directory.CreateDirectory(playablePath);
            }
            fixedUdpBuffer = Array.IndexOf(arguments, "-pilotFixedUdpBuffer") >= 0;
            tickScheduledUdpShots = Array.IndexOf(arguments, "-pilotTickShots") >= 0;
            int sample = Array.IndexOf(arguments, "-pilotSampleSeconds");
            if (sample >= 0 && sample + 1 < arguments.Length &&
                int.TryParse(arguments[sample + 1], out int seconds))
                ConfigureSample(seconds);
#endif
            probeEnabled = true;
            Connect(enterRoom: playablePath == null);
        }

        private void ConfigureSample(int seconds)
        {
            if (seconds <= 0)
                return;
            sampleSeconds = seconds;
            Application.targetFrameRate = 120;
        }

        partial void UpdateDevelopmentProbe()
        {
            if (playablePath != null)
            {
                UpdatePlayableProbe();
                return;
            }
            if (sampleStarted >= 0 && !sampleLogged &&
                Time.realtimeSinceStartupAsDouble - sampleStarted >= sampleSeconds)
            {
                sampleLogged = true;
                int receivedUdp = Math.Max(0, (session?.UdpFrames ?? udpFramesAtStart) - udpFramesAtStart);
                Debug.Log(FormattableString.Invariant(
                    $"[Authority pilot sample] snapshots={corrections.Count} gapP95={Percentile(snapshotGaps, .95f):F1} gapMax={Percentile(snapshotGaps, 1f):F1} correctionP95={Percentile(corrections, .95f):F3} correctionMax={Percentile(corrections, 1f):F3} renderFrames={renderedFrames} movingFrames={renderSteps.Count} stepP95={Percentile(renderSteps, .95f):F3} stepMax={Percentile(renderSteps, 1f):F3} shots={sentShots} blendedShots={blendedShots} peerShots={peerShots} udpFrames={receivedUdp} udpQueued={udpQueued} udpExpired={udpExpired} udpRejected={udpRejected} udpTimeout={udpTimeout} udpRttP95={Percentile(estimatedRtts, .95f):F1} targetBufferP50={Percentile(playbackTargets, .5f):F1} playbackBehindP95={Percentile(playbackOffsets, .95f):F1} touchToSendP50={Percentile(shotSendWaits, .5f):F1} touchToSendP95={Percentile(shotSendWaits, .95f):F1} earlyShots={earlyShots} moves={sentMoves}"));
            }
            if (!probeEnabled || session == null || session.RoomId <= 0 ||
                inRoom || Time.unscaledTime < probeNextReady ||
                (probeReadyFile != null && !File.Exists(probeReadyFile)))
                return;
            probeNextReady = Time.unscaledTime + 1f;
            _ = Observe(session.Ready());
        }

        private void UpdatePlayableProbe()
        {
            if (Time.unscaledTime < playableNext || !signedIn || working)
                return;
            switch (playablePhase)
            {
                case 0:
                    CapturePlayable("lobby");
                    Debug.Log($"[Playable] Lobby role={session.RoleId} loadouts={session.Loadouts.Length}");
                    break;
                case 1:
                    join = playableRoom;
                    _ = RequestRoom(string.IsNullOrEmpty(join));
                    break;
                case 2 when session.RoomId > 0:
                    int group = playableSlot == PilotSession.Secondary ? 1 : 0;
                    SelectLoadout(group);
                    SelectStartingSlot(playableSlot);
                    if (session.StartingWeaponSlot != playableSlot)
                        throw new InvalidOperationException("Test account does not own the selected equipment slot");
                    CapturePlayable("equipment");
                    Debug.Log($"[Playable] Equipment room={session.RoomId} slot={playableSlot} group={group}");
                    break;
                case 3 when File.Exists(probeReadyFile):
                    _ = ReadyForMatch();
                    break;
                case 4 when probePassed && activeWeapon == playableSlot && roundEndsAt > 0f:
                    CapturePlayable("battle");
                    Debug.Log($"[Playable] HUD health={health:0} slot={activeWeapon} transport={(session.UsesBattleUdp ? "udp" : "tcp")} gun={spawnedLoadout.ItemAt(activeWeapon)} scores={policeKills}:{rivalKills}");
                    break;
                case 5 when matchResult?.HasPlayer == true:
                    CapturePlayable("result");
                    Debug.Log($"[Playable] Result winner={matchResult.Winner} side={matchResult.Side} kills={matchResult.Kills} deaths={matchResult.Deaths} score={matchResult.Score}");
                    break;
                case 6 when File.Exists(Path.Combine(playablePath, "return")):
                    _ = ReturnToLobby();
                    break;
                case 7 when session.RoomId <= 0:
                    Debug.Log($"[Playable] Returned role={session.RoleId}");
                    break;
                default:
                    return;
            }
            playablePhase++;
            playableNext = Time.unscaledTime + .65f;
        }

        private void CapturePlayable(string name)
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
                ScreenCapture.CaptureScreenshot(Path.Combine(playablePath, $"{name}.png"));
        }

        partial void DevelopmentProbeTrigger()
        {
            if (playablePath != null && playablePhase == 5 &&
                Time.unscaledTime >= playableNext && Time.unscaledTime >= nextSampleShot)
            {
                pitch = 75f;
                touchFire = true;
                nextSampleShot = Time.unscaledTime + 2f;
            }
            if (!Sampling)
                return;
            double now = Time.realtimeSinceStartupAsDouble;
            if (now >= nextSampleShot)
            {
                pitch = 75f;
                touchFire = true;
                nextSampleShot = now + .65;
            }
        }

        partial void DevelopmentProbeInput(ref Vector2 axis)
        {
            if (probeEnabled && !probePassed)
                axis = new Vector2(0f, 0.6f);
            if (Sampling)
                axis = new Vector2(((int)(Time.realtimeSinceStartupAsDouble - sampleStarted) % 2 == 0) ? .5f : -.5f, 0f);
        }

        partial void ObserveDevelopmentFrame(int ack)
        {
            if (probeEnabled && !probePassed && life != 0 && ack >= 15 && remotes.Count != 0)
            {
                probePassed = true;
                if (sampleSeconds > 0)
                {
                    sampleStarted = Time.realtimeSinceStartupAsDouble;
                    udpFramesAtStart = session.UdpFrames;
                }
                Debug.Log($"[Authority pilot probe] PASS role={session.RoleId} ack={ack} " +
                    $"peerCount={remotes.Count} position={avatar.Position}");
            }
            if (Sampling)
            {
                double now = Time.realtimeSinceStartupAsDouble;
                if (lastSnapshot >= 0)
                    snapshotGaps.Add((float)((now - lastSnapshot) * 1000));
                lastSnapshot = now;
                corrections.Add(lastCorrection);
            }
        }

        private bool Sampling => sampleStarted >= 0 && !sampleLogged;

        partial void ObserveDevelopmentRender()
        {
            if (!Sampling)
                return;
            ++renderedFrames;
            if (playbackRttMs >= 0)
                estimatedRtts.Add((float)playbackRttMs);
            playbackTargets.Add((float)playbackDelayMs);
            playbackOffsets.Add((float)playbackBehindLatestMs);
            foreach (var (role, marker) in remotes)
            {
                Vector3 position = marker.position;
                if (role == renderedRole)
                {
                    float step = Vector3.Distance(lastRenderedPosition, position);
                    if (step > .0005f)
                        renderSteps.Add(step);
                }
                renderedRole = role;
                lastRenderedPosition = position;
                break;
            }
        }

        partial void ObserveDevelopmentMove()
        {
            if (Sampling)
                ++sentMoves;
        }

        partial void ObserveDevelopmentShot(bool blended, bool early, float waitMs)
        {
            if (!Sampling)
                return;
            ++sentShots;
            shotSendWaits.Add(waitMs);
            if (blended)
                ++blendedShots;
            if (early)
                ++earlyShots;
        }

        partial void ObserveDevelopmentSettlement(bool ownShot)
        {
            if (playablePath != null && !ownShot && !playablePeerSettled)
            {
                playablePeerSettled = true;
                Debug.Log("[Playable] Peer shot settled");
            }
            if (Sampling && !ownShot)
                ++peerShots;
        }

        partial void ObserveDevelopmentReceipt(byte result)
        {
            if (!Sampling)
                return;
            switch (result)
            {
                case 0: ++udpQueued; break;
                case PilotDatagrams.ShotExpired: ++udpExpired; break;
                case 2: ++udpRejected; break;
                case PilotDatagrams.LocalShotTimeout: ++udpTimeout; break;
            }
        }

        private static float Percentile(List<float> values, float percentile)
        {
            if (values.Count == 0)
                return 0f;
            values.Sort();
            return values[Mathf.CeilToInt(values.Count * percentile) - 1];
        }
    }
}
#endif
