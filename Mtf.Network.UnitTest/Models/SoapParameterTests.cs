using Mtf.Network.Models;
using NUnit.Framework;
using System;

namespace Mtf.Network.UnitTest.Models
{
    [TestFixture]
    public class SoapParameterTests
    {
        [Test]
        public void Properties_DefaultToEmptyString()
        {
            var parameter = new SoapParameter();

            Assert.That(parameter.Name, Is.EqualTo(String.Empty));
            Assert.That(parameter.Value, Is.EqualTo(String.Empty));
        }

        [Test]
        public void Properties_RoundTripAssignedValues()
        {
            var parameter = new SoapParameter { Name = "Param1", Value = "Value1" };

            Assert.That(parameter.Name, Is.EqualTo("Param1"));
            Assert.That(parameter.Value, Is.EqualTo("Value1"));
        }
    }
}
