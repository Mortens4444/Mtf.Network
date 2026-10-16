using Mtf.Network.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Mtf.Network.Models
{
    public class SnmpPacket
    {
        private const byte SnmpSequenceStart = 0x30;

        public byte[] RawPacket { get; private set; }

        private readonly string community;
        private readonly string oidString;
        private readonly SnmpMethod method;
        private readonly byte snmpVersion;
        private readonly uint packetId;
        private readonly byte errorStatus;
        private readonly byte errorIndex;

        // General constructor
        public SnmpPacket(string community, string oidString, SnmpMethod method, byte snmpVersion = 1, uint packetId = 1, byte errorStatus = 0, byte errorIndex = 0)
        {
            this.community = community ?? throw new ArgumentNullException(nameof(community));
            this.oidString = oidString ?? throw new ArgumentNullException(nameof(oidString));
            this.method = method;
            this.snmpVersion = snmpVersion;
            this.packetId = packetId;
            this.errorStatus = errorStatus;
            this.errorIndex = errorIndex;

            CreatePacket();
        }

        private void CreatePacket()
        {
            var oid = OidToByteArray(oidString);
            var communityBytes = Encoding.ASCII.GetBytes(community);

            // Message ::= SEQUENCE { version INTEGER, community OCTET STRING, PDU }
            // PDU ::= [method] { request-id, error-status, error-index, SEQUENCE OF SEQUENCE { name OID, value NULL } }
            var variableBinding = Tlv(SnmpSequenceStart, Tlv((byte)SnmpType.ObjectIdentifier, oid), Tlv((byte)SnmpType.Null));
            var pdu = Tlv((byte)method,
                Integer(packetId),
                Integer(errorStatus),
                Integer(errorIndex),
                Tlv(SnmpSequenceStart, variableBinding));

            RawPacket = Tlv(SnmpSequenceStart,
                Integer(snmpVersion),
                Tlv((byte)SnmpType.OctetString, communityBytes),
                pdu);
        }

        private static byte[] Integer(uint value)
        {
            // Minimal big-endian two's complement: a leading zero keeps values with the top bit set positive.
            var bytes = new List<byte>();
            do
            {
                bytes.Insert(0, (byte)value);
                value >>= 8;
            }
            while (value != 0);

            if ((bytes[0] & 0x80) != 0)
            {
                bytes.Insert(0, 0);
            }
            return Tlv((byte)SnmpType.Integer32, bytes.ToArray());
        }

        private static byte[] Tlv(byte type, params byte[][] values)
        {
            var value = values.SelectMany(v => v).ToArray();
            var result = new List<byte> { type };
            if (value.Length < 0x80)
            {
                result.Add((byte)value.Length);
            }
            else
            {
                var lengthBytes = new List<byte>();
                for (var length = value.Length; length > 0; length >>= 8)
                {
                    lengthBytes.Insert(0, (byte)length);
                }
                result.Add((byte)(0x80 | lengthBytes.Count));
                result.AddRange(lengthBytes);
            }
            result.AddRange(value);
            return result.ToArray();
        }

        public static byte[] OidToByteArray(string oidString)
        {
            if (String.IsNullOrWhiteSpace(oidString))
            {
                throw new ArgumentException("OID string cannot be null or empty.", nameof(oidString));
            }

            var oidParts = oidString.Split('.').Select(Int16.Parse).ToArray();
            if (oidParts.Length < 2)
            {
                throw new FormatException("OID string must contain at least two components.");
            }

            var oid = new List<byte>
            {
                // First two components are encoded as 40 * first + second
                (byte)((40 * oidParts[0]) + oidParts[1])
            };

            // Encode the rest of the OID
            for (var i = 2; i < oidParts.Length; i++)
            {
                var value = oidParts[i];

                if (value < 0)
                {
                    throw new FormatException("OID components must be non-negative.");
                }

                // Encode the value using base 128 (7-bit encoding)
                var encoded = new Stack<byte>();
                encoded.Push((byte)(value & 0x7F)); // First byte (LSB) without continuation bit

                while ((value >>= 7) > 0)
                {
                    encoded.Push((byte)((value & 0x7F) | 0x80)); // Set continuation bit
                }

                oid.AddRange(encoded);
            }

            return oid.ToArray();
        }
    }
}
