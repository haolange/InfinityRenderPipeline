using Unity.Pipeline.Commands;
using InfinityTech.Rendering.ShaderComposition.Editor;

namespace InfinityTech.Rendering.Editor.Cli
{
    public static class ShaderCompositionCommands
    {
        [CliCommand("infinity_composition_snapshots", "Rewrite the package's composition snapshots (Tests/Editor/ShaderComposition/Snapshots~) from every .infinityshader. Does not save assets.")]
        public static string WriteSnapshots()
        {
            return ShaderCompositionMenus.WriteSnapshots();
        }
    }
}
