using Microsoft.Azure.Functions.Worker;

namespace TheaterLog;

public sealed class Maintenance(DirectoryService directory)
{
    [Function("PurgeDeletedIdentities")]
    public Task Run([TimerTrigger("0 */5 * * * *")] TimerInfo timer) => directory.CleanupDeletions();
}
