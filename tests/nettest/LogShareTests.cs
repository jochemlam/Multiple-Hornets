using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LiteNetLib;
using LiteNetLib.Utils;
using MultipleHornetsMod.Net;

/// <summary>A player's session log arrives complete at the host, only new lines are sent, and nothing else is stored.</summary>
internal static class LogShareTests
{
    public static void Run(Action<bool, string> check, Action<GameServer?, IEnumerable<TestClient>, int> pump)
    {
        const int port = 27041;
        const string name = "session-2026-12-22_20-00-00.log";
        var root = Path.Combine(Path.GetTempPath(), "mh-logshare-" + Guid.NewGuid().ToString("N"));
        var hostFolder = Path.Combine(root, "host");
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, name);
            var random = new Random(1);
            void Grow(int lines) => File.AppendAllLines(path, Enumerable.Range(0, lines).Select(i => $"line {i} {random.Next()}"));
            Grow(20000);

            var server = new GameServer();
            LogShare.Register(server, hostFolder, LogShare.HostId(root));
            server.Start(port, "", 8, out _);
            var client = new TestClient("Wes <..>");
            var pieces = 0;
            var answer = -1L;
            var end = long.MaxValue;
            var host = "";
            void Send(long offset, bool content) =>
                client.Client.Send(LogShare.WriteChunk(path, offset, content ? end : 0), Protocol.ChannelLogs, DeliveryMethod.ReliableOrdered);
            client.Client.Register(Msg.LogReceived, r =>
            {
                r.GetString();
                answer = r.GetLong();
                host = r.GetString();
                if (answer >= Math.Min(end, new FileInfo(path).Length)) return;
                pieces++;
                Send(answer, true);
            });
            client.Connect(port);
            pump(server, new[] { client }, 300);

            Send(0, false);
            pump(server, new[] { client }, 3000);
            var found = Directory.GetFiles(hostFolder, "*", SearchOption.AllDirectories);
            check(found.Length == 1 && Path.GetFileName(found[0]) == name, $"log stored under its own name ({string.Join(", ", found)})");
            var copy = found[0];
            check(File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(path)), $"log of {new FileInfo(path).Length} bytes complete in {pieces} pieces");

            pieces = 0;
            Grow(10);
            Send(0, false);
            pump(server, new[] { client }, 300);
            check(pieces == 1 && File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(path)), $"later only the new lines are sent ({pieces} piece)");

            // A piece at the wrong place (sent twice, or out of step) changes nothing.
            var before = new FileInfo(copy).Length;
            Send(0, true);
            pump(server, new[] { client }, 200);
            check(new FileInfo(copy).Length == before && answer == before, "a piece the host already has is not stored twice");

            foreach (var bad in new[] { "..\\..\\evil.dll", "session-2026-12-22_20-00-00.log\\..\\x.log", "C:\\x.log", "evil.dll" })
            {
                var w = GameClient.Begin(Msg.LogChunk);
                w.Put(bad);
                w.Put(0L);
                w.Put(new byte[] { 1, 2, 3 });
                client.Client.Send(w, Protocol.ChannelLogs, DeliveryMethod.ReliableOrdered);
            }

            pump(server, new[] { client }, 200);
            check(Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length == 3, "other file names are refused");

            // Old copies make room, like the player's own logs.
            for (var i = 0; i < 12; i++) File.WriteAllText(Path.Combine(Path.GetDirectoryName(copy)!, $"session-2026-01-{i + 1:00}_00-00-00.log"), "x");
            var next = Path.Combine(root, "session-2026-12-23_20-00-00.log");
            File.WriteAllText(next, "next");
            path = next;
            Send(0, false);
            pump(server, new[] { client }, 300);
            var kept = Directory.GetFiles(Path.GetDirectoryName(copy)!);
            check(kept.Length == 10 && kept.Any(f => f.EndsWith(name)) && kept.Any(f => f.EndsWith("12-23_20-00-00.log")), $"the last 10 logs are kept ({kept.Length})");

            // Only up to where the log was shared: what was written later stays here.
            path = Path.Combine(root, "session-2026-12-24_20-00-00.log");
            Grow(5000);
            end = 40000;
            Send(0, false);
            pump(server, new[] { client }, 500);
            check(answer == 40000 && new FileInfo(path).Length > 40000, $"nothing past the shared end is sent ({answer})");
            check(host.Length == 32 && host == LogShare.HostId(root), "the host has a lasting id");

            // The list survives a crash: an open entry stays open, a closed one keeps its end, per host.
            var listPath = Path.Combine(root, "list.txt");
            var list = new SharedLogList(listPath);
            list.Open(name, "hostA");
            check(new SharedLogList(listPath).TryGetEnd(name, "hostA", out var open) && open == -1, "a crash leaves the whole log to send");
            list.Close(name, 123);
            list = new SharedLogList(listPath);
            check(list.TryGetEnd(name, "hostA", out var closed) && closed == 123, "after a normal end only that part is left to send");
            check(!list.TryGetEnd(name, "hostB", out _), "another host gets nothing");
            list.Remove(name, "hostA");
            check(!new SharedLogList(listPath).Names.Any(), "a log that arrived is off the list");

            client.Client.Disconnect();
            server.Stop();
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
