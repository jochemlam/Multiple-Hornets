using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using LiteNetLib;
using LiteNetLib.Utils;
using MultipleHornetsMod.Core;

namespace MultipleHornetsMod.Net;

/// <summary>
/// Copies a player's session log to the host, one compressed piece at a time. The host answers every piece with how
/// much of that log it has, and the player sends the next piece from there. So there is never more than one piece on
/// its way, only new lines are sent, and a copy that broke off goes on where it stopped.
/// </summary>
internal static class LogShare
{
    public const int ChunkSize = 128 * 1024;
    public const long MaxFileSize = 64 * 1024 * 1024;

    // The name comes from another PC and becomes a file name here.
    private static readonly Regex FileName = new(@"\Asession-[0-9]{4}(-[0-9]{2}){2}_[0-9]{2}(-[0-9]{2}){2}\.log\z");

    public static bool IsLogName(string name) => FileName.IsMatch(name);

    /// <summary>
    /// Tells this host apart from others, so what a player still has to send never goes to somebody else.
    /// </summary>
    public static string HostId(string folder)
    {
        var path = Path.Combine(folder, "host_id.txt");
        if (File.Exists(path) && Guid.TryParse(File.ReadAllText(path), out var known)) return known.ToString("N");

        var id = Guid.NewGuid().ToString("N");
        File.WriteAllText(path, id);
        return id;
    }

    /// <summary>The log from the offset on, never past the end. An empty piece only asks the host how much it has.</summary>
    public static NetDataWriter WriteChunk(string path, long offset, long end)
    {
        var data = Array.Empty<byte>();
        if (offset < end)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            file.Seek(offset, SeekOrigin.Begin);
            var buffer = new byte[ChunkSize];
            var length = file.Read(buffer, 0, (int)Math.Min(buffer.Length, end - offset));

            using var packed = new MemoryStream();
            using (var gzip = new GZipStream(packed, CompressionLevel.Fastest)) gzip.Write(buffer, 0, length);
            data = packed.ToArray();
        }

        var writer = GameClient.Begin(Msg.LogChunk);
        writer.Put(Path.GetFileName(path));
        writer.Put(offset);
        writer.Put(data);
        return writer;
    }

    /// <summary>Host side: stores the logs in a folder per player.</summary>
    public static void Register(GameServer server, string folder, string hostId) => server.Register(Msg.LogChunk, (player, reader) =>
    {
        var name = reader.GetSafeString(64);
        var offset = reader.GetLong();
        var data = reader.GetRemainingBytes();
        if (!IsLogName(name)) return;

        var length = Store(Path.Combine(folder, FolderName(player.Name)), name, offset, data);
        var writer = GameServer.Begin(Msg.LogReceived);
        writer.Put(name);
        writer.Put(length);
        writer.Put(hostId);
        server.Send(player, writer, Protocol.ChannelLogs, DeliveryMethod.ReliableOrdered);
    });

    private static long Store(string folder, string name, long offset, byte[] data)
    {
        var path = Path.Combine(folder, name);
        var length = File.Exists(path) ? new FileInfo(path).Length : 0;
        if (data.Length == 0 || offset != length || length >= MaxFileSize) return length;

        // Never unpack more than a piece can hold, whatever the sender claims.
        var buffer = new byte[ChunkSize];
        var count = 0;
        using (var gzip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress))
        {
            int read;
            while (count < buffer.Length && (read = gzip.Read(buffer, count, buffer.Length - count)) > 0) count += read;
        }

        if (length == 0)
        {
            Directory.CreateDirectory(folder);
            foreach (var old in new DirectoryInfo(folder).GetFiles("session-*.log")
                         .OrderByDescending(file => file.Name).Skip(SessionLog.KeptSessions - 1))
            {
                old.Delete();
            }

            Log.Info($"[Logs] Receiving {path}");
        }

        using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        file.Write(buffer, 0, count);
        return length + count;
    }

    /// <summary>The prefix also keeps names that Windows reserves (CON, NUL) apart.</summary>
    private static string FolderName(string player)
    {
        var name = new StringBuilder("from-");
        foreach (var c in player) name.Append(char.IsLetterOrDigit(c) || c == '-' ? c : '_');
        return name.ToString();
    }
}
