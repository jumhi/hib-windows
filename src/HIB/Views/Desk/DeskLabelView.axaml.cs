using Avalonia.Controls;
using Avalonia.Input;

namespace HIB.Views.Desk;

public partial class DeskLabelView : UserControl
{
    public DeskLabelView() => InitializeComponent();
    /// <summary>Gives it the keyboard.</summary>
    public bool Take() => Open.Focus(NavigationMethod.Directional);
}
