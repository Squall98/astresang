using System;
using System.Text;

namespace Astresang.Server.Diagnostics
{
    /// <summary>
    /// Takes the session tokens out of the traffic log without taking anything else out.
    /// </summary>
    /// <remarks>
    /// The log carries every frame in both directions, and among them is the token the client got
    /// from HAAPI and hands over on connect. It is a live credential: whoever reads the file can
    /// resume that session as that account, and the file sits on disk in the clear for as long as
    /// the machine has room for it.
    ///
    /// Blanking whole frames was the obvious fix and the wrong one -- this log is the tool the
    /// protocol gets read with, and a log you cannot read is a log nobody keeps. So the redaction is
    /// exact instead of broad: <c>HaapiServer.GameTokenResponse</c> and <c>ControlApi</c> both mint
    /// tokens with <c>Guid.NewGuid().ToString("N")</c>, which is 32 hex characters and nothing else,
    /// and that shape does not occur anywhere else in this traffic. Sixteen of the 256 byte values
    /// are ASCII hex, so a run of 32 arriving by chance is one in 16^32; what shows up in practice
    /// is a token, every time.
    ///
    /// It happens on the <b>bytes</b>, before either line is rendered, and that is the part worth
    /// insisting on. Masking only the <c>Str:</c> line would have looked finished while leaving the
    /// token written out one ASCII byte at a time on the <c>Hex:</c> line right above it.
    ///
    /// Frame lengths, field numbers, wire types and every other byte come through untouched, so the
    /// log still answers the question it exists to answer.
    /// </remarks>
    public static class TrafficRedaction
    {
        /// <summary>Length of a <c>Guid.ToString("N")</c>, which is what a token is.</summary>
        public const int TokenLength = 32;

        /// <summary>What replaces each masked byte. ASCII, so it survives both renderings.</summary>
        public const byte Mask = (byte)'x';

        /// <summary>
        /// The messages that carry a code a player typed (étape D1b-123): the house's door and the
        /// account's PIN share the same window, hence the same three messages. A code is short and
        /// looks like nothing, so the mask above never saw it: everything after the type is masked.
        /// </summary>
        private static readonly string[] MessagesACode =
        {
            Ajouts.Maisons.ProtocoleMaisons.ChangerCode,
            Ajouts.Maisons.ProtocoleMaisons.UtiliserCode,
            Ajouts.Maisons.ProtocoleMaisons.CodeSaisi,
        };

        private static readonly byte[] TypePrefix = Encoding.ASCII.GetBytes(Astresang.Protocol.Op.Prefix);

        /// <summary>A masked copy when the frame's first type is one of <see cref="MessagesACode"/>, else null.</summary>
        private static byte[]? MasquerUnCode(byte[] data, int length)
        {
            int at = data.AsSpan(0, length).IndexOf(TypePrefix);
            if (at < 0) return null;

            int type = at + TypePrefix.Length;
            foreach (string message in MessagesACode)
            {
                int end = type + message.Length;
                if (end > length || Encoding.ASCII.GetString(data, type, message.Length) != message) continue;

                var masked = (byte[])data.Clone();
                for (int j = end; j < length; j++) masked[j] = Mask;
                return masked;
            }
            return null;
        }

        /// <summary>
        /// A frame of the client for the traffic log (étape D1b-123): when neither <c>Op</c> nor a route
        /// names its type, nobody knows what its texts are, so they are masked as in the samples of
        /// paquetes.db. Numbers, shape and length stay, which is what the protocol is read from.
        /// </summary>
        /// <param name="frame">The frame as it came, already through <see cref="Scrub"/>.</param>
        public static byte[] MasquerSiInconnu(byte[] frame, int length)
        {
            int at = frame.AsSpan(0, length).IndexOf(TypePrefix);
            if (at < 0) return frame;

            int start = at + TypePrefix.Length, end = start;
            while (end < length && char.IsAsciiLetterOrDigit((char)frame[end])) end++;
            string type = Encoding.ASCII.GetString(frame, start, end - start);
            if (TypesNommes.Value.Contains(type) || Ajouts.Commun.Aiguillage.Connait(type)) return frame;

            try
            {
                var envelope = Astresang.Protocol.Wire.Envelope.Read(frame.AsSpan(0, length).ToArray());
                if (envelope.Payload.Length == 0) return frame;

                int body = frame.AsSpan(end, length - end).IndexOf(envelope.Payload);
                if (body >= 0)
                {
                    var clean = (byte[])frame.Clone();
                    MasquerTextes(envelope.Payload).CopyTo(clean, end + body);
                    return clean;
                }
            }
            catch (Exception) { }

            // Not read as an envelope: everything after the type.
            var whole = (byte[])frame.Clone();
            Array.Fill(whole, Mask, end, length - end);
            return whole;
        }

        private static readonly Lazy<System.Collections.Generic.HashSet<string>> TypesNommes = new(() =>
        {
            var types = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            foreach (var field in typeof(Astresang.Protocol.Op).GetFields(
                         System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            {
                if (field.IsLiteral && field.GetRawConstantValue() is string value) types.Add(value);
            }
            return types;
        });

        /// <summary>
        /// A message nobody handles, fit to be kept as a sample (étape D1b-123): numbers and shape as
        /// they came, every text masked, because nobody knows what an unknown text is (a door code, a
        /// password…). Same length. What cannot be read as protobuf is masked whole.
        /// </summary>
        public static byte[] MasquerTextes(byte[] payload)
        {
            if (payload == null || payload.Length == 0) return Array.Empty<byte>();
            var clean = (byte[])payload.Clone();
            if (!MasquerLesChamps(clean, 0, clean.Length, 0)) Array.Fill(clean, Mask);
            return clean;
        }

        private const int Profondeur = 8;

        /// <summary>False when those bytes are not a message.</summary>
        private static bool MasquerLesChamps(byte[] b, int from, int to, int depth)
        {
            if (depth > Profondeur) return false;
            int p = from;
            while (p < to)
            {
                if (!LireVarint(b, ref p, to, out ulong tag) || (tag >> 3) == 0) return false;
                switch (tag & 7)
                {
                    case 0:
                        if (!LireVarint(b, ref p, to, out _)) return false;
                        break;
                    case 1:
                        if (to - p < 8) return false;
                        p += 8;
                        break;
                    case 5:
                        if (to - p < 4) return false;
                        p += 4;
                        break;
                    case 2:
                        if (!LireVarint(b, ref p, to, out ulong size) || size > (ulong)(to - p)) return false;
                        int start = p;
                        p += (int)size;
                        // All printable is a text, even when it also parses: "0101" is a valid message.
                        if (size > 0 && (ToutImprimable(b, start, p) || !MasquerLesChamps(b, start, p, depth + 1)))
                            Array.Fill(b, Mask, start, p - start);
                        break;
                    default:
                        return false;
                }
            }
            return true;
        }

        private static bool ToutImprimable(byte[] b, int from, int to)
        {
            for (int i = from; i < to; i++)
            {
                if (b[i] < 0x20 || b[i] == 0x7F) return false;
            }
            return true;
        }

        private static bool LireVarint(byte[] b, ref int p, int to, out ulong value)
        {
            value = 0;
            for (int shift = 0; shift < 64 && p < to; shift += 7)
            {
                byte next = b[p++];
                value |= (ulong)(next & 0x7F) << shift;
                if ((next & 0x80) == 0) return true;
            }
            return false;
        }

        private static bool IsHex(byte b)
            => (b >= '0' && b <= '9') || (b >= 'a' && b <= 'f') || (b >= 'A' && b <= 'F');

        /// <summary>
        /// A copy of the first <paramref name="length"/> bytes with every token-shaped run masked.
        /// </summary>
        /// <remarks>
        /// Returns the original array when there is nothing to mask, which is almost every frame:
        /// this runs twice per frame on the hot path and there is no reason to copy a combat packet
        /// so it can come out identical.
        /// </remarks>
        public static byte[] Scrub(byte[] data, int length)
        {
            if (data == null || length <= 0) return Array.Empty<byte>();
            if (length > data.Length) length = data.Length;

            byte[]? clean = MasquerUnCode(data, length);
            int run = 0;

            for (int i = 0; i <= length; i++)
            {
                bool hex = i < length && IsHex(data[i]);
                if (hex) { run++; continue; }

                if (run >= TokenLength)
                {
                    // The run ends at i, so it started at i - run. Copy lazily: most frames never
                    // get here and should not pay for an allocation.
                    clean ??= (byte[])data.Clone();
                    for (int j = i - run; j < i; j++) clean[j] = Mask;
                }

                run = 0;
            }

            return clean ?? data;
        }
    }
}
