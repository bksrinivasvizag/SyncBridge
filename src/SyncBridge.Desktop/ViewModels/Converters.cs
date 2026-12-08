using Avalonia.Data.Converters;
using Avalonia.Media;

namespace SyncBridge.Desktop.ViewModels;

public static class Converters
{
    /// <summary>SemiBold for true (folder names in the folder view), normal otherwise.</summary>
    public static readonly IValueConverter BoldIfTrue =
        new FuncValueConverter<bool, FontWeight>(b => b ? FontWeight.SemiBold : FontWeight.Normal);
}
