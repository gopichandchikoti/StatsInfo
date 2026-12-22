using System.Security.Cryptography;
using System.Text;

namespace StatsInfo.Helpers;

/// <summary>
/// Lets one copy run per settings file. Two copies would overwrite each other's settings and fight over hotkeys.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly EventWaitHandle? _signal;
    private RegisteredWaitHandle? _wait;
    public bool IsFirst { get; }

    public SingleInstance(string settingsPath)
    {
        byte[] id = SHA256.HashData(Encoding.UTF8.GetBytes(settingsPath.ToUpperInvariant()));
        try
        {
            _signal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\StatsInfo-{Convert.ToHexString(id)}",
                out bool created);
            IsFirst = created;
            if (!created) _signal.Set();
        }
        catch (UnauthorizedAccessException) { /* The running copy is elevated, so it cannot be signalled. */ }
    }

    public void OnAnotherLaunch(Action show) => _wait = _signal == null ? null
        : ThreadPool.RegisterWaitForSingleObject(_signal, (_, _) => show(), null, Timeout.Infinite, false);

    public void Dispose()
    {
        _wait?.Unregister(null);
        _signal?.Dispose();
    }
}
