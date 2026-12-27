using Mtf.Network.Models;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Mtf.Network.Services
{
    public static class KeyboardSimulator
    {
        private const ushort VK_SHIFT = 0x10;
        private const ushort VK_CONTROL = 0x11;

        // The high byte of the result of VkKeyScan.
        private const int ShiftState = 1;
        private const int ControlState = 2;

        /// <summary>Types the characters, on the computer where it runs.</summary>
        public static void SendChar(string str)
        {
            if (String.IsNullOrEmpty(str))
            {
                return;
            }

            var capsLock = (WinAPI.GetKeyState(WinAPI.VK_CAPITAL) & 1) != 0;
            foreach (var c in str)
            {
                var inputs = GetInputs(c, capsLock, WinAPI.VkKeyScan);
                if (WinAPI.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT))) != inputs.Length)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "The key was not accepted: the input of the computer is blocked.");
                }
            }
        }

        /// <summary>
        /// The key presses and releases that type the character: its key with Shift or Ctrl as the keyboard layout tells it. A character that is not on
        /// the keyboard, or needs AltGr (it could be a dead key, or a shortcut of a program), is sent as it is.
        /// </summary>
        /// <param name="vkKeyScan">The key of a character: the virtual key code in the low byte, the shift state in the high byte, -1 without a key.</param>
        internal static INPUT[] GetInputs(char c, bool capsLock, Func<char, short> vkKeyScan)
        {
            var key = vkKeyScan(c);
            var state = (key >> 8) & 0xFF;
            if (key == -1 || (state & ~(ShiftState | ControlState)) != 0)
            {
                return new[] { CreateInput(0, c, WinAPI.KEYEVENTF_UNICODE), CreateInput(0, c, WinAPI.KEYEVENTF_UNICODE | WinAPI.KEYEVENTF_KEYUP) };
            }

            if (capsLock && Char.IsLetter(c))
            {
                state ^= ShiftState;
            }

            var keys = new List<ushort>();
            if ((state & ControlState) != 0)
            {
                keys.Add(VK_CONTROL);
            }
            if ((state & ShiftState) != 0)
            {
                keys.Add(VK_SHIFT);
            }
            keys.Add((ushort)(key & 0xFF));

            var inputs = new INPUT[keys.Count * 2];
            for (var i = 0; i < keys.Count; i++)
            {
                inputs[i] = CreateInput(keys[i], '\0', 0);
                inputs[inputs.Length - 1 - i] = CreateInput(keys[i], '\0', WinAPI.KEYEVENTF_KEYUP);
            }
            return inputs;
        }

        private static INPUT CreateInput(ushort virtualKey, char scanCode, int flags)
        {
            return new INPUT
            {
                Type = WinAPI.INPUT_KEYBOARD,
                Data = new INPUTUNION { Keyboard = new KEYBDINPUT { VirtualKey = virtualKey, ScanCode = scanCode, Flags = flags } }
            };
        }
    }
}
