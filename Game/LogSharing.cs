using System;
using System.IO;
using LiteNetLib;
using LiteNetLib.Utils;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Net;
using MultipleHornetsMod.UI;
using UnityEngine;

namespace MultipleHornetsMod.Game;

/// <summary>
/// "Share logs with host": sends the session log of a player who joined to the host at every bench and on exit to
/// menu. See <see cref="LogShare"/> for how it travels.
/// </summary>
internal static class LogSharing
{
    private const float AnswerTimeout = 10f;

    private static bool _inGame, _onBench, _sending, _tellPlayer;
    private static long _end;
    private static float _sentAt;

    public static void Init()
    {
        Session.RegisterServerModule(server => LogShare.Register(server, SessionLog.Folder));
        Session.RegisterHandler(Msg.LogReceived, OnReceived);
        Session.Disconnected += () => _sending = false;
    }

    public static void Update()
    {
        var inGame = GameState.InGameplay;
        var onBench = inGame && PlayerData.instance.atBench;
        var toMenu = _inGame && !inGame;
        var toBench = !_onBench && onBench;
        _inGame = inGame;
        _onBench = onBench;

        if (toMenu || toBench) Send(toMenu);
    }

    private static void Send(bool toMenu)
    {
        if (!ModConfig.ShareLogs || !Session.IsConnected || Session.IsHost || SessionLog.FilePath.Length == 0) return;

        Log.Debug($"[Logs] Sharing the log with the host ({(toMenu ? "exit to menu" : "bench")})");
        _end = new FileInfo(SessionLog.FilePath).Length;
        _tellPlayer = toMenu;

        // A copy that still runs goes on to the new end by itself.
        if (_sending && Time.unscaledTime - _sentAt < AnswerTimeout) return;
        _sending = true;
        SendChunk(0, false);
    }

    private static void SendChunk(long offset, bool withContent)
    {
        _sentAt = Time.unscaledTime;
        Session.Client?.Send(LogShare.WriteChunk(SessionLog.FilePath, offset, withContent), Protocol.ChannelLogs,
            DeliveryMethod.ReliableOrdered);
    }

    private static void OnReceived(NetDataReader reader)
    {
        var name = reader.GetSafeString(64);
        var length = reader.GetLong();
        if (!_sending || name != Path.GetFileName(SessionLog.FilePath)) return;

        if (ModConfig.ShareLogs && length >= 0 && length < _end && length < LogShare.MaxFileSize)
        {
            SendChunk(length, true);
            return;
        }

        _sending = false;
        Log.Debug($"[Logs] The host has {length} bytes of the log");
        if (_tellPlayer && length >= _end) ChatLog.AddSystem("Your log was sent to the host.");
    }
}
