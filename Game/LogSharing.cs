using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LiteNetLib;
using LiteNetLib.Utils;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Net;
using MultipleHornetsMod.UI;
using UnityEngine;

namespace MultipleHornetsMod.Game;

/// <summary>
/// "Share logs with host": sends the session log of a player who joined to the host when the session starts, at every
/// bench and on exit to menu. What a crash or a lost connection kept back follows the next time the player joins the
/// same host. See <see cref="LogShare"/> for how it travels.
/// </summary>
internal static class LogSharing
{
    private const float AnswerTimeout = 10f;

    private static readonly Queue<string> Waiting = new();
    private static readonly SharedLogList Shared = new(Path.Combine(DataPaths.Root, "shared_logs.txt"));

    private static bool _sharing, _inGame, _onBench, _tellPlayer;
    private static string _current = "";
    private static long _end;
    private static float _sentAt;

    private static string OwnLog => Path.GetFileName(SessionLog.FilePath);

    public static void Init()
    {
        Session.RegisterServerModule(server => LogShare.Register(server, SessionLog.Folder, LogShare.HostId(DataPaths.Root)));
        Session.RegisterHandler(Msg.LogReceived, OnReceived);
        Session.Disconnected += Stop;
    }

    public static void Update()
    {
        var inGame = GameState.InGameplay;
        var onBench = inGame && PlayerData.instance.atBench;
        var toMenu = _inGame && !inGame;
        var toBench = !_onBench && onBench;
        _inGame = inGame;
        _onBench = onBench;

        if (!ModConfig.ShareLogs || !Session.IsConnected || Session.IsHost || SessionLog.FilePath.Length == 0)
        {
            Stop();
            return;
        }

        if (!_sharing) Send("start", true);
        else if (toMenu) Send("exit to menu", false);
        else if (toBench) Send("bench", false);
        if (toMenu) _tellPlayer = true;
    }

    /// <summary>Nothing written from here on is meant for this host. A crash never gets here, so then all of it is.</summary>
    private static void Stop()
    {
        if (!_sharing) return;
        _sharing = _tellPlayer = false;
        _current = "";
        Waiting.Clear();
        Shared.Close(OwnLog, new FileInfo(SessionLog.FilePath).Length);
    }

    private static void Send(string why, bool withOlder)
    {
        Log.Debug($"[Logs] Sharing the log with the host ({why})");
        _sharing = true;
        _end = new FileInfo(SessionLog.FilePath).Length;

        // A copy that still runs goes on to the new end by itself.
        if (_current.Length > 0 && Time.unscaledTime - _sentAt < AnswerTimeout) return;

        Waiting.Clear();
        if (withOlder || _current.Length > 0)
        {
            foreach (var name in Shared.Names.Where(name => name != OwnLog)) Waiting.Enqueue(name);
        }

        Waiting.Enqueue(OwnLog);
        Next();
    }

    private static void Next()
    {
        _current = Waiting.Count > 0 ? Waiting.Dequeue() : "";
        if (_current.Length > 0) SendChunk(0, 0);
    }

    private static void SendChunk(long offset, long end)
    {
        _sentAt = Time.unscaledTime;
        Session.Client?.Send(LogShare.WriteChunk(Path.Combine(SessionLog.Folder, _current), offset, end), Protocol.ChannelLogs,
            DeliveryMethod.ReliableOrdered);
    }

    private static void OnReceived(NetDataReader reader)
    {
        var name = reader.GetSafeString(64);
        var length = reader.GetLong();
        var host = reader.GetSafeString(64);
        if (_current.Length == 0 || name != _current) return;

        var own = name == OwnLog;
        if (own) Shared.Open(name, host);

        // Another host only learned the name of an older log, it gets nothing of it.
        if (!Shared.TryGetEnd(name, host, out var end))
        {
            Next();
            return;
        }

        var path = Path.Combine(SessionLog.Folder, name);
        if (own) end = _end;
        else if (!File.Exists(path)) end = 0;
        else if (end < 0) end = new FileInfo(path).Length;

        if (length >= 0 && length < end && length < LogShare.MaxFileSize)
        {
            SendChunk(length, end);
            return;
        }

        Log.Debug($"[Logs] The host has {length} bytes of {name}");
        if (!own) Shared.Remove(name, host);
        else if (_tellPlayer)
        {
            _tellPlayer = false;
            ChatLog.AddSystem("Your log was sent to the host.");
        }

        Next();
    }
}
