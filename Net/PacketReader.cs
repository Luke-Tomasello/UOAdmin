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

/* UOAdmin\Net\PacketReader.cs
 * ChangeLog:
 *  11/10/2026, Adam
 *      First version. Reads one server-to-client packet (big-endian). Position starts after the
 *      packet ID, and after the 2-byte length for variable-length packets.
 *      Step 3: zero-terminated ASCII and big-endian unicode text (server messages).
 *      Step 5: little-endian unicode text (cliloc arguments).
 *      UnreachableException (a ProtocolException): the server couldn't be reached at all.
 */

using System.Text;

namespace UOAdmin.Net
{
    public sealed class PacketReader
    {
        private readonly byte[] m_Data;
        private int m_Index;

        public byte PacketID => m_Data[0];
        public int Length => m_Data.Length;

        public PacketReader(byte[] data, bool variableLength)
        {
            m_Data = data;
            m_Index = variableLength ? 3 : 1;
        }

        private void Need(int count)
        {
            if (m_Index + count > m_Data.Length)
                throw new ProtocolException($"Packet 0x{PacketID:X2} is shorter than expected ({m_Data.Length} bytes).");
        }

        public byte Byte()
        {
            Need(1);
            return m_Data[m_Index++];
        }

        public sbyte SByte() => (sbyte)Byte();

        public ushort UInt16()
        {
            Need(2);
            ushort value = (ushort)((m_Data[m_Index] << 8) | m_Data[m_Index + 1]);
            m_Index += 2;
            return value;
        }

        public int Int32()
        {
            Need(4);
            int value = (m_Data[m_Index] << 24) | (m_Data[m_Index + 1] << 16) | (m_Data[m_Index + 2] << 8) | m_Data[m_Index + 3];
            m_Index += 4;
            return value;
        }

        public byte[] Bytes(int count)
        {
            Need(count);
            byte[] result = new byte[count];
            Array.Copy(m_Data, m_Index, result, 0, count);
            m_Index += count;
            return result;
        }

        // ASCII up to a zero byte (or the end of the packet)
        public string AsciiNull()
        {
            int start = m_Index;
            while (m_Index < m_Data.Length && m_Data[m_Index] != 0)
                ++m_Index;
            string text = Encoding.ASCII.GetString(m_Data, start, m_Index - start);
            if (m_Index < m_Data.Length)
                ++m_Index;  // the zero
            return text;
        }

        // big-endian UTF-16 up to a zero character (or the end of the packet)
        public string BigUnicodeNull()
        {
            int start = m_Index;
            while (m_Index + 1 < m_Data.Length && (m_Data[m_Index] != 0 || m_Data[m_Index + 1] != 0))
                m_Index += 2;
            string text = Encoding.BigEndianUnicode.GetString(m_Data, start, m_Index - start);
            if (m_Index + 1 < m_Data.Length)
                m_Index += 2;
            return text;
        }

        // little-endian UTF-16 up to a zero character (cliloc arguments in 0xC1)
        public string LittleUnicodeNull()
        {
            int start = m_Index;
            while (m_Index + 1 < m_Data.Length && (m_Data[m_Index] != 0 || m_Data[m_Index + 1] != 0))
                m_Index += 2;
            string text = Encoding.Unicode.GetString(m_Data, start, m_Index - start);
            if (m_Index + 1 < m_Data.Length)
                m_Index += 2;
            return text;
        }

        // a fixed-length ASCII field, up to the first zero
        public string AsciiFixed(int length)
        {
            byte[] bytes = Bytes(length);
            int end = Array.IndexOf(bytes, (byte)0);
            return Encoding.ASCII.GetString(bytes, 0, end < 0 ? length : end);
        }
    }

    public class ProtocolException : Exception
    {
        public ProtocolException(string message) : base(message) { }
    }

    // the server couldn't be reached at all (refused, no answer): nothing was said to it
    public sealed class UnreachableException : ProtocolException
    {
        public UnreachableException(string message) : base(message) { }
    }
}
