using UnityEditor;

namespace InfinityTech.Rendering.Editor
{
    public sealed class InfinityShaderGraphUnlitGUI : ShaderGUI
    {
        public override void OnGUI(MaterialEditor materialEditor, MaterialProperty[] properties)
        {
            materialEditor.PropertiesDefaultGUI(properties);
            InfinityMaterialGUI.DrawTranslucentResolution(materialEditor);
        }
    }
}
