using UnityEngine;

namespace InfinityTech.Rendering.Pipeline
{
    public abstract partial class InfinityRenderPipelineBase
    {
        private HDROutputSettings m_OwnedHdrOutput;
        private bool m_PreviousAutomaticHdrTonemapping;

        private void InheritHdrTonemappingOwnership(InfinityRenderPipelineBase previous)
        {
            if (previous == null || previous.m_OwnedHdrOutput == null)
            {
                return;
            }
            m_OwnedHdrOutput = previous.m_OwnedHdrOutput;
            m_PreviousAutomaticHdrTonemapping = previous.m_PreviousAutomaticHdrTonemapping;
            previous.m_OwnedHdrOutput = null;
        }

        private void UpdateHdrTonemapping()
        {
            if (m_Settings.outputMode != EOutputMode.HDR)
            {
                RestoreHdrTonemapping();
                return;
            }
            var state = OutputTransformUtility.ReadHdrOutput();
            if (!state.active || state.changeRequested)
            {
                return;
            }
            var output = HDROutputSettings.main;
            if (m_OwnedHdrOutput != output)
            {
                RestoreHdrTonemapping();
                m_OwnedHdrOutput = output;
                m_PreviousAutomaticHdrTonemapping = output.automaticHDRTonemapping;
            }
            output.automaticHDRTonemapping = false;
        }

        private void RestoreHdrTonemapping()
        {
            if (m_OwnedHdrOutput == null)
            {
                return;
            }
            if (m_OwnedHdrOutput.available)
            {
                m_OwnedHdrOutput.automaticHDRTonemapping = m_PreviousAutomaticHdrTonemapping;
            }
            m_OwnedHdrOutput = null;
        }
    }
}
