using Mtf.Network.EventArg;
using NUnit.Framework;
using System;

namespace Mtf.Network.UnitTest.EventArg
{
    [TestFixture]
    public class ExceptionEventArgsTests
    {
        [Test]
        public void Constructor_SetsException()
        {
            var exception = new InvalidOperationException("boom");
            var args = new ExceptionEventArgs(exception);

            Assert.That(args.Exception, Is.SameAs(exception));
        }
    }
}
