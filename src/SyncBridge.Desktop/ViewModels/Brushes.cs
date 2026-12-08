using Avalonia.Media;

namespace SyncBridge.Desktop.ViewModels;

/// <summary>Status colours that read well on both light and dark backgrounds.</summary>
public static class StatusBrushes
{
    public static readonly IBrush Idle = new SolidColorBrush(Color.Parse("#94A3B8"));
    public static readonly IBrush Running = new SolidColorBrush(Color.Parse("#3B82F6"));
    public static readonly IBrush Ok = new SolidColorBrush(Color.Parse("#22C55E"));
    public static readonly IBrush Warning = new SolidColorBrush(Color.Parse("#F59E0B"));
    public static readonly IBrush Error = new SolidColorBrush(Color.Parse("#EF4444"));
    public static readonly IBrush CopyRight = new SolidColorBrush(Color.Parse("#3B82F6"));
    public static readonly IBrush CopyLeft = new SolidColorBrush(Color.Parse("#8B5CF6"));
}
