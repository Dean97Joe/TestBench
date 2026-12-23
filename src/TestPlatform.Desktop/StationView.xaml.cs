using System.Windows.Controls;
using System.Windows.Media;

namespace TestPlatform;

public partial class StationView : UserControl
{
    public StationView(int socket, string serial)
    {
        InitializeComponent();
        Number.Text = $"工位 {socket + 1:00}";
        Serial.Text = serial;
    }

    internal void SetState(string text, Brush color, bool busy)
    {
        State.Text = text;
        State.Foreground = color;
        Stop.IsEnabled = busy;
        Start.IsEnabled = Serial.IsEnabled = !busy;
    }

    internal void Append(TestEvent row)
    {
        Log.Items.Add(row);
        if (Log.Items.Count > 500) Log.Items.RemoveAt(0);
        Log.ScrollIntoView(row);
    }
}
