using Mtf.Network.Enums;
using Mtf.Network.EventArg;
using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Text;

namespace Mtf.Network
{
    /// <summary>
    /// RFC 3207 - 
    /// </summary>
    public class SmtpClient : Client
    {
        public int TimeOut { get; set; }

        private readonly object authLoginLock = new object();
        private Queue<string> pendingAuthLoginResponses;

        public SmtpClient(string serverHost, ushort listenerPort = 25)
            : base(serverHost, listenerPort, AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
        {
            DataArrived += SmtpClient_DataArrived;
        }

        public void Helo(string host) => Send($"HELO {host}\r\n");

        public void Ehlo(string host) => Send($"EHLO {host}\r\n");

        public void Data() => Send("DATA\r\n");

        public void Quit() => Send("QUIT\r\n");

        public void Reset() => Send("RSET\r\n");

        public void StartTls() => Send("STARTTLS\r\n");

        public void NoOperation() => Send("NOOP\r\n");

        public void Turn() => Send("TURN\r\n");

        public void Expanse(string listName) => Send($"EXPN {listName}\r\n");

        public void MailFrom(string senderEmailAddress) => Send($"MAIL FROM: <{senderEmailAddress}>\r\n");

        /// <summary>
        /// Starts a mail transaction and declares the message size (RFC 1870 SIZE parameter).
        /// </summary>
        public void MailFrom(string senderEmailAddress, ulong messageSize) => Send($"MAIL FROM: <{senderEmailAddress}> SIZE={messageSize}\r\n");

        [Obsolete("SIZE is not an SMTP command but a MAIL FROM parameter (RFC 1870); use MailFrom(senderEmailAddress, messageSize).")]
        public void CheckMessageSize(ulong messageSize) => Send($"SIZE={messageSize}\r\n");

        public void Verify(string emailAddress) => Send($"VRFY {emailAddress}\r\n");

        public void SendFrom(string senderEmailAddress) => Send($"SEND FROM: <{senderEmailAddress}>\r\n");

        public void SendOrMailFrom(string senderEmailAddress) => Send($"SOML FROM: <{senderEmailAddress}>\r\n");

        public void SamlFrom(string senderEmailAddress) => Send($"SAML FROM: <{senderEmailAddress}>\r\n");

        public void Authenticate(SmtpAuthenticationMechanism authenticationMechanism, string user, string password)
        {
            switch (authenticationMechanism)
            {
                case SmtpAuthenticationMechanism.Plain:
                    var plainAuthString = $"{user}\0{user}\0{password}";
                    var plainAuthBase64 = Convert.ToBase64String(Encoding.ASCII.GetBytes(plainAuthString));
                    Send($"AUTH PLAIN {plainAuthBase64}\r\n");
                    break;

                case SmtpAuthenticationMechanism.Login:
                    // The credentials may only be sent as answers to the server's 334 challenges (RFC 4954).
                    lock (authLoginLock)
                    {
                        pendingAuthLoginResponses = new Queue<string>(new[]
                        {
                            Convert.ToBase64String(Encoding.ASCII.GetBytes(user)),
                            Convert.ToBase64String(Encoding.ASCII.GetBytes(password))
                        });
                    }
                    Send("AUTH LOGIN\r\n");
                    break;

                case SmtpAuthenticationMechanism.CramMd5:
                    Send("AUTH CRAM-MD5\r\n");
                    // You would handle the challenge-response steps here
                    break;

                case SmtpAuthenticationMechanism.DigestMd5:
                    Send("AUTH DIGEST-MD5\r\n");
                    // Handle challenge-response steps here
                    break;

                case SmtpAuthenticationMechanism.XoAuth2:
                    Send($"AUTH XOAUTH2 {password}\r\n"); // Assuming password holds OAuth token
                    break;

                default:
                    throw new ArgumentException("Unsupported authentication mechanism.");
            }
        }

        private void SmtpClient_DataArrived(object sender, DataArrivedEventArgs e)
        {
            string response;
            lock (authLoginLock)
            {
                if (pendingAuthLoginResponses == null)
                {
                    return;
                }

                // Any reply other than a 334 challenge (success, failure, unsupported) ends the exchange.
                if (!Encoding.GetString(e.Data).StartsWith("334", StringComparison.Ordinal))
                {
                    pendingAuthLoginResponses = null;
                    return;
                }

                response = pendingAuthLoginResponses.Dequeue();
                if (pendingAuthLoginResponses.Count == 0)
                {
                    pendingAuthLoginResponses = null;
                }
            }
            Send($"{response}\r\n");
        }

        protected override void DisposeManagedResources()
        {
            Quit();
            base.DisposeManagedResources();
        }
    }
}