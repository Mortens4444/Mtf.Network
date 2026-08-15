using NUnit.Framework;
using System;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class PipeServerTests
    {
        // Round-tripping a real NamedPipeServerStream connection proved unreliable in this
        // environment (WaitForConnectionAsync did not respect cancellation, repeatedly hanging
        // test-host shutdown), so only the synchronous guard clauses are covered here.

        [Test]
        public void Start_ThrowsInvalidOperationException_WhenPipeNameIsNotSet()
        {
            using (var server = new PipeServer())
            {
                _ = Assert.Throws<InvalidOperationException>((TestDelegate)(() => server.Start()));
            }
        }

        // SendAsnyc is async void, so its exceptions are routed through SynchronizationContext.Post
        // rather than back to the caller - Assert.Throws can never observe them (NUnit's own context
        // captures and reports them separately instead), so that guard clause isn't tested here.

        [Test]
        public void Stop_WithoutStart_DoesNotThrow()
        {
            using (var server = new PipeServer())
            {
                Assert.DoesNotThrow((TestDelegate)(() => server.Stop()));
            }
        }

        [Test]
        public void DefaultProperties_HaveExpectedValues()
        {
            using (var server = new PipeServer())
            {
                Assert.That(server.PipeName, Is.EqualTo(String.Empty));
                Assert.That(server.Encoding, Is.EqualTo(System.Text.Encoding.UTF8));
                Assert.That(server.PipeDirection, Is.EqualTo(System.IO.Pipes.PipeDirection.InOut));
                Assert.That(server.PipeTransmissionMode, Is.EqualTo(System.IO.Pipes.PipeTransmissionMode.Byte));
                Assert.That(server.PipeOptions, Is.EqualTo(System.IO.Pipes.PipeOptions.Asynchronous));
            }
        }
    }
}
