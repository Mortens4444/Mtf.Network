using Mtf.Network.Models;
using Mtf.Network.Services;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;

namespace Mtf.Network.UnitTest.Services
{
    /// <summary>No window of the computer is captured here.</summary>
    [TestFixture]
    public class ProgramWindowTests
    {
        private readonly List<ProgramWindow> windows = new List<ProgramWindow>();

        [SetUp]
        public void SetUp()
        {
            windows.Clear();
            windows.Add(new ProgramWindow(new IntPtr(1), 100, "Notepad", new Size(300, 200), false));
            windows.Add(new ProgramWindow(new IntPtr(2), 200, "notepad", new Size(800, 600), false));
            windows.Add(new ProgramWindow(new IntPtr(3), 100, "Notepad", new Size(1000, 900), true));
            windows.Add(new ProgramWindow(new IntPtr(4), 300, "chrome", new Size(1920, 1080), false));
        }

        [TestCase("notepad")]
        [TestCase("NOTEPAD.EXE")]
        public void TheBiggestVisibleWindowOfTheProgramIsChosen(string name)
        {
            Assert.That(Create(name).FindWindow().Handle, Is.EqualTo(new IntPtr(2)));
        }

        [Test]
        public void TheProcessIdChoosesOneOfTheRunningPrograms()
        {
            Assert.That(Create("notepad", 100).FindWindow().Handle, Is.EqualTo(new IntPtr(1)));
        }

        [Test]
        public void AnotherProgramWithTheSameProcessIdIsNotCaptured()
        {
            Assert.That(() => Create("notepad", 300).FindWindow(), Throws.InvalidOperationException);
        }

        [Test]
        public void TheSameWindowStaysUntilItIsClosed()
        {
            var source = Create("notepad");
            Assert.That(source.FindWindow().Handle, Is.EqualTo(new IntPtr(2)));

            windows.Add(new ProgramWindow(new IntPtr(5), 200, "notepad", new Size(1900, 1000), false));
            Assert.That(source.FindWindow().Handle, Is.EqualTo(new IntPtr(2)));

            windows.RemoveAt(1);
            Assert.That(source.FindWindow().Handle, Is.EqualTo(new IntPtr(5)));
        }

        [Test]
        public void WithoutAWindowThereIsAnError()
        {
            Assert.That(() => Create("calc").FindWindow(), Throws.InvalidOperationException.With.Message.EqualTo("calc has no window."));
            windows.RemoveAll(window => !window.IsMinimized);
            Assert.That(() => Create("notepad", 100).FindWindow(), Throws.InvalidOperationException.With.Message.EqualTo("The window of notepad (100) is minimized."));
        }

        [Test]
        public void AProcessIdHasToBelongToARunningProgram()
        {
            using (var process = Process.GetCurrentProcess())
            {
                Assert.That(ProgramWindows.GetProgramName(process.Id), Is.EqualTo(process.ProcessName));
            }
            Assert.That(ProgramWindows.GetProgramName(Int32.MaxValue), Is.Null);
            Assert.That(() => new ProgramWindowImageSource(Int32.MaxValue), Throws.ArgumentException);
        }

        [Test]
        public void TheShadowOfTheWindowIsLeftOut()
        {
            var window = new Rectangle(100, 50, 816, 608);
            var visible = Rectangle.FromLTRB(108, 50, 908, 650);

            Assert.That(ProgramWindows.GetVisiblePart(window, visible, window.Size), Is.EqualTo(new Rectangle(8, 0, 800, 600)));
            Assert.That(ProgramWindows.GetVisiblePart(window, visible, new Size(408, 304)), Is.EqualTo(new Rectangle(4, 0, 400, 300)), "a program that Windows enlarges to 200%");
            Assert.That(ProgramWindows.GetVisiblePart(window, Rectangle.Empty, window.Size), Is.EqualTo(new Rectangle(Point.Empty, window.Size)));
        }

        [Test]
        public void TheImagesTakeTheNewSizeWhenTheWindowIsNotResizedAnyMore()
        {
            var source = Create("notepad");
            var first = new Size(800, 600);
            Assert.That(source.GetFrameSize(first, TimeSpan.Zero), Is.EqualTo(first));

            for (var i = 1; i <= 30; i++)
            {
                Assert.That(source.GetFrameSize(new Size(800 + i, 600), TimeSpan.FromSeconds(i * 0.25)), Is.EqualTo(first), "it is being resized");
            }
            Assert.That(source.GetFrameSize(new Size(830, 600), TimeSpan.FromSeconds(9.25)), Is.EqualTo(first));
            Assert.That(source.GetFrameSize(new Size(830, 600), TimeSpan.FromSeconds(9.5)), Is.EqualTo(new Size(830, 600)));

            Assert.That(source.GetFrameSize(new Size(900, 600), TimeSpan.FromSeconds(10)), Is.EqualTo(new Size(830, 600)));
            Assert.That(source.GetFrameSize(new Size(830, 600), TimeSpan.FromSeconds(11)), Is.EqualTo(new Size(830, 600)), "back to the old size");
            Assert.That(source.GetFrameSize(new Size(900, 600), TimeSpan.FromSeconds(12.5)), Is.EqualTo(new Size(830, 600)), "the two seconds start again");
        }

        [TestCase(800, 600, 800, 600)]
        [TestCase(400, 300, 400, 300)]
        [TestCase(1600, 600, 800, 300)]
        [TestCase(1600, 2400, 400, 600)]
        [TestCase(5000, 1, 800, 1)]
        public void ThePictureFitsIntoTheFrame(int width, int height, int expectedWidth, int expectedHeight)
        {
            Assert.That(ProgramWindows.Fit(new Size(width, height), new Size(800, 600)), Is.EqualTo(new Size(expectedWidth, expectedHeight)));
        }

        [Test]
        public void TheRestOfTheFrameIsBlack()
        {
            using (var bitmap = new ScreenBitmap(new Size(100, 100)))
            {
                var jpeg = bitmap.ToJpeg(new Rectangle(10, 10, 80, 40), new Size(40, 20), new Size(200, 100), 90);
                using (var image = ImageUtils.ByteArrayToImage(jpeg))
                {
                    Assert.That(image.Size, Is.EqualTo(new Size(200, 100)));
                }
            }
        }

        [Test]
        public void TheWindowsOfThisComputerHaveAProgram()
        {
            foreach (var window in ProgramWindows.GetAll())
            {
                Assert.That(window.ProgramName, Is.Not.Empty);
                Assert.That(window.ProcessId, Is.GreaterThan(0));
            }
        }

        private ProgramWindowImageSource Create(string name, int? processId = null)
        {
            return new ProgramWindowImageSource(name, processId, () => windows);
        }
    }
}
