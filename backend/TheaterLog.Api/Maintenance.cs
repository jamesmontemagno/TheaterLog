using Microsoft.Azure.Functions.Worker;

namespace TheaterLog;

public sealed class Maintenance(DirectoryService directory, DiaryService diary, MovieCacheMaintenance cache)
{
    [Function("PurgeDeletedIdentities")]
    public async Task Run([TimerTrigger("0 */5 * * * *")] TimerInfo timer)
    {
        await directory.CleanupDeletions();
        await diary.CleanupDeletedViewings();
        await cache.Cleanup();
    }
}
