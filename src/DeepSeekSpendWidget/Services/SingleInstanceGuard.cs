using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace DeepSeekSpendWidget.Services;

internal sealed class SingleInstanceGuard : IDisposable
{
    private Mutex? _mutex;

    private SingleInstanceGuard(Mutex mutex)
    {
        _mutex = mutex;
    }

    internal static string ApplicationInstanceName =>
        $"DeepSeekSpendWidget.{GetCurrentUserHash()}";

    internal static bool TryAcquire(
        string instanceName,
        out SingleInstanceGuard? guard)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceName);
        if (instanceName.IndexOfAny(['\\', '/']) >= 0)
            throw new ArgumentException("The instance name contains invalid characters.", nameof(instanceName));

        Mutex? mutex = null;
        try
        {
            mutex = new Mutex(
                initiallyOwned: true,
                name: $"Local\\{instanceName}",
                createdNew: out var createdNew);
            if (!createdNew)
            {
                mutex.Dispose();
                guard = null;
                return false;
            }

            guard = new SingleInstanceGuard(mutex);
            return true;
        }
        catch
        {
            mutex?.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        var mutex = Interlocked.Exchange(ref _mutex, null);
        if (mutex is null)
            return;

        try
        {
            mutex.ReleaseMutex();
        }
        finally
        {
            mutex.Dispose();
        }
    }

    private static string GetCurrentUserHash()
    {
        using var currentIdentity = WindowsIdentity.GetCurrent();
        var identity = currentIdentity.User?.Value;
        var userIdentity = string.IsNullOrWhiteSpace(identity)
            ? Environment.UserName
            : identity;
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(userIdentity));
        return Convert.ToHexString(bytes.AsSpan(0, 12));
    }
}
