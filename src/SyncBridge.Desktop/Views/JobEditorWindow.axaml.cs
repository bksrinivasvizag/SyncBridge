using Avalonia.Controls;
using SyncBridge.Desktop.ViewModels;

namespace SyncBridge.Desktop.Views;

public partial class JobEditorWindow : Window
{
    public JobEditorWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is JobEditorViewModel vm)
        {
            var pickers = new WindowPickers(this, vm);
            vm.Pickers = pickers;
            vm.CloseRequested += ok => Close(ok);
        }
    }
}
