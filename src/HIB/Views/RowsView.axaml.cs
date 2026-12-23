using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HIB.ViewModels;

namespace HIB.Views;

public partial class RowsView : UserControl
{
    public RowsView()
    {
        InitializeComponent();
        // The line the search led to is brought into sight.
        Loaded += (_, _) => Dispatcher.UIThread.Post(() => this.GetVisualDescendants().OfType<StackPanel>().FirstOrDefault(p => p.DataContext is Row { IsMarked: true } && p.Classes.Contains("found"))?.BringIntoView(), DispatcherPriority.Background);
    }
}
