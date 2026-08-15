using Mtf.Network.Models;
using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class SoapClientTests
    {
        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            // The fake server below doesn't implement the Expect: 100-continue handshake.
            ServicePointManager.Expect100Continue = false;
        }

        [Test]
        public void CreateSoapEnvelope_WrapsBodyInEnvelopeAndBodyTags()
        {
            var envelope = SoapClient.CreateSoapEnvelope("<inner/>", "urn:test");

            Assert.That(envelope, Does.Contain("<soap:Envelope xmlns:soap=\"urn:test\">"));
            Assert.That(envelope, Does.Contain("<soap:Body>"));
            Assert.That(envelope, Does.Contain("<inner/>"));
            Assert.That(envelope, Does.Contain("</soap:Body>"));
            Assert.That(envelope, Does.Contain("</soap:Envelope>"));
        }

        [Test]
        public void CreateSoapEnvelopeBody_WithParameters_IncludesEachParameterElement()
        {
            var parameters = new[]
            {
                new SoapParameter { Name = "P1", Value = "V1" },
                new SoapParameter { Name = "P2", Value = "V2" },
            };

            var body = SoapClient.CreateSoapEnvelopeBody("urn:service", "DoWork", parameters);

            Assert.That(body, Is.EqualTo("<u:DoWork xmlns:u=\"urn:service\"><P1>V1</P1><P2>V2</P2></u:DoWork>"));
        }

        [Test]
        public void CreateSoapEnvelopeBody_WithoutParameters_UsesSelfClosingTag()
        {
            var body = SoapClient.CreateSoapEnvelopeBody("urn:service", "DoWork");

            Assert.That(body, Is.EqualTo("<u:DoWork xmlns:u=\"urn:service\" />"));
        }

        [Test]
        public void ExtractSoapResponseContent_ReturnsTextBetweenTags()
        {
            var result = SoapClient.ExtractSoapResponseContent("<a><Result>42</Result></a>", "<Result>", "</Result>");
            Assert.That(result, Is.EqualTo("42"));
        }

        [Test]
        public void ExtractSoapResponseContent_ReturnsEmpty_WhenResponseIsNull()
        {
            Assert.That(SoapClient.ExtractSoapResponseContent(null, "<Result>", "</Result>"), Is.EqualTo(String.Empty));
        }

        [Test]
        public void ExtractSoapResponseContent_ReturnsEmpty_WhenStartTagIsNull()
        {
            Assert.That(SoapClient.ExtractSoapResponseContent("<a/>", null, "</Result>"), Is.EqualTo(String.Empty));
        }

        [Test]
        public void ExtractSoapResponseContent_ReturnsEmpty_WhenStartTagMissing()
        {
            Assert.That(SoapClient.ExtractSoapResponseContent("<a/>", "<Result>", "</Result>"), Is.EqualTo(String.Empty));
        }

        [Test]
        public void ExtractSoapResponseContent_ReturnsEmpty_WhenEndTagMissing()
        {
            Assert.That(SoapClient.ExtractSoapResponseContent("<Result>42", "<Result>", "</Result>"), Is.EqualTo(String.Empty));
        }

        [Test]
        public void InstanceSendRequest_PostsBodyAndReturnsFullResponse()
        {
            using (var server = new FakeHttpServer())
            {
                var serverTask = Task.Run(() => server.HandleOneRequest("<response>ok</response>"));

                var soapClient = new SoapClient();
                var result = soapClient.SendRequest(server.BaseUri, "GetInfo#urn:test", "<request/>");

                Assert.That(serverTask.Wait(5000), Is.True);
                Assert.That(result, Is.EqualTo("<response>ok</response>"));
                // StreamWriter(stream, Encoding.UTF8) writes a UTF-8 BOM before the body.
                Assert.That(server.LastRequestBody, Is.EqualTo("﻿<request/>"));
                Assert.That(server.LastRequestHeaders, Does.Contain("SOAPAction: GetInfo#urn:test"));
            }
        }

        [Test]
        public void InstanceSendRequest_WithCustomHeaders_IncludesThemInTheRequest()
        {
            using (var server = new FakeHttpServer())
            {
                var serverTask = Task.Run(() => server.HandleOneRequest("<response/>"));

                var soapClient = new SoapClient();
                _ = soapClient.SendRequest(server.BaseUri, "GetInfo#urn:test", "<request/>", new Dictionary<string, string> { ["X-Custom"] = "value1" });

                Assert.That(serverTask.Wait(5000), Is.True);
                Assert.That(server.LastRequestHeaders, Does.Contain("X-Custom: value1"));
            }
        }

        [Test]
        public void InstanceSendRequest_ThrowsArgumentNullException_WhenUriIsNull()
        {
            var soapClient = new SoapClient();
            _ = Assert.Throws<ArgumentNullException>((TestDelegate)(() => soapClient.SendRequest(null, "action", "<request/>")));
        }

        [Test]
        public async Task SendRequestAsync_PostsBodyAndReturnsFullResponse()
        {
            using (var server = new FakeHttpServer())
            {
                var serverTask = Task.Run(() => server.HandleOneRequest("<response>async-ok</response>"));

                var soapClient = new SoapClient();
                var result = await soapClient.SendRequestAsync(server.BaseUri, "GetInfo#urn:test", "<request/>");

                Assert.That(serverTask.Wait(5000), Is.True);
                Assert.That(result, Is.EqualTo("<response>async-ok</response>"));
                // StreamWriter(stream, Encoding.UTF8) writes a UTF-8 BOM before the body.
                Assert.That(server.LastRequestBody, Is.EqualTo("﻿<request/>"));
            }
        }

        [Test]
        public void SendRequestAsync_ThrowsArgumentNullException_WhenUriIsNull()
        {
            var soapClient = new SoapClient();
            Assert.ThrowsAsync<ArgumentNullException>((AsyncTestDelegate)(() => soapClient.SendRequestAsync(null, "action", "<request/>")));
        }

        [Test]
        public void StaticSendRequest_ExtractsResultTagContent()
        {
            using (var server = new FakeHttpServer())
            {
                var serverTask = Task.Run(() => server.HandleOneRequest("<r><MyResult>hello</MyResult></r>"));

                var result = SoapClient.SendRequest(server.BaseUri, "GetInfo", "urn:test", "MyResult");

                Assert.That(serverTask.Wait(5000), Is.True);
                Assert.That(result, Is.EqualTo("hello"));
            }
        }

        [Test]
        public void StaticSendRequest_ReturnsFullResponse_WhenResultTagNameIsEmpty()
        {
            using (var server = new FakeHttpServer())
            {
                var serverTask = Task.Run(() => server.HandleOneRequest("<r>raw</r>"));

                var result = SoapClient.SendRequest(server.BaseUri, "GetInfo", "urn:test", String.Empty);

                Assert.That(serverTask.Wait(5000), Is.True);
                Assert.That(result, Is.EqualTo("<r>raw</r>"));
            }
        }

        [Test]
        public void StaticSendRequest_ReturnsEmpty_WhenResultTagNameIsNull()
        {
            using (var server = new FakeHttpServer())
            {
                var serverTask = Task.Run(() => server.HandleOneRequest("<r>raw</r>"));

                var result = SoapClient.SendRequest(server.BaseUri, "GetInfo", "urn:test", null);

                Assert.That(serverTask.Wait(5000), Is.True);
                Assert.That(result, Is.EqualTo(String.Empty));
            }
        }

        [Test]
        public void ExecuteFunction_WithParameters_ExtractsResultTag()
        {
            using (var server = new FakeHttpServer())
            {
                var serverTask = Task.Run(() => server.HandleOneRequest("<r><Out>value</Out></r>"));

                var result = SoapClient.ExecuteFunction(
                    server.BaseUri,
                    "urn:service",
                    "DoWork",
                    "Out",
                    5000,
                    new SoapParameter { Name = "In", Value = "1" });

                Assert.That(serverTask.Wait(5000), Is.True);
                Assert.That(result, Is.EqualTo("value"));
                Assert.That(server.LastRequestBody, Does.Contain("<In>1</In>"));
            }
        }

        [Test]
        public void ExecuteFunction_WithoutParameters_UsesSelfClosingElement()
        {
            using (var server = new FakeHttpServer())
            {
                var serverTask = Task.Run(() => server.HandleOneRequest("<r/>"));

                var result = SoapClient.ExecuteFunction(server.BaseUri, "urn:service", "DoWork", null);

                Assert.That(serverTask.Wait(5000), Is.True);
                Assert.That(result, Is.Null);
                Assert.That(server.LastRequestBody, Does.Contain("<u:DoWork xmlns:u=\"urn:service\" />"));
            }
        }

        [Test]
        public void ExecuteFunction_ThrowsArgumentNullException_WhenUriIsNull()
        {
            _ = Assert.Throws<ArgumentNullException>((TestDelegate)(() => SoapClient.ExecuteFunction(null, "urn:service", "DoWork", null)));
        }

        [Test]
        public void ExecuteFunction_ThrowsArgumentNullException_WhenServiceIdIsBlank()
        {
            _ = Assert.Throws<ArgumentNullException>((TestDelegate)(() => SoapClient.ExecuteFunction(new Uri("http://127.0.0.1/"), " ", "DoWork", null)));
        }

        [Test]
        public void ExecuteFunction_ThrowsArgumentNullException_WhenFunctionIsBlank()
        {
            _ = Assert.Throws<ArgumentNullException>((TestDelegate)(() => SoapClient.ExecuteFunction(new Uri("http://127.0.0.1/"), "urn:service", " ", null)));
        }
    }
}
