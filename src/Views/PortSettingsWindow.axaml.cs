using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DecompObserver.Models;

namespace DecompObserver.Views;

public partial class PortSettingsWindow : Window
{
    public bool SettingsSaved { get; private set; }

    public PortSettingsWindow() : this(new GameCanvasSnapshot { Title = "Preview", PortReport = new PortBoilerplateReport() }) { }

    public PortSettingsWindow(GameCanvasSnapshot snapshot)
    {
        InitializeComponent();
        Title = $"PC Port Options - {snapshot.Title}";
        WindowGameTitleText.Text = snapshot.Title;
        WorkspaceView.Bind(snapshot);
        WorkspaceView.SettingsSaved += () => SettingsSaved = true;
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
    }

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => Close();
}
