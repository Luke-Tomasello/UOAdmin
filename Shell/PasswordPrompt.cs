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

/* UOAdmin\Shell\PasswordPrompt.cs
 * ChangeLog:
 *  11/10/2026, Adam
 *      First version. Reads a password without showing it (* per character, Backspace works,
 *      Esc cancels). Piped input (tests) is read as a plain line.
 */

using System.Text;

namespace UOAdmin.Shell
{
    public static class PasswordPrompt
    {
        // null when cancelled (Esc, or end of input)
        public static string? Read(string prompt)
        {
            Console.Write(prompt);

            if (Console.IsInputRedirected)
                return Console.ReadLine();

            StringBuilder password = new();
            while (true)
            {
                ConsoleKeyInfo key = Console.ReadKey(intercept: true);
                switch (key.Key)
                {
                    case ConsoleKey.Enter:
                        Console.WriteLine();
                        return password.ToString();
                    case ConsoleKey.Escape:
                        Console.WriteLine();
                        return null;
                    case ConsoleKey.Backspace:
                        if (password.Length > 0)
                        {
                            password.Length--;
                            Console.Write("\b \b");
                        }
                        break;
                    default:
                        if (!char.IsControl(key.KeyChar))
                        {
                            password.Append(key.KeyChar);
                            Console.Write('*');
                        }
                        break;
                }
            }
        }
    }
}
