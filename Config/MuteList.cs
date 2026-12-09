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

/* UOAdmin\Config\MuteList.cs
 * ChangeLog:
 *  11/10/2026, Adam
 *      First version. Shard messages not to print (the world save spam), kept in
 *      %LOCALAPPDATA%\UOAdmin\mute.json so they stay muted between runs (not in uoadmin.json, whose
 *      comments a rewrite would lose). A pattern matches the whole message, ignoring case; * stands
 *      for anything ("World save complete*").
 */

using System.Text.Json;
using System.Text.RegularExpressions;

namespace UOAdmin.Config
{
    public sealed class MuteList
    {
        private readonly string m_Path;
        private readonly List<string> m_Patterns;
        private List<Regex> m_Compiled = new();

        public string FilePath => m_Path;
        public IReadOnlyList<string> Patterns => m_Patterns;

        public MuteList(string? path = null)
        {
            m_Path = path ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UOAdmin", "mute.json");
            m_Patterns = Read();
            Compile();
        }

        public bool Matches(string text) => m_Compiled.Any(r => r.IsMatch(text.Trim()));

        // false if it's already there
        public bool Add(string pattern)
        {
            if (m_Patterns.Contains(pattern, StringComparer.OrdinalIgnoreCase))
                return false;
            m_Patterns.Add(pattern);
            Save();
            return true;
        }

        // by its 1-based number in the list; null if there's no such number
        public string? RemoveAt(int number)
        {
            if (number < 1 || number > m_Patterns.Count)
                return null;
            string pattern = m_Patterns[number - 1];
            m_Patterns.RemoveAt(number - 1);
            Save();
            return pattern;
        }

        private void Compile()
        {
            m_Compiled = m_Patterns
                .Select(p => new Regex("^" + Regex.Escape(p.Trim()).Replace(@"\*", ".*") + "$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                .ToList();
        }

        private List<string> Read()
        {
            if (!File.Exists(m_Path))
                return new List<string>();
            try
            {
                return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(m_Path)) ?? new List<string>();
            }
            catch (JsonException)
            {
                return new List<string>();  // a damaged list only costs some spam
            }
        }

        private void Save()
        {
            Compile();
            Directory.CreateDirectory(Path.GetDirectoryName(m_Path)!);
            string temp = m_Path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(m_Patterns, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, m_Path, overwrite: true);
        }
    }
}
