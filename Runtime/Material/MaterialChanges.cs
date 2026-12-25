using System.Collections.Generic;
using UnityEngine;

namespace InfinityTech.Rendering.MaterialPipeline
{
    /// <summary>
    /// The one source of material property changes for the pipeline's readers that keep what a material evaluates to
    /// (global illumination's surfel capture, the ray tracing instance records). The Editor notifies every published edit of
    /// a material asset; a script that changes a material at run time calls <see cref="Notify"/> the same way. Each change
    /// takes the next revision; a reader keeps its own cursor and reads the materials changed after it, so no reader consumes
    /// another's changes. Edit rate: a reader compares its cursor with <see cref="revision"/> before it reads.
    /// </summary>
    public static class MaterialChanges
    {
        private static readonly Dictionary<Material, int> s_Revisions = new Dictionary<Material, int>();
        private static readonly List<Material> s_Destroyed = new List<Material>();
        private static int s_Revision;

        /// <summary>The revision of the latest change.</summary>
        public static int revision => s_Revision;

        /// <summary>A material's properties changed: every reader that keeps what it evaluates to reads it again.</summary>
        public static void Notify(Material material)
        {
            if (material != null)
            {
                s_Revisions[material] = ++s_Revision;
            }
        }

        /// <summary>
        /// Adds the live materials changed after cursor to changed and moves cursor to the latest revision. A destroyed
        /// material leaves the log: no reader can read it again.
        /// </summary>
        internal static void Read(ref int cursor, HashSet<Material> changed)
        {
            foreach (KeyValuePair<Material, int> pair in s_Revisions)
            {
                if (pair.Key == null)
                {
                    s_Destroyed.Add(pair.Key);
                }
                else if (pair.Value > cursor)
                {
                    changed.Add(pair.Key);
                }
            }
            foreach (Material material in s_Destroyed)
            {
                s_Revisions.Remove(material);
            }
            s_Destroyed.Clear();
            cursor = s_Revision;
        }
    }
}
