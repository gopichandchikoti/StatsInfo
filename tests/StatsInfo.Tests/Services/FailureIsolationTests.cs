using System.IO;
using StatsInfo.Models;
using StatsInfo.Services;
using Xunit;

namespace StatsInfo.Tests.Services;

/// <summary>One bad reading, file or pause must not spoil data that is still good.</summary>
public sealed class FailureIsolationTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("statsinfo-").FullName;
    private string SettingsPath => Path.Combine(_directory, "settings.json");
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SettingsThatCannotBeRead_AreKeptWhenTheAppNextSaves()
    {
        File.WriteAllText(SettingsPath, "{ \"Theme\": \"Light\", broken");
        File.WriteAllText(SettingsPath + ".pre-v2.bak", "{}"); // Made by an earlier version, so not refreshed.
        var service = new SettingsService(SettingsPath);
        Assert.NotNull(service.LastError);
        service.SaveSettings(service.Settings);
        Assert.Contains(Directory.GetFiles(_directory), f => File.ReadAllText(f).Contains("broken"));
    }

    [Fact]
    public void SettingsHeldBrieflyByAnotherProgram_AreStillLoadedAtStartUp()
    {
        new SettingsService(SettingsPath).SaveSettings(new AppSettings { Theme = "Light" });
        var held = new FileStream(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None);
        // A thread of its own: a busy thread pool could hold the file longer than any backup tool would.
        var release = new Thread(() => { Thread.Sleep(120); held.Dispose(); });
        release.Start();
        var service = new SettingsService(SettingsPath);
        release.Join();
        Assert.Equal("Light", service.Settings.Theme);
    }

    [Fact]
    public async Task AMissingDisk_DoesNotHideFreeSpaceOnTheSelectedVolume()
    {
        using var source = new StorageMetricsSource();
        var settings = new AppSettings
        { DiskInstance = "99 Unplugged:", Volume = Path.GetPathRoot(Environment.SystemDirectory)! };
        var samples = await source.ReadAsync(settings,
            new HashSet<string> { "storage.capacity.free", "storage.read.rate" }, default);
        Assert.Equal(SampleQuality.Valid, samples.Single(s => s.Id == "storage.capacity.free").Quality);
        var rate = samples.Single(s => s.Id == "storage.read.rate");
        Assert.Equal(SampleQuality.Unavailable, rate.Quality);
        Assert.Contains("disk", rate.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AVolumeThatNoLongerExists_DoesNotStopDiskReadings()
    {
        using var source = new StorageMetricsSource();
        var samples = await source.ReadAsync(new AppSettings { Volume = "not a volume" },
            new HashSet<string> { "storage.capacity.free" }, default);
        Assert.Equal(SampleQuality.Unavailable, samples.Single(s => s.Id == "storage.capacity.free").Quality);
        Assert.Contains(samples, s => s.Id == "storage.health.status");
    }

    [Fact]
    public void ABatteryDriverThatRefusesDetails_LeavesTheOtherPowerReadings()
    {
        var details = PowerMetricsSource.BatteryDetails(true, (_, _) => throw new System.Management.ManagementException());
        Assert.Equal(["battery.discharge.rate", "battery.health"], details.Select(d => d.Id).Order());
        Assert.All(details, d => Assert.Equal(SampleQuality.Unavailable, d.Quality));
    }

    [Theory]
    [InlineData(1000, 30)] // Ordinary sampling still treats a long silence as sleep.
    [InlineData(60000, 120)] // The slowest allowed interval must still produce a rate.
    public void NetworkRates_WorkAtEveryAllowedInterval(int intervalMs, double expectedGap)
    {
        var settings = new AppSettings { CategoryIntervals = { ["Network"] = intervalMs } };
        double gap = NetworkMetricsSource.MaxGapSeconds(settings);
        Assert.Equal(expectedGap, gap);
        var delta = new CounterDelta();
        delta.Update("a", 0, 0, 100, gap);
        double interval = intervalMs / 1000.0;
        var rate = delta.Update("a", (long)(1000000 * interval), 0, 100 + interval, gap);
        Assert.Equal(8, rate!.Value.DownMbps, 3);
    }

    [Fact]
    public void AlertsDoNotCountTimeAsleepAsSustained()
    {
        var engine = new AlertEngine();
        var rule = new AlertRule { Enabled = true, SustainedSeconds = 15, CooldownSeconds = 60 };
        var busy = MetricSample.Number("cpu.usage.total", 95, "test");
        Assert.Null(engine.Evaluate(busy with { SampledAt = Start }, rule));
        var resumed = Start.AddHours(8);
        Assert.Null(engine.Evaluate(busy with { SampledAt = resumed }, rule));
        for (int second = 1; second < 15; second++)
            Assert.Null(engine.Evaluate(busy with { SampledAt = resumed.AddSeconds(second) }, rule));
        Assert.NotNull(engine.Evaluate(busy with { SampledAt = resumed.AddSeconds(15) }, rule));
    }

    [Fact]
    public void AWarningThatBecomesCritical_IsNotHeldBackByTheCooldown()
    {
        var engine = new AlertEngine();
        var rule = new AlertRule { Enabled = true, SustainedSeconds = 5, CooldownSeconds = 3600 };
        var sent = new List<string>();
        for (int second = 0; second < 40; second++)
        {
            var sample = MetricSample.Number("cpu.usage.total", second < 15 ? 92 : 99, "test") with
            { SampledAt = Start.AddSeconds(second) };
            if (engine.Evaluate(sample, rule) is { } alert) sent.Add(alert.Severity);
        }
        Assert.Equal(["Warning", "Critical"], sent);
    }

    [Fact]
    public void HistoryRestoredJustAfterMidnight_HasEachSampleOnce_InOrder()
    {
        var now = DateTimeOffset.UtcNow;
        var samples = Enumerable.Range(0, 30).Select(i => MetricSample.Number("cpu.usage.total", i, "test") with
        { SampledAt = now.AddSeconds(i - 30) }).ToArray();
        WriteHistory("history-2026-12-01.json", samples.Take(20));
        WriteHistory("history-2026-12-02.json", samples.Skip(5));
        var restored = Restore();
        Assert.Equal(samples.Select(s => s.SampledAt), restored.Select(s => s.SampledAt));
    }

    [Fact]
    public void ADamagedHistoryFile_DoesNotLoseTheOtherDay()
    {
        var recent = MetricSample.Number("cpu.usage.total", 42, "test");
        Directory.CreateDirectory(Path.Combine(_directory, "history"));
        File.WriteAllText(Path.Combine(_directory, "history", "history-2026-12-01.json"), "{ damaged");
        WriteHistory("history-2026-12-02.json", [recent]);
        Assert.Equal(42, Assert.Single(Restore()).Value);
    }

    [Fact]
    public async Task ClosingTheApp_WaitsForEachSourceToSaveAndRelease()
    {
        var source = new SavingSource();
        var runtime = new MetricRuntime(new SettingsService(SettingsPath), [source]);
        runtime.Start();
        await source.Reading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        runtime.Dispose();
        Assert.True(source.Disposed); // Windows may end the process as soon as Dispose returns.
    }

    [Theory]
    [InlineData("=HYPERLINK(\"http://example.test\")")]
    [InlineData("@SUM(1)")]
    [InlineData("+1")]
    [InlineData("-1")]
    public async Task ExportedProcessNames_CannotRunAsSpreadsheetFormulas(string name)
    {
        var history = new MetricHistory();
        history.Add(MetricSample.Number("process.top_cpu", -5, "test", name));
        string path = Path.Combine(_directory, "export.csv");
        await history.ExportAsync(path, false);
        string csv = File.ReadAllText(path);
        Assert.Contains("\"'" + name[0], csv);
        Assert.Contains("\"-5\"", csv); // Real negative numbers stay numbers.
    }

    private MetricSample[] Restore()
    {
        var history = new MetricHistory();
        new HistoryStore(SettingsPath).Restore(history, new AppSettings { PersistHistory = true });
        return history.Get("cpu.usage.total");
    }

    private void WriteHistory(string name, IEnumerable<MetricSample> samples)
    {
        Directory.CreateDirectory(Path.Combine(_directory, "history"));
        File.WriteAllText(Path.Combine(_directory, "history", name),
            System.Text.Json.JsonSerializer.Serialize(samples.ToArray()));
    }

    public void Dispose() => Directory.Delete(_directory, true);

    private sealed class SavingSource : IMetricSource
    {
        public readonly TaskCompletionSource Reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile bool Disposed;
        public string Category => "CPU";
        public IReadOnlyList<string> MetricIds => ["cpu.usage.total"];
        public async Task<IReadOnlyList<MetricSample>> ReadAsync(AppSettings settings, IReadOnlySet<string> requested,
            CancellationToken token)
        {
            Reading.TrySetResult();
            await Task.Delay(200, CancellationToken.None);
            return [];
        }
        public void Dispose() { Thread.Sleep(50); Disposed = true; }
    }
}
