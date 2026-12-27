using Mtf.Network.Models;
using Mtf.Network.Services;
using NUnit.Framework;
using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Mtf.Network.UnitTest.Services
{
    /// <summary>Nothing is typed or clicked here: only what would be sent is checked.</summary>
    [TestFixture]
    public class RemoteInputTests
    {
        private const ushort Shift = 0x10;
        private const ushort Control = 0x11;

        [Test]
        public void EveryImportedFunctionExists()
        {
            var imports = typeof(WinAPI).GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(method => method.IsDefined(typeof(DllImportAttribute), false)).ToList();

            Assert.That(imports, Has.Count.GreaterThanOrEqualTo(9));
            foreach (var method in imports)
            {
                Assert.That(() => Marshal.Prelink(method), Throws.Nothing, method.Name);
            }
        }

        [Test]
        public void TheSizeOfTheInputIsTheOneWindowsExpects()
        {
            Assert.That(Marshal.SizeOf(typeof(INPUT)), Is.EqualTo(IntPtr.Size == 8 ? 40 : 28));
        }

        [Test]
        public void ALowerCaseLetterIsItsKeyAlone()
        {
            Assert.That(Describe(KeyboardSimulator.GetInputs('a', false, _ => 0x41)), Is.EqualTo("65 down, 65 up"));
        }

        [Test]
        public void ACapitalLetterAndASignGetShift()
        {
            Assert.That(Describe(KeyboardSimulator.GetInputs('A', false, _ => 0x141)), Is.EqualTo($"{Shift} down, 65 down, 65 up, {Shift} up"));
            Assert.That(Describe(KeyboardSimulator.GetInputs('!', false, _ => 0x134)), Is.EqualTo($"{Shift} down, 52 down, 52 up, {Shift} up"));
        }

        [Test]
        public void CapsLockTurnsTheShiftOfTheLettersAround()
        {
            Assert.That(Describe(KeyboardSimulator.GetInputs('a', true, _ => 0x41)), Is.EqualTo($"{Shift} down, 65 down, 65 up, {Shift} up"));
            Assert.That(Describe(KeyboardSimulator.GetInputs('A', true, _ => 0x141)), Is.EqualTo("65 down, 65 up"));
            Assert.That(Describe(KeyboardSimulator.GetInputs('4', true, _ => 0x34)), Is.EqualTo("52 down, 52 up"));
        }

        [Test]
        public void ControlIsPressedForAControlCharacter()
        {
            Assert.That(Describe(KeyboardSimulator.GetInputs('\n', false, _ => 0x20D)), Is.EqualTo($"{Control} down, 13 down, 13 up, {Control} up"));
        }

        [TestCase((short)-1, TestName = "ACharacterThatIsNotOnTheKeyboardIsSentAsItIs")]
        [TestCase((short)0x656, TestName = "ACharacterWithAltGrIsSentAsItIs")]
        public void SentAsItIs(short key)
        {
            var inputs = KeyboardSimulator.GetInputs('@', false, _ => key);

            Assert.That(inputs.Select(input => input.Data.Keyboard.VirtualKey), Is.All.Zero);
            Assert.That(inputs.Select(input => (char)input.Data.Keyboard.ScanCode), Is.EqualTo("@@"));
            Assert.That(inputs.Select(input => input.Data.Keyboard.Flags), Is.EqualTo(new[] { 4, 6 }));
        }

        [TestCase("keypress a", "keypress a")]
        [TestCase("keypress  ", "keypress  ")]
        [TestCase("keypress akeypress b", "keypress a|keypress b")]
        [TestCase("keypress  keypress b", "keypress  |keypress b")]
        [TestCase("keypress mmousemove 1 2", "keypress m|mousemove 1 2")]
        [TestCase("keypress kkeypress sscroll -120", "keypress k|keypress s|scroll -120")]
        [TestCase("mousemove 12 289getscreensize", "mousemove 12 289|getscreensize")]
        [TestCase("mousedown 0mouseup 0", "mousedown 0|mouseup 0")]
        [TestCase("scroll 120scroll 120", "scroll 120|scroll 120")]
        [TestCase("getscreenrecorderport", "getscreenrecorderport")]
        [TestCase("killapp mouse", "killapp mouse")]
        [TestCase("notepad.exe scroll 1", "notepad.exe scroll 1")]
        [TestCase("", "")]
        public void TheCommandsThatArriveTogetherAreSeparated(string message, string commands)
        {
            Assert.That(String.Join("|", VncInputParser.Split(message)), Is.EqualTo(commands));
        }

        private static string Describe(INPUT[] inputs)
        {
            return String.Join(", ", inputs.Select(input => $"{input.Data.Keyboard.VirtualKey} {(input.Data.Keyboard.Flags == 2 ? "up" : "down")}"));
        }
    }
}
