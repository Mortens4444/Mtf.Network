using NUnit.Framework;
using System.Net.NetworkInformation;
using System.Threading;
using Ping = Mtf.Network.Services.Ping;

namespace Mtf.Network.UnitTest.Services
{
    [TestFixture]
    public class PingTests
    {
        [Test]
        public void Ping_ToLoopbackAddressString_RaisesPingReplyArrived()
        {
            using (var completed = new ManualResetEventSlim(false))
            {
                IPStatus? status = null;
                using (new Ping("127.0.0.1", 2000, "ping", (s, e) =>
                {
                    status = e.PingReply?.Status;
                    completed.Set();
                }))
                {
                    Assert.That(completed.Wait(5000), Is.True);
                    Assert.That(status, Is.Not.Null);
                }
            }
        }

        [Test]
        public void Ping_ToLoopbackAddressBytes_RaisesPingReplyArrived()
        {
            using (var completed = new ManualResetEventSlim(false))
            {
                IPStatus? status = null;
                using (new Ping(new byte[] { 127, 0, 0, 1 }, 2000, "ping", (s, e) =>
                {
                    status = e.PingReply?.Status;
                    completed.Set();
                }))
                {
                    Assert.That(completed.Wait(5000), Is.True);
                    Assert.That(status, Is.Not.Null);
                }
            }
        }

        [Test]
        public void Dispose_CanBeCalledTwiceWithoutThrowing()
        {
            using (var completed = new ManualResetEventSlim(false))
            {
                var ping = new Ping("127.0.0.1", 2000, "ping", (s, e) => completed.Set());
                _ = completed.Wait(5000);

                ping.Dispose();
                Assert.DoesNotThrow((TestDelegate)(() => ping.Dispose()));
            }
        }

        [TestCase(IPStatus.Success)]
        [TestCase(IPStatus.DestinationNetworkUnreachable)]
        [TestCase(IPStatus.DestinationHostUnreachable)]
        [TestCase(IPStatus.DestinationProtocolUnreachable)]
        [TestCase(IPStatus.DestinationPortUnreachable)]
        [TestCase(IPStatus.NoResources)]
        [TestCase(IPStatus.BadOption)]
        [TestCase(IPStatus.HardwareError)]
        [TestCase(IPStatus.PacketTooBig)]
        [TestCase(IPStatus.TimedOut)]
        [TestCase(IPStatus.BadRoute)]
        [TestCase(IPStatus.TtlExpired)]
        [TestCase(IPStatus.TtlReassemblyTimeExceeded)]
        [TestCase(IPStatus.ParameterProblem)]
        [TestCase(IPStatus.SourceQuench)]
        [TestCase(IPStatus.BadDestination)]
        [TestCase(IPStatus.DestinationUnreachable)]
        [TestCase(IPStatus.TimeExceeded)]
        [TestCase(IPStatus.BadHeader)]
        [TestCase(IPStatus.UnrecognizedNextHeader)]
        [TestCase(IPStatus.IcmpError)]
        [TestCase(IPStatus.DestinationScopeMismatch)]
        [TestCase(IPStatus.Unknown)]
        public void GetIPStatusDescription_ReturnsNonEmptyDescription(IPStatus status)
        {
            var description = Ping.GetIPStatusDescription(status);

            Assert.That(description, Is.Not.Null.And.Not.Empty);
        }

        [Test]
        public void GetIPStatusDescription_ReturnsDefaultDescription_ForUnmappedValue()
        {
            var description = Ping.GetIPStatusDescription((IPStatus)9999);

            Assert.That(description, Is.EqualTo("The ping request could not find the target host."));
        }
    }
}
