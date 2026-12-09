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

/* UOAdmin\Core\ShardSession.cs
 * ChangeLog:
 *  11/10/2026, Adam
 *      First version (step 3). One staff character on one shard. Knows nothing about other shards.
 *      EnterAsync: from a relay (address, port, key), the game leg:
 *        seed = the relay key, Game Login 0x91 (key, account, password); from here the server's
 *        stream is compressed. Character List 0xA9: pick the configured character by name (case
 *        doesn't matter; the server only uses the slot). Play Character 0x5D. Answer the server's
 *        Client Version request 0xBD (it holds the login until then). Wait for Login Complete 0x55:
 *        the character is in the world.
 *      Then a read loop keeps the stream moving (the server would drop a client that stops reading),
 *        answers 0xBD again if asked, and raises SystemMessage for server text (serial 0xFFFFFFFF:
 *        0x1C ascii, 0xAE unicode; cliloc numbers 0xC1 come in step 5).
 *      A ping (0x73) every 30 seconds: the server drops a connection silent for 90 seconds.
 *      Close = disconnect; staff leave the world at once.
 *      Reaching the game server is kept apart from the game leg, so a direct connect (no login
 *      server) only needs another way to make the Relay.
 *      Step 4: MarkFailed, for a shard given up before a try. A disconnect at the game login is
 *        reported as "closed the connection" (the server sends no reason; it may not be the password).
 *      Step 5: SayAsync sends typed text as speech (0xAD), the way staff commands are typed in game.
 *        Cliloc System Messages (0xC1, and 0xCC with an affix) are shown as text from Cliloc.enu.
 *      Target cursors (0x6C, 0x99) are cancelled at once, the way the client answers Esc, and a Notice
 *        says why (Adam: no target answering, just cancel and say so). Before, the cursor hung on the
 *        server and the command silently did nothing.
 *  11/22/2026, Adam (login as)
 *      A login with no character (login ... as <account>) plays the account's first character.
 *  12/08/2026, Luke (generic / public release)
 *      The client version answered to the server's 0xBD request comes from the session (uoadmin.json
 *      "client") rather than the GamePacketLengths constant, so an owner can report the version their
 *      server expects. The constant is still the default when none is given.
 */

using System.Text;
using UOAdmin.Config;
using UOAdmin.Net;

namespace UOAdmin.Core
{
    public enum SessionState { Down, Connecting, CharacterList, EnteringWorld, InGame, Failed }

    // why entering failed, so the caller can choose: try the next login, stop, forget a password
    public enum FailKind { None, Unreachable, LoginRefused, NoSuchCharacter, InUse, Timeout, Protocol }

    public sealed class ShardSession : IDisposable
    {
        public static readonly TimeSpan EnterTimeout = TimeSpan.FromSeconds(30);
        public static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(30);

        public string Shard { get; }
        public SessionState State { get; private set; } = SessionState.Down;
        public FailKind Fail { get; private set; }
        public string? Reason { get; private set; }
        public LoginEntry? Login { get; private set; }
        public string? CharacterName { get; private set; }
        public DateTime? Since { get; private set; }
        public string? LastMessage { get; private set; }

        // server text for the console: (session, text)
        public event Action<ShardSession, string>? SystemMessage;
        // UOAdmin's own word about this shard (not server text): (session, text)
        public event Action<ShardSession, string>? Notice;
        // the connection ended without Close(): (session, reason)
        public event Action<ShardSession, string>? Dropped;

        private Connection? m_Connection;
        private CancellationTokenSource? m_Cts;
        private Task? m_ReadLoop;
        private byte m_PingSequence;
        private readonly string m_ClientVersion;

        public ShardSession(string shard, string? clientVersion = null)
        {
            Shard = shard;
            m_ClientVersion = string.IsNullOrWhiteSpace(clientVersion) ? GamePacketLengths.ClientVersion : clientVersion;
        }

        public async Task<bool> EnterAsync(Relay relay, LoginEntry login, string password)
        {
            Close();
            Login = login;
            Fail = FailKind.None;
            Reason = null;
            State = SessionState.Connecting;

            try
            {
                m_Connection = await Connection.OpenAsync(relay.Address.ToString(), relay.Port);
            }
            catch (ProtocolException ex)
            {
                return Failed(FailKind.Unreachable, ex.Message);
            }

            Connection connection = m_Connection;
            using CancellationTokenSource timeout = new(EnterTimeout);
            try
            {
                // the game server checks only that the key equals the seed, then checks the account itself
                await connection.SendSeedAsync(relay.Key);
                await connection.SendAsync(new PacketWriter(0x91)
                    .Int32(relay.Key)
                    .AsciiFixed(login.Account, 30)
                    .AsciiFixed(password, 30));
                connection.EnableDecompression();

                // character list
                List<string> names;
                try
                {
                    names = await ReadCharacterListAsync(connection, timeout.Token);
                }
                catch (ProtocolException) when (!timeout.IsCancellationRequested)
                {
                    // a refused game login is simply disconnected (no reason is sent)
                    return Failed(FailKind.LoginRefused,
                        $"{Shard} closed the connection at login for {login.Account} (wrong password, no access, or the shard is starting or stopping).");
                }

                State = SessionState.CharacterList;
                // no character named (login as <account>): the account's first
                int slot = login.Character.Length == 0
                    ? names.FindIndex(n => n.Length > 0)
                    : names.FindIndex(n => n.Equals(login.Character, StringComparison.OrdinalIgnoreCase));
                if (slot < 0)
                {
                    string found = string.Join(", ", names.Where(n => n.Length > 0));
                    return Failed(FailKind.NoSuchCharacter, login.Character.Length == 0
                        ? $"account {login.Account} has no characters here."
                        : $"character '{login.Character}' not found on account {login.Account}. Its characters here: {(found.Length == 0 ? "none" : found)}.");
                }
                CharacterName = names[slot];

                // play
                State = SessionState.EnteringWorld;
                await connection.SendAsync(new PacketWriter(0x5D)
                    .Int32(unchecked((int)0xEDEDEDED))
                    .AsciiFixed(CharacterName, 30)
                    .UInt16(0)
                    .Int32(0)                   // client flags
                    .AsciiFixed("", 24)         // feature/auth area the server skips
                    .Int32(slot)
                    .Int32(0));                 // client IP (unused)

                string? refusal = await WaitForLoginCompleteAsync(connection, timeout.Token);
                if (refusal != null)
                    return Failed(FailKind.InUse, refusal);
            }
            catch (OperationCanceledException)
            {
                return Failed(FailKind.Timeout, $"{Shard} didn't finish the login within {EnterTimeout.TotalSeconds:0} seconds.");
            }
            catch (ProtocolException ex)
            {
                return Failed(FailKind.Protocol, ex.Message);
            }

            State = SessionState.InGame;
            Since = DateTime.Now;
            m_Cts = new CancellationTokenSource();
            m_ReadLoop = Task.Run(() => ReadLoopAsync(connection, m_Cts.Token));
            _ = Task.Run(() => PingLoopAsync(connection, m_Cts.Token));
            return true;
        }

        private async Task<List<string>> ReadCharacterListAsync(Connection connection, CancellationToken token)
        {
            while (true)
            {
                PacketReader packet = await connection.ReceiveAsync(GamePacketLengths.Lengths, token);
                if (packet.PacketID == 0xA9)
                {
                    int count = packet.Byte();
                    List<string> names = new();
                    for (int i = 0; i < count; ++i)
                    {
                        names.Add(packet.AsciiFixed(30));
                        packet.Bytes(30);   // password field (empty)
                    }
                    return names;
                }
                // 0xB9 supported features and anything else before the list: not needed
            }
        }

        // null when the character is in the world; otherwise why not
        private async Task<string?> WaitForLoginCompleteAsync(Connection connection, CancellationToken token)
        {
            while (true)
            {
                PacketReader packet = await connection.ReceiveAsync(GamePacketLengths.Lengths, token);
                switch (packet.PacketID)
                {
                    case 0xBD:
                        await SendClientVersionAsync(connection);
                        break;
                    case 0x53:  // popup (PMMessage); 5 = CharInWorld
                        byte popup = packet.Byte();
                        return popup == 0x05
                            ? $"{Login?.Account} is already playing another character on {Shard}."
                            : $"{Shard} refused the character (popup {popup}).";
                    case 0x55:
                        return null;
                    default:
                        HandleMessage(packet);
                        break;
                }
            }
        }

        private Task SendClientVersionAsync(Connection connection)
        {
            byte[] version = Encoding.ASCII.GetBytes(m_ClientVersion + "\0");
            PacketWriter writer = new PacketWriter(0xBD).UInt16((ushort)(3 + version.Length));
            foreach (byte b in version)
                writer.Byte(b);
            return connection.SendAsync(writer);
        }

        private async Task ReadLoopAsync(Connection connection, CancellationToken token)
        {
            string reason;
            try
            {
                while (true)
                {
                    PacketReader packet = await connection.ReceiveAsync(GamePacketLengths.Lengths, token);
                    if (packet.PacketID == 0xBD)
                        await SendClientVersionAsync(connection);
                    else if (packet.PacketID == 0x6C || packet.PacketID == 0x99)
                        await CancelTargetAsync(connection, packet);
                    else
                        HandleMessage(packet);
                }
            }
            catch (OperationCanceledException)
            {
                return;     // Close()
            }
            catch (ProtocolException ex)
            {
                reason = ex.Message;
            }
            catch (Exception ex)
            {
                reason = $"{ex.GetType().Name}: {ex.Message}";
            }

            if (token.IsCancellationRequested)
                return;
            State = SessionState.Down;
            Reason = reason;
            Dropped?.Invoke(this, reason);
        }

        // A command asked for a target cursor (0x6C, or 0x99 for placing a multi). A console has no screen
        // to click on, so answer at once the way the client answers Esc (serial 0, x and y -1), rather than
        // leave the cursor hanging on the server, and say why nothing happened.
        private async Task CancelTargetAsync(Connection connection, PacketReader packet)
        {
            packet.Byte();                  // allow ground
            int targetID = packet.Int32();
            byte flags = packet.Byte();
            if (packet.PacketID == 0x6C && flags == 3)
                return;                     // the server cancelling its own cursor: nothing to answer

            await connection.SendAsync(new PacketWriter(0x6C)
                .Byte(0)                    // type: object
                .Int32(targetID)
                .Byte(0)
                .Int32(0)                   // serial: none
                .UInt16(0xFFFF)             // x = -1
                .UInt16(0xFFFF)             // y = -1
                .UInt16(0)                  // z
                .UInt16(0));                // graphic

            Notice?.Invoke(this, "target cursors aren't supported; cancelled (try [self ... or [online ... where ...).");
        }

        private async Task PingLoopAsync(Connection connection, CancellationToken token)
        {
            try
            {
                while (true)
                {
                    await Task.Delay(PingInterval, token);
                    await connection.SendAsync(new PacketWriter(0x73).Byte(m_PingSequence++));
                }
            }
            catch (OperationCanceledException) { }
            catch (ProtocolException) { }   // the read loop reports the drop
        }

        // server text: serial 0xFFFFFFFF ("System")
        private void HandleMessage(PacketReader packet)
        {
            string? text = null;
            switch (packet.PacketID)
            {
                case 0x1C:  // ascii: serial, graphic, type, hue, font, name[30], text
                    if (packet.Int32() != -1)
                        return;
                    packet.Bytes(2 + 1 + 2 + 2 + 30);
                    text = packet.AsciiNull();
                    break;
                case 0xAE:  // unicode: serial, graphic, type, hue, font, lang[4], name[30], text
                    if (packet.Int32() != -1)
                        return;
                    packet.Bytes(2 + 1 + 2 + 2 + 4 + 30);
                    text = packet.BigUnicodeNull();
                    break;
                case 0xC1:  // cliloc: serial, graphic, type, hue, font, number, name[30], args (little-endian unicode)
                {
                    if (packet.Int32() != -1)
                        return;
                    packet.Bytes(2 + 1 + 2 + 2);
                    int number = packet.Int32();
                    packet.Bytes(30);
                    text = Cliloc.Format(number, packet.LittleUnicodeNull());
                    break;
                }
                case 0xCC:  // cliloc + affix: serial, graphic, type, hue, font, number, affix type, name[30], affix, args
                {
                    if (packet.Int32() != -1)
                        return;
                    packet.Bytes(2 + 1 + 2 + 2);
                    int number = packet.Int32();
                    byte affixType = packet.Byte();
                    packet.Bytes(30);
                    string affix = packet.AsciiNull();
                    string body = Cliloc.Format(number, packet.BigUnicodeNull());
                    text = (affixType & 0x01) != 0 ? affix + body : body + affix;     // 1 = prepend
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(text))
                return;
            LastMessage = text;
            SystemMessage?.Invoke(this, text);
        }

        // a staff command (or anything else) said by the character, as the client sends typed speech:
        // Unicode Speech 0xAD, type regular, language ENU. The server takes at most 128 characters.
        public const int MaxSpeech = Profile.MaxCommand;

        public async Task<string?> SayAsync(string text)
        {
            Connection? connection = m_Connection;
            if (State != SessionState.InGame || connection == null)
                return "not in game";

            PacketWriter speech = new PacketWriter(0xAD)
                .Byte(0)                    // regular
                .UInt16(0x0034)             // hue (the client's default speech hue)
                .UInt16(3)                  // font
                .AsciiFixed("ENU", 4)
                .BigUnicodeNull(text);
            try
            {
                await connection.SendAsync(PacketWriter.WithLength(speech));
                return null;
            }
            catch (ProtocolException ex)
            {
                return ex.Message;          // the read loop reports the drop
            }
        }

        // the caller gave up before trying (no password, no relay, no usable login)
        public void MarkFailed(string reason) => Failed(FailKind.None, reason);

        private bool Failed(FailKind kind, string reason)
        {
            Close();
            State = SessionState.Failed;
            Fail = kind;
            Reason = reason;
            return false;
        }

        public void Close()
        {
            m_Cts?.Cancel();
            m_Cts = null;
            m_Connection?.Dispose();
            m_Connection = null;
            m_ReadLoop = null;
            if (State == SessionState.InGame)
                State = SessionState.Down;
            Since = null;
        }

        public void Dispose() => Close();
    }
}
