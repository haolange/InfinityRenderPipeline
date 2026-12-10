using UnityEngine;

namespace InfinityTech.Core
{
    /// <summary>
    /// Where one view of the world looks from: the entity id of a Game or Scene view camera and its position. Frame-scope
    /// readers that follow the viewer (resident data around the cameras) read these, never a camera.
    /// </summary>
    public readonly struct ViewInterestPoint
    {
        public readonly ulong viewId;
        public readonly Vector3 position;

        public ViewInterestPoint(ulong viewId, Vector3 position)
        {
            this.viewId = viewId;
            this.position = position;
        }
    }
}
