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

/* UOAdmin\Config\EventStyles.cs
 * ChangeLog:
 *  12/09/2026, Luke (admin event tags)
 *      The admin-owned table that gives a server event tag its look in UOAdmin. A server can start a
 *      System Message with a bracketed category -- "[Exception] ...", "[Connection] ...", "[Command] ..." --
 *      and UOAdmin colors it, optionally dings, optionally hides it, from this table. Baked defaults
 *      (exception red + dings, connection yellow, command cyan) are overridden or extended by uoadmin.json
 *      "events"; an admin adds their own ("foo": "magenta") for a server that tags "[foo] ...". A category
 *      is a color name ("red") or an object ({ "color": "red", "bell": true, "mute": false }). UOAdmin
 *      treats a leading [Tag] as a category only when it's in this table; anything else is shown verbatim,
 *      so ordinary bracketed server text is never eaten. The category vocabulary is data, not code: even
 *      exception/connection/command are just default rows an admin may recolor.
 */

using System;
using System.Collections.Generic;
using System.Text.Json;

namespace UOAdmin.Config
{
    // one category's look: a color (null = the normal/focus color), whether it dings, whether it's hidden
    public sealed class EventStyle
    {
        public ConsoleColor? Color { get; set; }
        public bool Bell { get; set; }
        public bool Mute { get; set; }
    }

    // category name (the bracketed [Tag]) -> its look. Case-insensitive; baked defaults + uoadmin.json "events".
    public sealed class EventTable
    {
        private readonly Dictionary<string, EventStyle> m_Styles;

        private EventTable(Dictionary<string, EventStyle> styles) => m_Styles = styles;

        // the look for a leading [Tag], or false when the tag isn't a known category (show it verbatim)
        public bool TryGet(string tag, out EventStyle style) => m_Styles.TryGetValue(tag, out style!);

        private static Dictionary<string, EventStyle> DefaultStyles() => new(StringComparer.OrdinalIgnoreCase)
        {
            ["exception"] = new EventStyle { Color = ConsoleColor.Red, Bell = true },
            ["connection"] = new EventStyle { Color = ConsoleColor.Yellow },
            ["command"] = new EventStyle { Color = ConsoleColor.Cyan },
        };

        // the table before any config is read (also the fallback when uoadmin.json has no "events")
        public static EventTable Defaults() => new(DefaultStyles());

        // baked defaults, then each uoadmin.json "events" entry on top (override a default, or add a category)
        public static EventTable Build(Dictionary<string, JsonElement>? config, string filePath)
        {
            Dictionary<string, EventStyle> styles = DefaultStyles();
            if (config != null)
            {
                foreach (var (name, value) in config)
                {
                    string key = name.Trim();
                    if (key.Length == 0 || key.IndexOf(' ') >= 0)
                        throw new ConfigException($"{filePath}: events category \"{name}\" can't be empty or contain spaces.");
                    styles[key] = ParseStyle(name, value, filePath);
                }
            }
            return new EventTable(styles);
        }

        private static EventStyle ParseStyle(string name, JsonElement value, string filePath)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.String:
                    return new EventStyle { Color = ParseColor(name, value.GetString(), filePath) };

                case JsonValueKind.Object:
                    EventStyle style = new();
                    if (value.TryGetProperty("color", out JsonElement c) && c.ValueKind == JsonValueKind.String)
                        style.Color = ParseColor(name, c.GetString(), filePath);
                    if (value.TryGetProperty("bell", out JsonElement b) && (b.ValueKind == JsonValueKind.True || b.ValueKind == JsonValueKind.False))
                        style.Bell = b.GetBoolean();
                    if (value.TryGetProperty("mute", out JsonElement m) && (m.ValueKind == JsonValueKind.True || m.ValueKind == JsonValueKind.False))
                        style.Mute = m.GetBoolean();
                    return style;

                default:
                    throw new ConfigException($"{filePath}: events category \"{name}\" must be a color name (\"red\") or an object ({{ \"color\": \"red\", \"bell\": true }}).");
            }
        }

        private static ConsoleColor? ParseColor(string name, string? text, string filePath)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0)
                return null;
            if (Enum.TryParse(text, ignoreCase: true, out ConsoleColor color))
                return color;
            throw new ConfigException($"{filePath}: events category \"{name}\" color \"{text}\" isn't a console color (e.g. red, yellow, cyan, magenta, green, gray).");
        }
    }
}
