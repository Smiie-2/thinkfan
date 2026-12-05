using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using ThinkFan.App.Models;

namespace ThinkFan.App.Controls;

/// <summary>BIOS | Smart | Manual segmented control. Fires <see cref="ModeChanged"/>.</summary>
public partial class SegmentedModeSelector : UserControl
{
    private ControlMode _mode = ControlMode.Smart;
    private bool _suppress;

    public SegmentedModeSelector()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyVisualState();
    }

    /// <summary>Raised when the user picks a different segment.</summary>
    public event EventHandler<ControlMode>? ModeChanged;

    public ControlMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            _mode = value;
            ApplyVisualState();
        }
    }

    public void SetModeSilent(ControlMode mode)
    {
        _suppress = true;
        Mode = mode;
        _suppress = false;
    }

    public void SetEnabled(bool enabled)
    {
        IsEnabled = enabled;
        Opacity = enabled ? 1.0 : 0.55;
    }

    private void OnBiosClick(object? sender, RoutedEventArgs e) => Select(ControlMode.Bios);
    private void OnSmartClick(object? sender, RoutedEventArgs e) => Select(ControlMode.Smart);
    private void OnManualClick(object? sender, RoutedEventArgs e) => Select(ControlMode.Manual);

    private void Select(ControlMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        ApplyVisualState();
        if (!_suppress)
        {
            ModeChanged?.Invoke(this, mode);
        }
    }

    private void ApplyVisualState()
    {
        var selectedBg = App.GetBrush("TfAccentSoftBrush");
        var selectedFg = App.GetBrush("TfTextPrimaryBrush");
        var idleFg = App.GetBrush("TfTextSecondaryBrush");

        foreach (var (button, mode) in new[]
                 {
                     (BiosButton, ControlMode.Bios),
                     (SmartButton, ControlMode.Smart),
                     (ManualButton, ControlMode.Manual),
                 })
        {
            var isSelected = mode == _mode;
            button.Background = isSelected ? selectedBg : Brushes.Transparent;
            button.Foreground = isSelected ? selectedFg : idleFg;
            button.FontWeight = isSelected ? FontWeight.SemiBold : FontWeight.Normal;
        }
    }
}
