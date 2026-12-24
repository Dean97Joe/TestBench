using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace TestPlatform;

public partial class StationView : UserControl
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    readonly Stopwatch watch = new();
    int uutPassed, uutFailed, expectedRows = 1;

    public sealed record PanelRow(int No, string Step, string Spec, string Value, string Unit, string Result);

    public StationView(int socket, string serial)
    {
        InitializeComponent();
        int idx = socket + 1;
        Number.Text = $"UUT{idx}";
        PassedLabel.Text = $"Passed{idx}";
        FailedLabel.Text = $"Failed{idx}";
        TotalLabel.Text = $"Total{idx}";
        ListHeader.Text = $"UUT{idx}_Result_List";
        Serial.Text = serial;
        if (AppMode.CanControlStation)
        {
            ControlBar.Visibility = Visibility.Visible;
            Serial.IsReadOnly = false;
        }
        timer.Tick += (_, _) => ElapsedTime.Text = watch.Elapsed.TotalSeconds.ToString("F2", CultureInfo.InvariantCulture);
    }

    internal void BeginRun(string serial, int expectedVisibleSteps)
    {
        Serial.Text = serial;
        Log.Items.Clear();
        expectedRows = Math.Max(1, expectedVisibleSteps);
        Progress.Value = 0;
        ProgressText.Text = "0%";
        watch.Restart();
        ElapsedTime.Text = "0.00";
        timer.Start();
        SetVisual("TEST", "#1E78D6", Brushes.White, "Current station Testing...", true);
    }

    internal void FinishRun(StepStatus status)
    {
        timer.Stop();
        watch.Stop();
        ElapsedTime.Text = watch.Elapsed.TotalSeconds.ToString("F2", CultureInfo.InvariantCulture);
        Progress.Value = 100;
        ProgressText.Text = "100%";

        if (status == StepStatus.Passed)
        {
            uutPassed++;
            SetVisual("PASS", "#29E029", Brushes.Black, "Current station Test OK!", false);
        }
        else
        {
            uutFailed++;
            var badge = status == StepStatus.Terminated ? "STOP" : status == StepStatus.Error ? "ERR" : "FAIL";
            SetVisual(badge, "#FF1A1A", Brushes.Black, "Current station Test NG!", false);
        }
        int total = uutPassed + uutFailed;
        PassedCount.Text = uutPassed.ToString();
        FailedCount.Text = uutFailed.ToString();
        TotalCount.Text = total.ToString();
        FpyText.Text = total == 0 ? "0.00%" : ((double)uutPassed * 100.0 / total).ToString("F2", CultureInfo.InvariantCulture) + "%";
    }

    void SetVisual(string badgeText, string hexColor, Brush fg, string bannerMsg, bool busy)
    {
        var brush = (Brush)new BrushConverter().ConvertFromString(hexColor)!;
        State.Text = badgeText;
        State.Foreground = fg;
        ResultBadge.Background = brush;
        Banner.Background = brush;
        BannerText.Text = bannerMsg;
        BannerText.Foreground = fg;
        Stop.IsEnabled = busy;
        Start.IsEnabled = !busy;
    }

    internal void Append(TestEvent row)
    {
        if (!string.IsNullOrWhiteSpace(row.Serial) && Serial.Text != row.Serial)
            Serial.Text = row.Serial;
        if (row.Section == "Summary" || !row.ShowInRunPanel) return;

        string val = row.Value.HasValue ? row.Value.Value.ToString("G", CultureInfo.InvariantCulture) : "";
        var item = new PanelRow(Log.Items.Count + 1, row.Name, row.Spec, val, row.Unit, row.Status);
        Log.Items.Add(item);
        if (Log.Items.Count > 500) Log.Items.RemoveAt(0);
        Log.ScrollIntoView(item);

        int pct = Math.Min(99, (int)Math.Round(Log.Items.Count * 100.0 / expectedRows));
        Progress.Value = pct;
        ProgressText.Text = $"{pct}%";
    }
}
