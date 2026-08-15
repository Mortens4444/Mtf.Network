using Mtf.Network.EventArg;
using NUnit.Framework;
using System;
using System.IO.Pipes;
using System.Text;
using System.Threading.Tasks;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class PipeClientTests
    {
        // Round-tripping a real NamedPipeClientStream connection proved unreliable in this
        // environment (see PipeServerTests), so only the surface reachable without an established
        // pipe connection is covered here.

        [Test]
        public void DefaultProperties_HaveExpectedValues()
        {
            using (var client = new PipeClient())
            {
                Assert.That(client.ServerName, Is.EqualTo("."));
                Assert.That(client.PipeName, Is.EqualTo(String.Empty));
                Assert.That(client.PipeOptions, Is.EqualTo(PipeOptions.Asynchronous));
                Assert.That(client.Encoding, Is.EqualTo(Encoding.UTF8));
                Assert.That(client.PipeDirection, Is.EqualTo(PipeDirection.InOut));
            }
        }

        [Test]
        public void Disconnect_WithoutConnecting_DoesNotThrow()
        {
            using (var client = new PipeClient())
            {
                Assert.DoesNotThrow((TestDelegate)(() => client.Disconnect()));
            }
        }

        [Test]
        public async Task SendAsync_WithoutConnecting_RaisesErrorInsteadOfThrowing()
        {
            using (var client = new PipeClient())
            {
                Exception raised = null;
                client.ErrorOccurred += (s, e) => raised = e.Exception;

                await client.SendAsync("hello");

                Assert.That(raised, Is.Not.Null);
            }
        }

        [Test]
        public async Task ReceiveAsync_WithoutConnecting_ReturnsEmptyAndRaisesError()
        {
            using (var client = new PipeClient())
            {
                Exception raised = null;
                client.ErrorOccurred += (s, e) => raised = e.Exception;

                var result = await client.ReceiveAsync();

                Assert.That(result, Is.EqualTo(String.Empty));
                Assert.That(raised, Is.Not.Null);
            }
        }

        [Test]
        public void StopListening_WithoutStarting_DoesNotThrow()
        {
            using (var client = new PipeClient())
            {
                Assert.DoesNotThrow((TestDelegate)(() => client.StopListening()));
            }
        }

        [Test]
        public void Dispose_WithoutConnecting_DoesNotThrow()
        {
            var client = new PipeClient();
            Assert.DoesNotThrow((TestDelegate)(() => client.Dispose()));
        }
    }
}
