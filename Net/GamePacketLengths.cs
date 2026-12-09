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

/* UOAdmin\Net\GamePacketLengths.cs
 * ChangeLog:
 *  11/10/2026, Adam
 *      First version (step 3). The length of every packet a game server may send, for client
 *      version 6.0.1.10 (the version our ClassicUO reports, and the one UOAdmin claims, so the server
 *      sends the packet forms these lengths describe). 0 = variable (a 2-byte length follows the ID).
 *      UOAdmin reads only a few packets, but it must know every length to stay in step with the
 *      stream. Standard UO protocol lengths, checked against ClassicUO for this client version. Our
 *      own packets fit: ExchangeCUOCode is 0x15 (9 bytes), the Razor handshakes ride in 0xF0
 *      (variable).
 */

namespace UOAdmin.Net
{
    public static class GamePacketLengths
    {
        public const string ClientVersion = "6.0.1.10";

        private static readonly int[] Table =
        {
            //  0      1      2      3      4      5      6      7      8      9      A      B      C      D      E      F
            0x068, 0x005, 0x007,     0, 0x002, 0x005, 0x005, 0x007, 0x00F, 0x005, 0x00B, 0x007,     0, 0x003,     0, 0x03D, // 0x00
            0x0D7,     0,     0, 0x00A, 0x006, 0x009,     0,     0,     0,     0,     0, 0x025,     0, 0x005, 0x004, 0x008, // 0x10
            0x013, 0x008, 0x003, 0x01A, 0x007, 0x015, 0x005, 0x002, 0x005, 0x001, 0x005, 0x002, 0x002, 0x011, 0x00F, 0x00A, // 0x20
            0x005,     0, 0x002, 0x002, 0x00A, 0x28D,     0, 0x008, 0x007, 0x009,     0,     0,     0, 0x002, 0x025,     0, // 0x30
            0x0C9,     0,     0, 0x229, 0x2C9, 0x005,     0, 0x00B, 0x049, 0x05D, 0x005, 0x009,     0,     0, 0x006, 0x002, // 0x40
                0,     0,     0, 0x002, 0x00C, 0x001, 0x00B, 0x06E, 0x06A,     0,     0, 0x004, 0x002, 0x049,     0, 0x031, // 0x50
            0x005, 0x009, 0x00F, 0x00D, 0x001, 0x004,     0, 0x015,     0,     0, 0x003, 0x009, 0x013, 0x003, 0x00E,     0, // 0x60
            0x01C,     0, 0x005, 0x002,     0, 0x023, 0x010, 0x011,     0, 0x009,     0, 0x002,     0, 0x00D, 0x002,     0, // 0x70
            0x03E,     0, 0x002, 0x027, 0x045, 0x002,     0,     0, 0x042,     0,     0,     0, 0x00B,     0,     0,     0, // 0x80
            0x013, 0x041,     0, 0x063,     0, 0x009,     0, 0x002,     0, 0x01A,     0, 0x102, 0x135, 0x033,     0,     0, // 0x90
            0x003, 0x009, 0x009, 0x009, 0x095,     0,     0, 0x004,     0,     0, 0x005,     0,     0,     0,     0, 0x00D, // 0xA0
                0,     0,     0,     0,     0, 0x040, 0x009,     0,     0, 0x003, 0x006, 0x009, 0x003,     0,     0,     0, // 0xB0
            0x024,     0,     0,     0, 0x006, 0x0CB, 0x001, 0x031, 0x002, 0x006, 0x006, 0x007,     0, 0x001,     0, 0x04E, // 0xC0
                0, 0x002, 0x019,     0,     0,     0,     0,     0,     0, 0x10C,     0,     0, 0x009,     0,     0,     0, // 0xD0
                0,     0, 0x00A,     0,     0,     0, 0x005, 0x00C, 0x00D, 0x04B, 0x003,     0,     0,     0,     0, 0x015, // 0xE0
                0,     0,     0, 0x018,     0, 0x015,     0,     0, 0x06A,     0,     0,     0,     0,     0,     0,     0, // 0xF0
        };

        public static readonly IReadOnlyDictionary<byte, int> Lengths = Build();

        private static Dictionary<byte, int> Build()
        {
            Dictionary<byte, int> lengths = new();
            for (int id = 0; id < Table.Length; ++id)
                lengths[(byte)id] = Table[id];
            return lengths;
        }
    }
}
