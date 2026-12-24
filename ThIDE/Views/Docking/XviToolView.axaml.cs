using Avalonia.Controls;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Views.Docking;

public partial class XviToolView : UserControl
{
    public XviToolView()
    {
        InitializeComponent();
        PanelShownTracker.Track(this, dc => (dc as XviToolViewModel)?.Xvi.Gate);
    }
}
