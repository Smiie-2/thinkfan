using Avalonia.Controls;

namespace ThinkFan.App.Views;

public partial class LogsView : UserControl, IThinkFanView
{
    public LogsView()
    {
        InitializeComponent();
        if (OperatingSystem.IsLinux())
        {
            EmptyLogNotice.Text = "Not implemented in this build — the ThinkFan service logs to the systemd journal (journalctl -u thinkfan).";
        }
    }

    public void Detach() { }
}
