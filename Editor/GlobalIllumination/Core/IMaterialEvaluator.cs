using System.Collections.Generic;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// The materials of a bake at its surfels: replaces each surfel's albedo (diffuse reflectance) and emission, which surfel
    /// generation wrote as the material constants, with the material evaluated at the surfel's capture record (texture
    /// coordinate, footprint, vertex color). A surfel the evaluator cannot evaluate keeps its constants. The Editor renders
    /// the runtime capture pass (GlobalIlluminationMaterialEvaluator); a test may leave the constants.
    /// </summary>
    public interface IMaterialEvaluator
    {
        void Evaluate(List<BakePage> pages);
    }
}
