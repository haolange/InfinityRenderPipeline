using System.Collections.Generic;

namespace InfinityTech.Rendering.ShaderComposition.Tests
{
    // Composition sources held in memory, keyed by asset path.
    internal sealed class MemorySourceProvider : ICompositionSourceProvider
    {
        private readonly Dictionary<string, string> m_Files = new Dictionary<string, string>();

        internal MemorySourceProvider Add(string path, string text)
        {
            m_Files[path] = text;
            return this;
        }

        public bool TryRead(string path, out string text)
        {
            return m_Files.TryGetValue(path, out text);
        }
    }
}
