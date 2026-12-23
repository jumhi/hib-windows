using System;
using Avalonia.Controls;

namespace HIB.Views.Controls;

public partial class RowGroups : ItemsControl
{
    public RowGroups() => InitializeComponent();
    protected override Type StyleKeyOverride => typeof(ItemsControl);
}
