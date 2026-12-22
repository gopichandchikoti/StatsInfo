using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using StatsInfo.Models;
using StatsInfo.Services;
using StatsInfo.ViewModels;
using StatsInfo.Views;
using Xunit;

namespace StatsInfo.Tests.Views;

[Collection("WPF UI")]
public class SettingsApplyTests
{
    [Fact]
    public void ChangingTheDefaultInterval_ChangesHowOftenReadingsAreTaken() => WithWindow((window, settings, runtime) =>
    {
        Open(window, "Sampling & Performance");
        Field(window, "Default update interval (ms; 500–10000)").Text = "5000";
        Apply(window);
        Assert.Equal(5, runtime.ExpectedIntervalSeconds("cpu.usage.total"));
        Assert.Equal("5000", Field(window, "CPU interval").Text);

        Field(window, "GPU interval").Text = "2000"; // A category the person sets keeps its own value.
        Apply(window);
        Field(window, "Default update interval (ms; 500–10000)").Text = "3000";
        Apply(window);
        Assert.Equal(3, runtime.ExpectedIntervalSeconds("cpu.usage.total"));
        Assert.Equal(2, runtime.ExpectedIntervalSeconds("gpu.usage.total"));
    });

    [Fact]
    public void ApplyingOneSetting_KeepsChangesMadeOutsideTheWindow() => WithWindow((window, settings, _) =>
    {
        // The overlay is dragged and monitoring is paused from the tray while Settings is open.
        var live = settings.Settings;
        live.Position = "Custom"; live.CustomX = 321; live.CustomY = 222; live.Paused = true;
        live.MonitorPositions["test"] = new() { X = 321, Y = 222 };
        settings.SaveSettings(live);

        Open(window, "Overlay & Appearance");
        Named<Slider>(window, "Font size").Value = 16;
        Apply(window);

        Assert.Equal(16, settings.Settings.FontSize);
        Assert.Equal("Custom", settings.Settings.Position);
        Assert.Equal(321, settings.Settings.CustomX);
        Assert.Equal(222, settings.Settings.MonitorPositions["test"].Y);
        Assert.True(settings.Settings.Paused);
    });

    [Fact]
    public void AnImpossibleAlertThreshold_IsRefused_InsteadOfClosingTheApp() => WithWindow((window, settings, _) =>
    {
        Open(window, "Alerts");
        Field(window, "Warning threshold").Text = "NaN";
        Apply(window);
        Assert.Contains(Descendants<TextBlock>(window), t => t.Text.Contains("finite numbers"));
        Assert.Null(settings.LastError);
    });

    [Fact]
    public void TypingAMetricLabel_IsNotInterruptedByTheOneSecondRefresh() => WithWindow((window, settings, runtime) =>
    {
        window.Activate();
        var label = Field(window, "Custom metric label");
        label.Focus();
        label.Text = "My proc";
        Assert.Same(label, FocusManager.GetFocusedElement(window));
        ((SettingsViewModel)window.DataContext).RefreshMetrics(runtime);
        window.UpdateLayout();
        Assert.Same(label, FocusManager.GetFocusedElement(window));
        Assert.True(label.IsDescendantOf(window));
        Assert.Equal("My proc", label.Text);
    });

    private static void WithWindow(Action<SettingsWindow, SettingsService, MetricRuntime> test) =>
        MainWindowSettingsTests.WpfTestHost.Run(() =>
        {
            string directory = Directory.CreateTempSubdirectory("statsinfo-").FullName;
            var settings = new SettingsService(Path.Combine(directory, "settings.json"));
            using var runtime = new MetricRuntime(settings, []);
            var window = new SettingsWindow(new SettingsViewModel(settings), runtime);
            try { window.Show(); window.UpdateLayout(); test(window, settings, runtime); }
            finally { window.Close(); Directory.Delete(directory, true); }
        });

    private static void Open(SettingsWindow window, string section)
    {
        var navigation = Descendants<TabControl>(window).First();
        navigation.SelectedItem = navigation.Items.OfType<TabItem>().Single(t => (string)t.Header == section);
        window.UpdateLayout();
    }
    private static void Apply(SettingsWindow window)
    {
        var button = Descendants<Button>(window).Single(b => "Apply settings".Equals(b.Content));
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
        window.UpdateLayout();
    }
    private static TextBox Field(SettingsWindow window, string name) => Named<TextBox>(window, name);
    private static T Named<T>(SettingsWindow window, string name) where T : DependencyObject =>
        Descendants<T>(window).First(c => AutomationProperties.GetName(c) == name);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed) yield return typed;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
}
