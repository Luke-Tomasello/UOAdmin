/***************************************************************************
 *
 *   UOAdmin                 : November 10, 2026
 *   copyright               : (C) 2026 Tomasello Software LLC.
 *   email                   : luke@tomasello.com
 *
 ***************************************************************************/

/***************************************************************************
 *
 *   This program is free software; you can redistribute it and/or modify
 *   it under the terms of the GNU General Public License as published by
 *   the Free Software Foundation; either version 2 of the License, or
 *   (at your option) any later version.
 *
 ***************************************************************************/

/* UOAdmin\Net\StatusPing.cs
 * ChangeLog:
 *  11/26/2026, Adam (MCP readiness)
 *      Honor caller cancellation while preserving the existing per-probe timeout.
 *  11/17/2026, Adam
 *      First version. Is a shard ready for a login? A shard opens its port as soon as its world is loaded, before
 *      its main loop runs, so a listening port isn't an answer (UOAdmin logged in too early after a restart, was
 *      dropped, and fell back to the next login). The status ping is: the shards answer the UOGateway status
 *      request (0xF1 0x00 0x04 0xFF, RemoteAdmin, no login) from the main loop, with one line
 *      ('R' "unUO" ", Name=..., Age=..., Clients=..., Items=..., Chars=..., Mem=...K"), then close. An answer
 *      means the shard is processing packets.
 */

using System.Net.Sockets;
using System.Text;

namespace UOAdmin.Net
{
    public enum PingResult
    {
        Ready,      // answered the status ping
        NotReady,   // took the connection but didn't answer (starting: world loaded, main loop not running yet)
        Down,       // nothing listening
    }

    public static class StatusPing
    {
        public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

        // one ping: Ready with the shard's status text (", Name=..., Age=...", without the leading comma), or why not
        public static async Task<(PingResult Result, string Text)> PingAsync(string host, int port,
            CancellationToken cancellationToken = default)
        {
            using TcpClient client = new() { NoDelay = true };
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            try
            {
                await client.ConnectAsync(host, port, timeout.Token);
            }
            catch (Exception ex) when (ex is SocketException || ex is OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return (PingResult.Down, ex is SocketException se ? $"can't connect ({se.SocketErrorCode})" : "no answer to connect");
            }

            try
            {
                NetworkStream stream = client.GetStream();
                // the 4-byte seed every UO connection starts with, then the status request
                byte[] request = { 127, 0, 0, 1, 0xF1, 0x00, 0x04, 0xFF };
                await stream.WriteAsync(request, timeout.Token);

                // the reply is short and the server closes after it: read to the end
                List<byte> reply = new();
                byte[] buffer = new byte[1024];
                int read;
                while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0)
                    reply.AddRange(buffer.AsSpan(0, read).ToArray());

                // 'R' + "unUO" + text + NUL
                if (reply.Count > 5 && reply[0] == 0x52)
                {
                    string text = Encoding.ASCII.GetString(reply.Skip(5).TakeWhile(b => b != 0).ToArray()).Trim().TrimStart(',').Trim();
                    return (PingResult.Ready, text);
                }
                return (PingResult.NotReady, reply.Count == 0 ? "connected, no answer yet" : "an unexpected answer");
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException || ex is OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return (PingResult.NotReady, "connected, no answer yet");
            }
        }

        // a value from the status text ("Age" -> "3"), or null
        public static string? Field(string text, string name)
        {
            foreach (string part in text.Split(','))
            {
                string[] kv = part.Split('=', 2);
                if (kv.Length == 2 && kv[0].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                    return kv[1].Trim();
            }
            return null;
        }
    }
}
