using Mtf.Network.Enums;
using System;
using System.Collections.Generic;

namespace Mtf.Network.Services
{
    /// <summary>
    /// The commands of a <see cref="VncClient"/> have no separator, and TCP may deliver several of them together, e.g. "keypress akeypress b" or
    /// "mousemove 12 289getscreensize" when they follow each other quickly.
    /// </summary>
    internal static class VncInputParser
    {
        private static readonly string[] Commands =
        {
            VncCommand.GetScreenRecorderPort, VncCommand.GetScreenSize, VncCommand.Mouse, $"{VncCommand.KeyPressed} ", $"{VncCommand.Scroll} "
        };

        /// <summary>Splits the message to its commands. A message that starts with something else (a program to start) is returned as it is.</summary>
        public static IReadOnlyList<string> Split(string message)
        {
            var result = new List<string>();
            var start = 0;
            while (start < message.Length)
            {
                var length = GetCommandLength(message, start);
                if (length == 0)
                {
                    break;
                }

                // The character of a key press may be the first one of the next command only by chance: it belongs to the key press.
                var next = start + length + (IsAt(message, $"{VncCommand.KeyPressed} ", start) ? 1 : 0);
                while (next < message.Length && GetCommandLength(message, next) == 0)
                {
                    next++;
                }

                next = Math.Min(next, message.Length);
                result.Add(message.Substring(start, next - start));
                start = next;
            }

            if (result.Count == 0)
            {
                result.Add(message);
            }
            return result;
        }

        private static int GetCommandLength(string message, int index)
        {
            foreach (var command in Commands)
            {
                if (IsAt(message, command, index))
                {
                    return command.Length;
                }
            }
            return 0;
        }

        private static bool IsAt(string message, string command, int index)
        {
            return String.CompareOrdinal(message, index, command, 0, command.Length) == 0;
        }
    }
}
