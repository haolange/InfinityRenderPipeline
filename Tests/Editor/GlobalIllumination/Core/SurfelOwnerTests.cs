using System.Collections.Generic;
using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class SurfelOwnerTests
    {
        [Test]
        public void Owner_FitsTheRecordsFieldAndIsNeverNone()
        {
            for (ulong id = 1; id < 20000; ++id)
            {
                uint owner = SurfelOwner.Of(id << 7, (int)(id % 5));
                Assert.Less(owner, SurfelOwner.None);
                Assert.AreEqual(owner, owner & SurfelRecord.OwnerMask);
            }
            Assert.AreEqual(SurfelOwner.None, SurfelOwner.Of(0ul, 3));
        }

        // Entity IDs of one scene are close together, and submeshes count from 0: both must spread. 20,000 owners in 16 million
        // values share about twelve by chance.
        [Test]
        public void Owner_SeparatesNeighbouringRenderersAndSubmeshes()
        {
            var seen = new HashSet<uint>();
            int shared = 0;
            for (ulong id = 1; id <= 5000; ++id)
            {
                for (int submesh = 0; submesh < 4; ++submesh)
                {
                    shared += seen.Add(SurfelOwner.Of(0x1_0000_0000ul + id * 2ul, submesh)) ? 0 : 1;
                }
            }
            Assert.Less(shared, 40);
        }
    }
}
