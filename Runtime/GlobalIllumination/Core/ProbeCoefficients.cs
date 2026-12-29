using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    // One probe's RGB zero-order and first-order coefficients (SphericalBasis conventions).
    public struct ProbeCoefficients
    {
        public Vector3 zeroOrder;
        public Vector3 firstOrderRed;
        public Vector3 firstOrderGreen;
        public Vector3 firstOrderBlue;

        // E(n)/pi per channel.
        public Vector3 EvaluateIrradianceOverPi(Vector3 normal) => new Vector3(
            SphericalBasis.IrradianceOverPi(zeroOrder.X, firstOrderRed, normal),
            SphericalBasis.IrradianceOverPi(zeroOrder.Y, firstOrderGreen, normal),
            SphericalBasis.IrradianceOverPi(zeroOrder.Z, firstOrderBlue, normal));
    }
}
