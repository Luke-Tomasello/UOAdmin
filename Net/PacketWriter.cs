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

/* UOAdmin\Net\PacketWriter.cs
 * ChangeLog:
 *  11/10/2026, Adam
 *      First version. Builds client-to-server packets. UO is big-endian; fixed-length ASCII fields are
 *      zero padded (the server reads them with PacketReader.ReadString(n)).
 *      Step 5: big-endian unicode text and variable-length packets (WithLength), for speech (0xAD).
 */

using System.Text;

namespace UOAdmin.Net
{
    public sealed class PacketWriter
    {
        private readonly MemoryStream m_Stream = new();

        public PacketWriter(byte packetID)
        {
            m_Stream.WriteByte(packetID);
        }

        public PacketWriter Byte(byte value)
        {
            m_Stream.WriteByte(value);
            return this;
        }

        public PacketWriter UInt16(ushort value)
        {
            m_Stream.WriteByte((byte)(value >> 8));
            m_Stream.WriteByte((byte)value);
            return this;
        }

        public PacketWriter Int32(int value)
        {
            m_Stream.WriteByte((byte)(value >> 24));
            m_Stream.WriteByte((byte)(value >> 16));
            m_Stream.WriteByte((byte)(value >> 8));
            m_Stream.WriteByte((byte)value);
            return this;
        }

        // exactly 'length' bytes: the text, cut if too long, zero padded
        public PacketWriter AsciiFixed(string text, int length)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            int count = Math.Min(bytes.Length, length);
            m_Stream.Write(bytes, 0, count);
            for (int i = count; i < length; ++i)
                m_Stream.WriteByte(0);
            return this;
        }

        // big-endian UTF-16 and a zero character (the server's ReadUnicodeStringSafe)
        public PacketWriter BigUnicodeNull(string text)
        {
            byte[] bytes = Encoding.BigEndianUnicode.GetBytes(text);
            m_Stream.Write(bytes, 0, bytes.Length);
            m_Stream.WriteByte(0);
            m_Stream.WriteByte(0);
            return this;
        }

        // a variable-length packet: the 2-byte length after the packet ID, set from what was written
        public static byte[] WithLength(PacketWriter body)
        {
            byte[] data = body.ToArray();
            byte[] result = new byte[data.Length + 2];
            result[0] = data[0];
            result[1] = (byte)(result.Length >> 8);
            result[2] = (byte)result.Length;
            Array.Copy(data, 1, result, 3, data.Length - 1);
            return result;
        }

        public byte[] ToArray() => m_Stream.ToArray();
    }
}
