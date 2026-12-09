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

/* UOAdmin\Net\LoginServerClient.cs
 * ChangeLog:
 *  11/10/2026, Adam
 *      First version (step 2): the login server leg.
 *      seed + Account Login (0x80) -> Server List (0xA8) or Login Rejected (0x82);
 *      Select Server (0xA0) -> Relay (0x8C: the game server's address, port and key).
 *      One connection gives one relay: after 0x8C the client leaves for the game server, so each
 *      shard gets its own login server connection (the way the real client does it).
 *      The relay key needs no login server check on the game server: it only has to match the seed
 *      the game connection starts with (PacketHandlers.GameLogin), and the game server checks the
 *      account and password itself.
 */

using System.Net;

namespace UOAdmin.Net
{
    // one entry of the server list
    public sealed record ServerEntry(int Index, string Name, int FullPercent, int TimeZone);

    // where the login server sends us for a shard
    public sealed record Relay(string Shard, IPAddress Address, int Port, int Key);

    // the login server refused the account (0x82)
    public sealed class LoginRejectedException : Exception
    {
        public byte Reason { get; }
        public bool BadPassword => Reason == 0x03;

        public LoginRejectedException(byte reason, string endpoint)
            : base($"{endpoint} refused the login: {Describe(reason)}.")
        {
            Reason = reason;
        }

        // ALRReason in the server (Packets.cs)
        public static string Describe(byte reason) => reason switch
        {
            0x00 => "unknown account",
            0x01 => "account in use or IP limit",
            0x02 => "account blocked",
            0x03 => "wrong password",
            0xFE => "idle",
            0xFF => "refused (lockdown, or no access to this server)",
            _ => $"reason 0x{reason:X2}",
        };
    }

    public static class LoginServerClient
    {
        // what the login server may send us
        private static readonly Dictionary<byte, int> Lengths = new()
        {
            [0x82] = 2,     // login rejected
            [0x8C] = 11,    // relay
            [0xA8] = 0,     // server list
        };

        private sealed class Session : IDisposable
        {
            public Connection Connection { get; }
            public List<ServerEntry> Servers { get; } = new();

            public Session(Connection connection) { Connection = connection; }

            public void Dispose() => Connection.Dispose();
        }

        // connect, log in, read the server list
        private static async Task<Session> LoginAsync(string host, int port, string account, string password)
        {
            Connection connection = await Connection.OpenAsync(host, port);
            Session session = new(connection);
            try
            {
                await connection.SendSeedAsync(Random.Shared.Next(1, int.MaxValue));
                await connection.SendAsync(new PacketWriter(0x80)
                    .AsciiFixed(account, 30)
                    .AsciiFixed(password, 30)
                    .Byte(0xFF));   // the next-login-key byte; the server doesn't read it

                PacketReader reply = await connection.ReceiveAsync(Lengths, Connection.ReplyTimeout);
                switch (reply.PacketID)
                {
                    case 0x82:
                        throw new LoginRejectedException(reply.Byte(), connection.Endpoint);
                    case 0xA8:
                        reply.Byte();   // flags
                        int count = reply.UInt16();
                        for (int i = 0; i < count; ++i)
                        {
                            int index = reply.UInt16();
                            string name = reply.AsciiFixed(32);
                            int full = reply.Byte();
                            int timeZone = reply.SByte();
                            reply.Int32();  // address (the relay has the one to use)
                            session.Servers.Add(new ServerEntry(index, name, full, timeZone));
                        }
                        return session;
                    default:
                        throw new ProtocolException($"{connection.Endpoint} answered the login with 0x{reply.PacketID:X2}.");
                }
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }

        public static async Task<IReadOnlyList<ServerEntry>> GetServersAsync(string host, int port, string account, string password)
        {
            using Session session = await LoginAsync(host, port, account, password);
            return session.Servers;
        }

        // a fresh login server connection for one shard: log in, select it, read the relay
        public static async Task<Relay> GetRelayAsync(string host, int port, string account, string password, string shard)
        {
            using Session session = await LoginAsync(host, port, account, password);

            ServerEntry? entry = session.Servers.FirstOrDefault(s => s.Name.Equals(shard, StringComparison.OrdinalIgnoreCase))
                ?? throw new ProtocolException($"'{shard}' isn't in {session.Connection.Endpoint}'s server list.");

            await session.Connection.SendAsync(new PacketWriter(0xA0).UInt16((ushort)entry.Index));

            PacketReader reply = await session.Connection.ReceiveAsync(Lengths, Connection.ReplyTimeout);
            if (reply.PacketID != 0x8C)
                throw new ProtocolException($"{session.Connection.Endpoint} answered the server selection with 0x{reply.PacketID:X2}.");

            byte[] address = reply.Bytes(4);    // in address order
            int relayPort = reply.UInt16();
            int key = reply.Int32();
            return new Relay(entry.Name, new IPAddress(address), relayPort, key);
        }
    }
}
