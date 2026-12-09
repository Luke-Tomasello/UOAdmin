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

/* UOAdmin\Net\Connection.cs
 * ChangeLog:
 *  11/10/2026, Adam
 *      First version. One TCP connection to a UO server: connect with a timeout, send the 4-byte seed
 *      (the way our ClassicUO, client 6.0.1.10, starts every connection), send packets, and receive
 *      whole packets framed by a length table (fixed length, or 0 = variable: a 2-byte length follows
 *      the ID).
 *      Step 3: received bytes are buffered (a read may hold several packets, or part of one), and
 *      EnableDecompression() switches the stream to the game server's Huffman coding. Sends are
 *      serialized (the ping timer and the console both send).
 *      Step 5: SendAsync(byte[]) is public, for variable-length packets built with PacketWriter.WithLength.
 *      Can't connect / no answer is an UnreachableException, so a down login server can be told apart
 *      from one that answered (direct connect falls back only on the first).
 */

using System.Net.Sockets;

namespace UOAdmin.Net
{
    public sealed class Connection : IDisposable
    {
        public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
        public static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(15);

        private readonly TcpClient m_Client = new() { NoDelay = true };
        private NetworkStream? m_Stream;
        private readonly SemaphoreSlim m_SendLock = new(1, 1);

        private readonly byte[] m_Raw = new byte[16 * 1024];
        private readonly List<byte> m_Plain = new();    // received, decoded, not yet framed
        private HuffmanDecoder? m_Decoder;

        public string Endpoint { get; }

        private Connection(string endpoint)
        {
            Endpoint = endpoint;
        }

        public static async Task<Connection> OpenAsync(string host, int port)
        {
            Connection connection = new($"{host}:{port}");
            try
            {
                using CancellationTokenSource timeout = new(ConnectTimeout);
                await connection.m_Client.ConnectAsync(host, port, timeout.Token);
                connection.m_Stream = connection.m_Client.GetStream();
                return connection;
            }
            catch (OperationCanceledException)
            {
                connection.Dispose();
                throw new UnreachableException($"No answer from {connection.Endpoint} (is it running?).");
            }
            catch (SocketException ex)
            {
                connection.Dispose();
                throw new UnreachableException($"Can't connect to {connection.Endpoint}: {ex.SocketErrorCode}.");
            }
        }

        private NetworkStream Stream => m_Stream ?? throw new ProtocolException($"{Endpoint}: the connection is closed.");

        // everything received from now on is Huffman coded (the game server, after an accepted 0x91)
        public void EnableDecompression() => m_Decoder ??= new HuffmanDecoder();

        // the server reads the first 4 bytes as the seed; 0 is refused
        public Task SendSeedAsync(int seed)
        {
            if (seed == 0)
                throw new ArgumentException("The seed can't be 0.", nameof(seed));
            return SendAsync(new byte[] { (byte)(seed >> 24), (byte)(seed >> 16), (byte)(seed >> 8), (byte)seed });
        }

        public Task SendAsync(PacketWriter packet) => SendAsync(packet.ToArray());

        public async Task SendAsync(byte[] data)
        {
            await m_SendLock.WaitAsync();
            try
            {
                await Stream.WriteAsync(data);
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                throw new ProtocolException($"{Endpoint} closed the connection.");
            }
            finally
            {
                m_SendLock.Release();
            }
        }

        public async Task<PacketReader> ReceiveAsync(IReadOnlyDictionary<byte, int> lengths, TimeSpan timeout)
        {
            using CancellationTokenSource cts = new(timeout);
            try
            {
                return await ReceiveAsync(lengths, cts.Token);
            }
            catch (OperationCanceledException)
            {
                throw new ProtocolException($"{Endpoint} didn't answer within {timeout.TotalSeconds:0} seconds.");
            }
        }

        // one whole packet; lengths[id] is its fixed length, 0 for variable (2-byte length after the ID)
        public async Task<PacketReader> ReceiveAsync(IReadOnlyDictionary<byte, int> lengths, CancellationToken token)
        {
            await FillAsync(1, token);
            byte id = m_Plain[0];

            if (!lengths.TryGetValue(id, out int length))
                throw new ProtocolException($"{Endpoint} sent an unexpected packet 0x{id:X2}.");

            bool variable = length == 0;
            if (variable)
            {
                await FillAsync(3, token);
                length = (m_Plain[1] << 8) | m_Plain[2];
                if (length < 3)
                    throw new ProtocolException($"{Endpoint} sent packet 0x{id:X2} with a bad length ({length}).");
            }

            await FillAsync(length, token);
            byte[] packet = m_Plain.GetRange(0, length).ToArray();
            m_Plain.RemoveRange(0, length);
            return new PacketReader(packet, variable);
        }

        // read from the socket until at least 'count' plain bytes are buffered
        private async Task FillAsync(int count, CancellationToken token)
        {
            while (m_Plain.Count < count)
            {
                int read;
                try
                {
                    read = await Stream.ReadAsync(m_Raw, token);
                }
                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                {
                    throw new ProtocolException($"{Endpoint} closed the connection.");
                }

                if (read == 0)
                    throw new ProtocolException($"{Endpoint} closed the connection.");

                if (m_Decoder != null)
                    m_Decoder.Decode(m_Raw.AsSpan(0, read), m_Plain);
                else
                    m_Plain.AddRange(new ArraySegment<byte>(m_Raw, 0, read));
            }
        }

        public void Dispose()
        {
            m_Stream?.Dispose();
            m_Stream = null;
            m_Client.Dispose();
        }
    }
}
