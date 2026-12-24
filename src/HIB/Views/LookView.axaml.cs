using Avalonia.Controls;
using HIB.ViewModels;

namespace HIB.Views;

public partial class LookView : UserControl
{
    public LookView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => (DataContext as LookViewModel)?.Paint();
    }
}
