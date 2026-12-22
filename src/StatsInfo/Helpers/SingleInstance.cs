using System.Security.Cryptography;
using System.Text;

namespace StatsInfo.Helpers;

/// <summary>
/// Lets one copy run per settings file. Two copies would overwrite each other's settings and fight over hotkeys.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    // Kept apart from the signal: a registered wait holds its handle for a moment after it is cancelled, and an app
    // restarted in that moment would take the closed copy for a running one.
    private readonly EventWaitHandle? _running;
    private readonly EventWaitHandle? _signal;
    private RegisteredWaitHandle? _wait;
    public bool IsFirst { get; }

    public SingleInstance(string settingsPath)
    {
        byte[] id = SHA256.HashData(Encoding.UTF8.GetBytes(settingsPath.ToUpperInvariant()));
        string name = $@"Local\StatsInfo-{Convert.ToHexString(id)}";
        try
        {
            _running = new EventWaitHandle(false, EventResetMode.ManualReset, name + "-running", out bool created);
            _signal = new EventWaitHandle(false, EventResetMode.AutoReset, name);
            IsFirst = created;
            if (created) return;
            _running.Dispose(); // Only the running copy may keep the marker alive.
            _signal.Set();
        }
        catch (UnauthorizedAccessException) { /* The running copy is elevated, so it cannot be signalled. */ }
    }

    public void OnAnotherLaunch(Action show) => _wait = _signal == null ? null
        : ThreadPool.RegisterWaitForSingleObject(_signal, (_, _) => show(), null, Timeout.Infinite, false);

    public void Dispose()
    {
        _wait?.Unregister(null);
        _signal?.Dispose();
        _running?.Dispose();
    }
}
