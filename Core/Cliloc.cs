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

/* UOAdmin\Core\Cliloc.cs
 * ChangeLog:
 *  11/10/2026, Adam
 *      First version (step 5). Text for the server's cliloc message numbers (0xC1, 0xCC): read from the
 *      client's Cliloc.enu. The client folder is the one the Angel Island launcher installed
 *      (HKLM\SOFTWARE\WOW6432Node\Angel Island\Ultima Online\1.0, InstCDPath). Without the file a
 *      message is shown as its number and arguments.
 *      Cliloc.enu: a 6-byte header, then entries of number (int32), flag (byte), length (int16) and
 *      UTF-8 text, little-endian. Arguments are tab separated and fill ~1_NAME~, ~2_NAME~ ...;
 *      an argument "#number" is itself a cliloc number.
 *  12/08/2026, Luke (generic / public release)
 *      The search order is no longer only the Angel Island launcher's registry key, so a stock UO
 *      install works too: Configure(path) takes uoadmin.json's "cliloc"; FindFile tries that first,
 *      then Cliloc.enu beside UOAdmin.exe, then the Angel Island launcher's key, then the usual
 *      Classic client install folders. Call Configure before the first cliloc message (Program does).
 */

using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UOAdmin.Core
{
    public static class Cliloc
    {
        private static readonly Lazy<(Dictionary<int, string> Table, string? Path)> Loaded = new(Load);

        private static readonly Regex Placeholder = new(@"~(\d+)[^~]*~", RegexOptions.Compiled);

        // uoadmin.json's "cliloc" path, set before the first message (Program.Main); null = not configured
        private static string? s_ConfiguredPath;

        public static void Configure(string? path) => s_ConfiguredPath = string.IsNullOrWhiteSpace(path) ? null : path;

        // where the text came from, for status (null = not found)
        public static string? FilePath => Loaded.Value.Path;

        public static string Format(int number, string args)
        {
            string[] parts = args.Length == 0 ? Array.Empty<string>() : args.Split('\t');
            for (int i = 0; i < parts.Length; ++i)
            {
                if (parts[i].StartsWith('#') && int.TryParse(parts[i].AsSpan(1), out int inner))
                    parts[i] = Text(inner) ?? parts[i];
            }

            string? text = Text(number);
            if (text == null)
                return parts.Length == 0 ? $"(cliloc {number})" : $"(cliloc {number}: {string.Join(", ", parts)})";

            return Placeholder.Replace(text, m =>
            {
                int index = int.Parse(m.Groups[1].Value) - 1;
                return index >= 0 && index < parts.Length ? parts[index] : "";
            });
        }

        private static string? Text(int number) => Loaded.Value.Table.TryGetValue(number, out string? text) ? text : null;

        private static (Dictionary<int, string>, string?) Load()
        {
            Dictionary<int, string> table = new();
            string? path = FindFile();
            if (path == null)
                return (table, null);

            try
            {
                byte[] data = File.ReadAllBytes(path);
                int i = 6;
                while (i + 7 <= data.Length)
                {
                    int number = BitConverter.ToInt32(data, i);
                    int length = BitConverter.ToUInt16(data, i + 5);
                    i += 7;
                    if (i + length > data.Length)
                        break;
                    table[number] = Encoding.UTF8.GetString(data, i, length);
                    i += length;
                }
                return (table, path);
            }
            catch (IOException)
            {
                return (new Dictionary<int, string>(), null);
            }
        }

        private static string? FindFile()
        {
            // 1. the path in uoadmin.json ("cliloc"): a file, or a folder holding Cliloc.enu
            if (s_ConfiguredPath is string configured)
            {
                if (File.Exists(configured))
                    return configured;
                string inFolder = Path.Combine(configured, "Cliloc.enu");
                if (File.Exists(inFolder))
                    return inFolder;
            }

            // 2. beside UOAdmin.exe
            string beside = Path.Combine(AppContext.BaseDirectory, "Cliloc.enu");
            if (File.Exists(beside))
                return beside;

            // 3. the Angel Island launcher's install, if this is an Angel Island machine
            try
            {
                using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Angel Island\Ultima Online\1.0");
                if (key?.GetValue("InstCDPath") is string folder)
                {
                    string path = Path.Combine(folder, "Cliloc.enu");
                    if (File.Exists(path))
                        return path;
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException)
            {
            }

            // 4. the usual Classic client install folders
            foreach (string folder in CommonClientFolders())
            {
                string path = Path.Combine(folder, "Cliloc.enu");
                if (File.Exists(path))
                    return path;
            }
            return null;
        }

        private static IEnumerable<string> CommonClientFolders()
        {
            string?[] bases =
            {
                Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
                Environment.GetEnvironmentVariable("ProgramFiles"),
            };
            string[] names =
            {
                @"Electronic Arts\Ultima Online Classic",
                @"Broadsword\Ultima Online Classic",
                @"Ultima Online Classic",
                @"Origin Systems\Ultima Online",
            };
            foreach (string? root in bases)
                if (!string.IsNullOrEmpty(root))
                    foreach (string name in names)
                        yield return Path.Combine(root, name);
        }
    }
}
