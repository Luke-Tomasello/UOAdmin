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

/* UOAdmin\Config\PortsTable.cs
 * ChangeLog:
 *  11/10/2026, Adam
 *      First version. Reads the shards' own Ports.json (read once; the servers' SocketOptions re-read it
 *      on every access). LoginServerPortBase is the login server; every other "<Name>Port" entry is a
 *      game server, kept for the direct connect (bypassing a down login server) planned for later.
 *      TryGetPort: a port by its key, for direct connect (uoadmin.json "direct" names the keys).
 */

using System.Text.Json;

namespace UOAdmin.Config
{
    public sealed class PortsTable
    {
        public const string LoginServerKey = "LoginServerPortBase";

        public static readonly PortsTable Empty = new(new Dictionary<string, int>());

        private readonly Dictionary<string, int> m_Table;

        private PortsTable(Dictionary<string, int> table)
        {
            m_Table = new Dictionary<string, int>(table, StringComparer.OrdinalIgnoreCase);
        }

        public int LoginServerPort => m_Table[LoginServerKey];

        // a port by its Ports.json key ("UpheavalPort")
        public bool TryGetPort(string key, out int port) => m_Table.TryGetValue(key, out port);

        // game servers by key name ("UpheavalPort" -> "Upheaval"), in file order
        public IReadOnlyList<KeyValuePair<string, int>> GameServers =>
            m_Table.Where(kv => !kv.Key.Equals(LoginServerKey, StringComparison.OrdinalIgnoreCase))
                   .Select(kv => new KeyValuePair<string, int>(
                       kv.Key.EndsWith("Port", StringComparison.OrdinalIgnoreCase) ? kv.Key[..^4] : kv.Key, kv.Value))
                   .ToList();

        public static PortsTable Load(string path)
        {
            if (!File.Exists(path))
                throw new ConfigException($"Can't find Ports.json at {path} (\"ports\" in uoadmin.json).");

            Dictionary<string, int>? table;
            try
            {
                table = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(path));
            }
            catch (JsonException ex)
            {
                throw new ConfigException($"{path}: {ex.Message}");
            }

            if (table == null || !table.ContainsKey(LoginServerKey))
                throw new ConfigException($"{path}: \"{LoginServerKey}\" is missing.");

            return new PortsTable(table);
        }
    }
}
