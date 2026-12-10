using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class LightVisibilityHashTests
    {
        static ulong Hash(float x, float range, bool castShadows, uint cullingMask)
        {
            LightVisibilityHash hash = LightVisibilityHash.Start();
            hash.Add(x);
            hash.Add(range);
            hash.Add(castShadows);
            hash.Add(cullingMask);
            return hash.value;
        }

        [Test]
        public void SameInputs_SameHash_AnyChange_NewHash()
        {
            ulong reference = Hash(1.0f, 10.0f, true, ~0u);
            Assert.AreEqual(reference, Hash(1.0f, 10.0f, true, ~0u));
            Assert.AreNotEqual(reference, Hash(1.0001f, 10.0f, true, ~0u));
            Assert.AreNotEqual(reference, Hash(1.0f, 10.5f, true, ~0u));
            Assert.AreNotEqual(reference, Hash(1.0f, 10.0f, false, ~0u));
            Assert.AreNotEqual(reference, Hash(1.0f, 10.0f, true, 1u));
            Assert.AreNotEqual(LightVisibilityHash.Start().value, reference);
        }
    }
}
