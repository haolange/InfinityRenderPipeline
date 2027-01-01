namespace InfinityTech.Rendering.GPUResource
{
    internal enum EFrameOutcome
    {
        Failed,
        Replay,
        Committed
    }

    // An owner of GPU state that a frame writes speculatively. Its owner registers it once and drives every owner in
    // one order: BeginFrame; GraphFailed when a camera graph or the frame-scope graph throws; CommitFrame when the frame's
    // submission succeeded outside replay, RollbackPending otherwise; FlushRetired once the submission's reuse fence is known.
    internal interface IFrameTransaction
    {
        void BeginFrame();
        // A camera graph or the frame-scope graph failed. queueUncertain: a queue submission failed, so work accepted before
        // the failure may still write.
        void GraphFailed(bool queueUncertain);
        void CommitFrame();
        void RollbackPending();
        void FlushRetired(ResourceReuseFence fence);
    }
}
