namespace TenonAdmin.Services;

internal static class FileDeleteProtection
{
    internal static async Task<bool> IsProtectedAsync(
        IEnumerable<IFileAccessGuard> guards, SysFile file, long? actorUserId, CancellationToken cancellationToken)
    {
        foreach (var guard in guards)
        {
            if (await guard.IsProtectedFromDeleteAsync(file, actorUserId, cancellationToken)) return true;
        }

        return false;
    }
}
