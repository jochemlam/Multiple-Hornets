using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Game;
using MultipleHornetsMod.UI;
using Steamworks;
using UnityEngine;

namespace MultipleHornetsMod.Net;

/// <summary>
/// Joining through the Steam friend list. The host's game opens a friends-only Steam lobby next to its server, so
/// friends see "Join Game". The connection itself stays the normal one: every datagram is carried over Steam's
/// peer-to-peer networking (no port forwarding or VPN needed). A joining player's client connects to a port on its own
/// PC; the bridge sends what arrives there to the host over Steam, and the host's bridge hands it to the server from a
/// port of its own per player, and back.
/// Ported from the Silksong Co-op fork (SteamP2PTransport: lobbies, invites, "connect_lobby"; MIT, see
/// THIRD-PARTY-NOTICES.md), reduced to a datagram tunnel under LiteNetLib.
/// </summary>
internal static class SteamBridge
{
    private const int P2PChannel = 0;
    private const int MaxDatagram = 1200; // Steam's limit for unreliable packets; LiteNetLib's MTU check stays below it
    private const string LobbyVersionKey = "mh_protocol";
    private const string LobbyNameKey = "mh_host";

    private static readonly byte[] Buffer = new byte[4096];
    private static readonly Dictionary<ulong, Socket> ToServer = new(); // host: one socket per Steam player
    private static readonly List<ulong> Gone = new();

    private static bool _ready, _failed;
    private static Callback<LobbyCreated_t>? _lobbyCreated;
    private static Callback<LobbyEnter_t>? _lobbyEntered;
    private static Callback<GameLobbyJoinRequested_t>? _joinRequested;
    private static Callback<P2PSessionRequest_t>? _sessionRequest;
    private static Callback<LobbyChatUpdate_t>? _lobbyChat;
    private static Callback<GameOverlayActivated_t>? _overlay;

    private static CSteamID _lobby = CSteamID.Nil;
    private static bool _hosting;
    private static ulong _pendingLobby;

    // Joining player
    private static Socket? _proxy;
    private static EndPoint? _clientEndPoint;
    private static CSteamID _host = CSteamID.Nil;

    public static bool IsSteamJoin => _proxy != null;

    public static void Init()
    {
        // Started through a friend's "Join Game" while the game was closed: Steam passes the lobby on the command line.
        try
        {
            var args = Environment.GetCommandLineArgs();
            for (var i = 0; i < args.Length - 1; i++)
            {
                if ((args[i] == "+connect_lobby" || args[i] == "-connect_lobby") && ulong.TryParse(args[i + 1], out var id))
                {
                    _pendingLobby = id;
                    Log.Info($"[Steam] Lobby to join from the command line: {id}");
                }
            }
        }
        catch (Exception e)
        {
            Log.Exception("SteamBridge.Init", e);
        }

        Session.Disconnected += () =>
        {
            if (!_joining) CloseProxy();
        };
        // Joining through the overlay can leave its key held (see Unstuck.ResetInput).
        Session.Connected += () => Game.Players.Unstuck.ResetInput("session started");
    }

    private static bool _joining;

    public static void Update()
    {
        if (!EnsureReady()) return;

        try
        {
            SteamAPI.RunCallbacks();
        }
        catch (Exception e)
        {
            Log.Warn($"[Steam] RunCallbacks failed: {e.Message}");
        }

        if (_pendingLobby != 0 && !Session.IsConnected && !Session.IsConnecting && GameManager.instance)
        {
            var lobby = new CSteamID(_pendingLobby);
            _pendingLobby = 0;
            SteamMatchmaking.JoinLobby(lobby);
        }

        PumpSteam();
        if (_hosting) PumpServerSockets();
        else if (_proxy != null) PumpProxy();
    }

    // ---- Hosting --------------------------------------------------------------------------------------------------

    /// <summary>The host's friends-only lobby is open: the friend list shows "Join Game".</summary>
    public static bool HasLobby => _hosting && _lobby != CSteamID.Nil;

    /// <summary>Steam's own invite window for the lobby (needs the Steam overlay).</summary>
    public static void OpenInviteDialog()
    {
        if (HasLobby) SteamFriends.ActivateGameOverlayInviteDialog(_lobby);
    }

    /// <summary>Called when this game starts hosting: friends can join through Steam from now on.</summary>
    public static void OnHosting()
    {
        if (!EnsureReady()) return;
        CloseProxy();
        _hosting = true;
        SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, Math.Max(2, ModConfig.MaxPlayers));
    }

    /// <summary>Called when the session ends (host or not).</summary>
    public static void OnLeave()
    {
        if (!_ready) return;
        if (_hosting)
        {
            foreach (var socket in ToServer.Values) socket.Close();
            ToServer.Clear();
            _hosting = false;
        }

        if (_lobby != CSteamID.Nil && !_joining)
        {
            SteamMatchmaking.LeaveLobby(_lobby);
            _lobby = CSteamID.Nil;
        }
    }

    private static void OnLobbyCreated(LobbyCreated_t result)
    {
        if (!_hosting) return;
        if (result.m_eResult != EResult.k_EResultOK)
        {
            Log.Warn($"[Steam] Could not create a lobby: {result.m_eResult}");
            ChatLog.AddSystem("Steam: no lobby, friends cannot join through Steam this time.");
            return;
        }

        _lobby = new CSteamID(result.m_ulSteamIDLobby);
        SteamMatchmaking.SetLobbyData(_lobby, LobbyVersionKey, Protocol.Version.ToString());
        SteamMatchmaking.SetLobbyData(_lobby, LobbyNameKey, SteamFriends.GetPersonaName());
        SteamMatchmaking.SetLobbyJoinable(_lobby, true);
        Log.Info($"[Steam] Lobby {_lobby.m_SteamID} open for friends");
        ChatLog.AddSystem("Steam: friends can join through the Steam friend list (Join Game).");
    }

    private static void OnSessionRequest(P2PSessionRequest_t request)
    {
        var remote = request.m_steamIDRemote;
        if (InLobby(remote) || (!_hosting && remote == _host))
        {
            SteamNetworking.AcceptP2PSessionWithUser(remote);
            return;
        }

        Log.Warn($"[Steam] Refused a connection from {remote.m_SteamID}: not in our lobby");
        SteamNetworking.CloseP2PSessionWithUser(remote);
    }

    private static void OnLobbyChat(LobbyChatUpdate_t update)
    {
        if (!_hosting || update.m_ulSteamIDLobby != _lobby.m_SteamID) return;
        const uint left = (uint)(EChatMemberStateChange.k_EChatMemberStateChangeLeft | EChatMemberStateChange.k_EChatMemberStateChangeDisconnected |
                                  EChatMemberStateChange.k_EChatMemberStateChangeKicked | EChatMemberStateChange.k_EChatMemberStateChangeBanned);
        if ((update.m_rgfChatMemberStateChange & left) == 0) return;
        var who = update.m_ulSteamIDUserChanged;
        if (ToServer.TryGetValue(who, out var socket))
        {
            socket.Close();
            ToServer.Remove(who);
        }

        SteamNetworking.CloseP2PSessionWithUser(new CSteamID(who));
    }

    private static void PumpServerSockets()
    {
        foreach (var pair in ToServer)
        {
            var socket = pair.Value;
            try
            {
                while (socket.Available > 0)
                {
                    var n = socket.Receive(Buffer);
                    if (n > 0 && n <= MaxDatagram) SteamNetworking.SendP2PPacket(new CSteamID(pair.Key), Buffer, (uint)n, EP2PSend.k_EP2PSendUnreliable, P2PChannel);
                }
            }
            catch (SocketException e)
            {
                Log.Warn($"[Steam] Bridge to the server for {pair.Key} closed: {e.SocketErrorCode}");
                Gone.Add(pair.Key);
            }
        }

        foreach (var id in Gone)
        {
            ToServer[id].Close();
            ToServer.Remove(id);
        }

        Gone.Clear();
    }

    private static Socket? SocketToServer(ulong player)
    {
        if (ToServer.TryGetValue(player, out var socket)) return socket;
        var server = Session.Server;
        if (server == null) return null;

        var address = IPAddress.Parse(server.LocalAddress);
        socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp) { Blocking = false };
        socket.Bind(new IPEndPoint(address.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Loopback : IPAddress.Loopback, 0));
        socket.Connect(new IPEndPoint(address, server.Port));
        ToServer[player] = socket;
        Log.Info($"[Steam] Player {player} connects through Steam");
        return socket;
    }

    // ---- Joining ------------------------------------------------------------------------------------------------

    private static void OnJoinRequested(GameLobbyJoinRequested_t request)
    {
        Log.Info($"[Steam] Join requested through the friend list: lobby {request.m_steamIDLobby.m_SteamID}");
        if (_lobby == request.m_steamIDLobby) return;
        SteamMatchmaking.JoinLobby(request.m_steamIDLobby);
    }

    private static void OnLobbyEntered(LobbyEnter_t entered)
    {
        var lobby = new CSteamID(entered.m_ulSteamIDLobby);
        if (_hosting && lobby == _lobby) return; // our own lobby

        if (entered.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
        {
            ChatLog.AddSystem("Steam: could not join the lobby.");
            return;
        }

        var version = SteamMatchmaking.GetLobbyData(lobby, LobbyVersionKey);
        if (version != Protocol.Version.ToString())
        {
            ChatLog.AddSystem($"Steam: the host runs another version of the mod (protocol {version}, ours {Protocol.Version}).");
            SteamMatchmaking.LeaveLobby(lobby);
            return;
        }

        _joining = true;
        try
        {
            Session.Leave();
            OnLeave();
            CloseProxy();
            _lobby = lobby;
            _host = SteamMatchmaking.GetLobbyOwner(lobby);
            _proxy = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { Blocking = false };
            _proxy.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            var port = ((IPEndPoint)_proxy.LocalEndPoint).Port;
            SteamNetworking.AcceptP2PSessionWithUser(_host);
            Log.Info($"[Steam] Joining {SteamMatchmaking.GetLobbyData(lobby, LobbyNameKey)} ({_host.m_SteamID}) through Steam, local port {port}");
            if (!Session.Join(IPAddress.Loopback.ToString(), port, "", out var error))
            {
                ChatLog.AddSystem($"Steam: could not connect ({error}).");
                CloseProxy();
            }
        }
        finally
        {
            _joining = false;
        }
    }

    private static void PumpProxy()
    {
        try
        {
            while (_proxy != null && _proxy.Available > 0)
            {
                EndPoint from = new IPEndPoint(IPAddress.Loopback, 0);
                var n = _proxy.ReceiveFrom(Buffer, ref from);
                _clientEndPoint = from;
                if (n > 0 && n <= MaxDatagram) SteamNetworking.SendP2PPacket(_host, Buffer, (uint)n, EP2PSend.k_EP2PSendUnreliable, P2PChannel);
            }
        }
        catch (SocketException e)
        {
            Log.Warn($"[Steam] Local bridge error: {e.SocketErrorCode}");
        }
    }

    private static void CloseProxy()
    {
        if (_proxy == null) return;
        _proxy.Close();
        _proxy = null;
        _clientEndPoint = null;
        if (_host != CSteamID.Nil) SteamNetworking.CloseP2PSessionWithUser(_host);
        _host = CSteamID.Nil;
        if (_lobby != CSteamID.Nil && !_hosting)
        {
            SteamMatchmaking.LeaveLobby(_lobby);
            _lobby = CSteamID.Nil;
        }
    }

    // ---- Both -----------------------------------------------------------------------------------------------------

    private static void PumpSteam()
    {
        while (SteamNetworking.IsP2PPacketAvailable(out var size, P2PChannel))
        {
            if (size > Buffer.Length)
            {
                SteamNetworking.ReadP2PPacket(new byte[size], size, out _, out _, P2PChannel);
                continue;
            }

            if (!SteamNetworking.ReadP2PPacket(Buffer, size, out var read, out var sender, P2PChannel)) break;
            try
            {
                if (_hosting)
                {
                    if (InLobby(sender)) SocketToServer(sender.m_SteamID)?.Send(Buffer, (int)read, SocketFlags.None);
                }
                else if (_proxy != null && sender == _host && _clientEndPoint != null)
                {
                    _proxy.SendTo(Buffer, (int)read, SocketFlags.None, _clientEndPoint);
                }
            }
            catch (SocketException e)
            {
                Log.Warn($"[Steam] Could not pass on a packet from {sender.m_SteamID}: {e.SocketErrorCode}");
            }
        }
    }

    private static bool InLobby(CSteamID who)
    {
        if (_lobby == CSteamID.Nil) return false;
        var count = SteamMatchmaking.GetNumLobbyMembers(_lobby);
        for (var i = 0; i < count; i++)
            if (SteamMatchmaking.GetLobbyMemberByIndex(_lobby, i) == who) return true;
        return false;
    }

    /// <summary>The game starts Steam itself (a while after the mod loads); everything here waits for it.</summary>
    private static bool EnsureReady()
    {
        if (_ready) return true;
        if (_failed) return false;
        try
        {
            if (!SteamAPI.IsSteamRunning()) return false;
            _ = SteamUser.GetSteamID(); // throws until the game has initialized Steam
        }
        catch
        {
            return false;
        }

        try
        {
            _lobbyCreated = Callback<LobbyCreated_t>.Create(OnLobbyCreated);
            _lobbyEntered = Callback<LobbyEnter_t>.Create(OnLobbyEntered);
            _joinRequested = Callback<GameLobbyJoinRequested_t>.Create(OnJoinRequested);
            _sessionRequest = Callback<P2PSessionRequest_t>.Create(OnSessionRequest);
            _lobbyChat = Callback<LobbyChatUpdate_t>.Create(OnLobbyChat);
            // The overlay (Shift+Tab) takes the release of Tab, the map key: Tab stayed held and the map open for good
            // (real test 2026-12-07, player 2 joined through the overlay). Clear all input when it closes.
            _overlay = Callback<GameOverlayActivated_t>.Create(c => { if (c.m_bActive == 0) Game.Players.Unstuck.ResetInput("Steam overlay closed"); });
            _ready = true;
            Log.Info($"[Steam] Ready as {SteamFriends.GetPersonaName()} ({SteamUser.GetSteamID().m_SteamID})");
            if (Session.IsHost) OnHosting();
        }
        catch (Exception e)
        {
            _failed = true;
            Log.Exception("SteamBridge.EnsureReady", e);
        }

        return _ready;
    }

}
