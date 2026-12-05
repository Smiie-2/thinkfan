using Avalonia.Controls;

namespace ThinkFan.App.Views;

public partial class AutomationView : UserControl, IThinkFanView
{
    public AutomationView()
    {
        InitializeComponent();
    }

    public void Detach() { }
}
