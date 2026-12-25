using System;
using System.Collections;
using System.Collections.Generic;
using FishNet.Authenticating;
using FishNet.Broadcast;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Transporting;
using UnityEngine;

namespace AuthorityFishNet
{
    // This checks schema compatibility before scene loading. It does not establish user identity.
    public sealed class BloodstrikeProtocol : Authenticator
    {
        // Increment for incompatible field layout or simulation rule changes.
        internal const ushort Revision = 3;
        internal const ushort TickRate = 30;

        public struct RoomOffer : IBroadcast
        {
            public uint Id;
            public ushort Revision, Rate;
        }

        public struct RoomReply : IBroadcast
        {
            public uint Id;
            public ushort Revision, Rate;
        }

        public override event Action<NetworkConnection, bool> OnAuthenticationResult;
        private readonly Dictionary<NetworkConnection, uint> pending = new(2);
        private uint next;
        private bool compatible;
        internal bool Rejected { get; private set; }
        internal ushort ClientRevision { get; set; } = Revision;

        public override void InitializeOnce(NetworkManager manager)
        {
            base.InitializeOnce(manager);
            manager.ClientManager.RegisterBroadcast<RoomOffer>(ReceiveOffer);
            manager.ClientManager.OnAuthenticated += VerifyServer;
            manager.ClientManager.OnClientConnectionState += ResetClient;
            manager.ServerManager.RegisterBroadcast<RoomReply>(ReceiveReply, false);
            manager.ServerManager.OnRemoteConnectionState += ResetServer;
        }

        private void ResetClient(ClientConnectionStateArgs change)
        {
            if (change.ConnectionState == LocalConnectionState.Starting)
                compatible = Rejected = false;
        }

        private void ResetServer(NetworkConnection connection, RemoteConnectionStateArgs change)
        {
            if (change.ConnectionState == RemoteConnectionState.Stopped)
                pending.Remove(connection);
        }

        public override void OnRemoteConnection(NetworkConnection connection)
        {
            var id = next = Sequence.Next(next);
            pending[connection] = id;
            NetworkManager.ServerManager.Broadcast(connection,
                new RoomOffer { Id = id, Revision = Revision, Rate = TickRate }, false);
            StartCoroutine(Expire(connection, id));
        }

        private IEnumerator Expire(NetworkConnection connection, uint id)
        {
            yield return new WaitForSecondsRealtime(8f);
            if (!pending.TryGetValue(connection, out uint token) || token != id) yield break;
            pending.Remove(connection);
            if (!connection.IsActive || connection.IsAuthenticated) yield break;
            Debug.Log($"[CA Protocol] timeout peer={connection.ClientId}");
            OnAuthenticationResult?.Invoke(connection, false);
        }

        private void ReceiveOffer(RoomOffer offer, Channel channel)
        {
            compatible = offer.Revision == ClientRevision && offer.Rate == TickRate && offer.Id != 0;
            Rejected = !compatible;
            NetworkManager.ClientManager.Broadcast(new RoomReply { Id = offer.Id, Revision = ClientRevision, Rate = TickRate });
            if (Rejected) Debug.Log($"[CA Protocol] incompatible local={ClientRevision} server={offer.Revision}");
        }

        private void VerifyServer()
        {
            if (compatible) return;
            Rejected = true;
            Debug.LogWarning("[CA Protocol] missing compatible room offer");
            NetworkManager.ClientManager.StopConnection();
        }

        private void ReceiveReply(NetworkConnection connection, RoomReply reply, Channel channel)
        {
            if (connection.IsAuthenticated || !pending.TryGetValue(connection, out uint id)) return;
            pending.Remove(connection);
            bool ok = reply.Id == id && reply.Revision == Revision && reply.Rate == TickRate;
            Debug.Log($"[CA Protocol] {(ok ? "accepted" : "rejected")} peer={connection.ClientId} revision={reply.Revision} server={Revision} hz={reply.Rate}");
            OnAuthenticationResult?.Invoke(connection, ok);
        }

        private void OnDestroy()
        {
            if (!Initialized || NetworkManager == null) return;
            var client = NetworkManager.ClientManager;
            if (client != null)
            {
                client.UnregisterBroadcast<RoomOffer>(ReceiveOffer);
                client.OnAuthenticated -= VerifyServer;
                client.OnClientConnectionState -= ResetClient;
            }
            var server = NetworkManager.ServerManager;
            if (server != null)
            {
                server.UnregisterBroadcast<RoomReply>(ReceiveReply);
                server.OnRemoteConnectionState -= ResetServer;
            }
        }
    }
}
