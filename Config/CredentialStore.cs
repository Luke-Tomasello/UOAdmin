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

/* UOAdmin\Config\CredentialStore.cs
 * ChangeLog:
 *  11/10/2026, Adam
 *      First version. The password cache: %LOCALAPPDATA%\UOAdmin\credentials.dat, one entry per
 *      profile + account, each password encrypted with DPAPI for the current Windows user (only your
 *      Windows login on this machine can read it). Never in SVN, never in uoadmin.json.
 *      UOAdmin asks for a password once, then reuses it for every shard; a bad password is forgotten
 *      at once so a stale cache can't escalate the server's failed-login throttle.
 */

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UOAdmin.Config
{
    public sealed class CredentialStore
    {
        // extra DPAPI input so other programs using DPAPI for this user can't read these blobs by accident
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("UOAdmin credential cache");

        private readonly string m_Path;

        public string FilePath => m_Path;

        public CredentialStore(string? path = null)
        {
            m_Path = path ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UOAdmin", "credentials.dat");
        }

        private static string Key(string profile, string account) => $"{profile}|{account}";

        public bool Has(string profile, string account) => Read().ContainsKey(Key(profile, account));

        public bool TryGet(string profile, string account, out string password)
        {
            password = "";
            if (!Read().TryGetValue(Key(profile, account), out string? blob))
                return false;

            try
            {
                byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(blob), Entropy, DataProtectionScope.CurrentUser);
                password = Encoding.UTF8.GetString(plain);
                return true;
            }
            catch (Exception ex) when (ex is CryptographicException || ex is FormatException)
            {
                // written by another Windows user or damaged: treat as not cached
                return false;
            }
        }

        public void Set(string profile, string account, string password)
        {
            Dictionary<string, string> table = Read();
            byte[] blob = ProtectedData.Protect(Encoding.UTF8.GetBytes(password), Entropy, DataProtectionScope.CurrentUser);
            table[Key(profile, account)] = Convert.ToBase64String(blob);
            Write(table);
        }

        public bool Forget(string profile, string account)
        {
            Dictionary<string, string> table = Read();
            if (!table.Remove(Key(profile, account)))
                return false;
            Write(table);
            return true;
        }

        // every cached password for a profile; returns how many were removed
        public int ForgetProfile(string profile)
        {
            Dictionary<string, string> table = Read();
            List<string> keys = table.Keys.Where(k => k.StartsWith(profile + "|", StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (string key in keys)
                table.Remove(key);
            if (keys.Count > 0)
                Write(table);
            return keys.Count;
        }

        private Dictionary<string, string> Read()
        {
            if (!File.Exists(m_Path))
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                Dictionary<string, string>? table = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(m_Path));
                return new Dictionary<string, string>(table ?? new(), StringComparer.OrdinalIgnoreCase);
            }
            catch (JsonException)
            {
                // a damaged cache only costs a password prompt
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
        }

        private void Write(Dictionary<string, string> table)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(m_Path)!);
            string temp = m_Path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(table, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, m_Path, overwrite: true);
        }
    }
}
