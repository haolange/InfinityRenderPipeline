using System;
using System.Runtime.InteropServices;
using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class PayloadReaderTests
    {
        private static byte[] Payload(uint magic, uint formatVersion, uint sectionOffset, uint sectionLength)
        {
            int headerSize = Marshal.SizeOf<PayloadHeader>();
            var bytes = new byte[256];
            var header = new PayloadHeader { magic = magic, formatVersion = formatVersion, sectionCount = 1, pageCount = 1 };
            MemoryMarshal.Cast<byte, PayloadHeader>(bytes.AsSpan(0, headerSize))[0] = header;
            var entry = new PayloadSectionEntry { section = (uint)EPayloadSection.Dependencies, offset = sectionOffset, length = sectionLength, elementSize = 4 };
            MemoryMarshal.Cast<byte, PayloadSectionEntry>(bytes.AsSpan(headerSize, Marshal.SizeOf<PayloadSectionEntry>()))[0] = entry;
            for (int i = 0; i < sectionLength / 4 && sectionOffset + 4 * i + 4 <= bytes.Length; ++i)
            {
                MemoryMarshal.Cast<byte, uint>(bytes.AsSpan((int)sectionOffset + 4 * i, 4))[0] = (uint)(i + 100);
            }
            return bytes;
        }

        [Test]
        public void Sections_MapWithoutCopying()
        {
            byte[] bytes = Payload(PayloadFormat.Magic, PayloadFormat.FormatVersion, 64, 12);
            var reader = new PayloadReader(bytes);
            Assert.IsTrue(reader.Has(EPayloadSection.Dependencies));
            Assert.IsFalse(reader.Has(EPayloadSection.Surfels));
            ReadOnlySpan<uint> dependencies = reader.Read<uint>(EPayloadSection.Dependencies);
            Assert.AreEqual(3, dependencies.Length);
            Assert.AreEqual(102u, dependencies[2]);
            bytes[64] = 7;
            Assert.AreEqual(7u, reader.Read<uint>(EPayloadSection.Dependencies)[0], "The span aliases the payload.");
        }

        [Test]
        public void InvalidPayloads_AreRejectedOnce()
        {
            Assert.Throws<InvalidOperationException>(() => new PayloadReader(Payload(0x12345678u, PayloadFormat.FormatVersion, 64, 12)));
            Assert.Throws<InvalidOperationException>(() => new PayloadReader(Payload(PayloadFormat.Magic, PayloadFormat.FormatVersion + 1, 64, 12)));
            Assert.Throws<InvalidOperationException>(() => new PayloadReader(Payload(PayloadFormat.Magic, PayloadFormat.FormatVersion, 72, 12)), "Misaligned.");
            Assert.Throws<InvalidOperationException>(() => new PayloadReader(Payload(PayloadFormat.Magic, PayloadFormat.FormatVersion, 64, 512)), "Out of bounds.");
            Assert.Throws<InvalidOperationException>(() => new PayloadReader(new byte[8]));
        }

        [Test]
        public void WrongElementType_IsRejected()
        {
            byte[] bytes = Payload(PayloadFormat.Magic, PayloadFormat.FormatVersion, 64, 12);
            bool threw = false;
            try
            {
                new PayloadReader(bytes).Read<ulong>(EPayloadSection.Dependencies);
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }
            Assert.IsTrue(threw);
        }
    }
}
