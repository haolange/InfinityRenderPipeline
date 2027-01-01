using System;
using System.Collections.Generic;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.RenderGraph
{
    // A group changes the parent for nested encoder stages until its using block ends.
    internal readonly struct RGStageGroup : IDisposable
    {
        private readonly RGProfiles m_Profiles;
        private readonly ProfilingSampler m_Parent;
        private readonly ProfilingScope m_Scope;

        internal RGStageGroup(RGProfiles profiles, CommandBuffer commands, ProfilingSampler label)
        {
            m_Profiles = profiles;
            m_Parent = profiles.current;
            ProfilingSampler sampler = profiles.Stage(label);
            m_Scope = new ProfilingScope(commands, sampler);
            profiles.current = sampler;
        }

        public void Dispose()
        {
            m_Profiles.current = m_Parent;
            m_Scope.Dispose();
        }
    }

    // The graph owns its finite vocabulary. A registration path has one native sampler across
    // frames, even when a feature is split into several execution ranges by the compiler.
    internal sealed class RGProfiles
    {
#if ENABLE_PROFILER
        private readonly Dictionary<(ProfilingSampler parent, ProfilingSampler label), ProfilingSampler> m_Paths = new();
#endif
        internal bool localLabels;
        internal Action<ProfilingSampler, ProfilingSampler> passRegistered;
        internal ProfilingSampler current;

        internal ProfilingSampler Resolve(ProfilingSampler parent, ProfilingSampler label, bool pass = false)
        {
#if ENABLE_PROFILER
            if (label == null)
            {
                return null;
            }
            var key = (parent, label);
            if (!m_Paths.TryGetValue(key, out ProfilingSampler sampler))
            {
                sampler = parent == null ? label : new ProfilingSampler(parent.name + "/" + label.name);
                m_Paths.Add(key, sampler);
                if (pass)
                {
                    passRegistered?.Invoke(label, sampler);
                }
            }
            return sampler;
#else
            return label;
#endif
        }

        internal ProfilingSampler Stage(ProfilingSampler label) => localLabels ? label : Resolve(current, label);
    }
}
