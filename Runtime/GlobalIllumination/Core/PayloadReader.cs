using System;
using System.Runtime.InteropServices;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// Maps the sections of a cooked payload without copying. The constructor validates the header and every section bound
    /// once (R8); readers then trust the spans. The payload memory belongs to the caller and must outlive the reader.
    /// </summary>
    public readonly ref struct PayloadReader
    {
        private readonly ReadOnlySpan<byte> m_Payload;
        private readonly ReadOnlySpan<PayloadSectionEntry> m_Sections;
        public readonly PayloadHeader header;

        public PayloadReader(ReadOnlySpan<byte> payload)
        {
            int headerSize = Marshal.SizeOf<PayloadHeader>();
            if (payload.Length < headerSize)
            {
                throw new InvalidOperationException("The global illumination payload is shorter than its header.");
            }
            header = MemoryMarshal.Read<PayloadHeader>(payload);
            if (header.magic != PayloadFormat.Magic || header.formatVersion != PayloadFormat.FormatVersion)
            {
                throw new InvalidOperationException($"The global illumination payload has magic 0x{header.magic:X8} format {header.formatVersion}; expected 0x{PayloadFormat.Magic:X8} format {PayloadFormat.FormatVersion}. Bake the scene again.");
            }
            int entrySize = Marshal.SizeOf<PayloadSectionEntry>();
            long tableEnd = headerSize + (long)header.sectionCount * entrySize;
            if (tableEnd > payload.Length)
            {
                throw new InvalidOperationException("The global illumination payload's section table exceeds the payload.");
            }
            m_Sections = MemoryMarshal.Cast<byte, PayloadSectionEntry>(payload.Slice(headerSize, (int)(tableEnd - headerSize)));
            foreach (PayloadSectionEntry entry in m_Sections)
            {
                if (entry.offset % PayloadFormat.Alignment != 0 || (long)entry.offset + entry.length > payload.Length
                    || entry.elementSize == 0 || entry.length % entry.elementSize != 0)
                {
                    throw new InvalidOperationException($"The global illumination payload's section {(EPayloadSection)entry.section} is out of bounds or misaligned.");
                }
            }
            m_Payload = payload;
        }

        public bool Has(EPayloadSection section)
        {
            foreach (PayloadSectionEntry entry in m_Sections)
            {
                if (entry.section == (uint)section)
                {
                    return true;
                }
            }
            return false;
        }

        // The section as elements of T; an absent section throws.
        public ReadOnlySpan<T> Read<T>(EPayloadSection section) where T : struct
        {
            foreach (PayloadSectionEntry entry in m_Sections)
            {
                if (entry.section != (uint)section)
                {
                    continue;
                }
                if (entry.elementSize != Marshal.SizeOf<T>())
                {
                    throw new InvalidOperationException($"The global illumination payload's section {section} holds {entry.elementSize}-byte elements, not {typeof(T).Name}.");
                }
                return MemoryMarshal.Cast<byte, T>(m_Payload.Slice((int)entry.offset, (int)entry.length));
            }
            throw new InvalidOperationException($"The global illumination payload has no section {section}.");
        }
    }
}
