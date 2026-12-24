// The scene's animated objects: the shared code is in the core package
// (VirtueCore.SceneLoading.EventLoaderBase). The scene keeps this script, so
// its serialized fields and button calls are the base's. Desktop adds the
// timing its DEV video recorder (StoreShotsDev) sets.
public class EventLoader : VirtueCore.SceneLoading.EventLoaderBase
{
    // For StoreShotsDev's video (DEV builds): a speed and time before to use
    // in place of the file's and the slider's. Negative: not set.
    [System.NonSerialized] public float videoSpeed = -1f;
    [System.NonSerialized] public float videoBefore = -1f;

    protected override void OverridePlayback(ref float playSpeed, ref float timeBefore)
    {
        if (videoSpeed >= 0f) playSpeed = videoSpeed;
        if (videoBefore >= 0f) timeBefore = videoBefore;
    }
}
