// H.I.B: what a file looks like in a list: a small picture of what's in it as soon as there is one, until then the page of its kind.
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using HIB.Services;

namespace HIB.Views.Controls;

public sealed class FileFace : Panel
{
    public static readonly StyledProperty<IImage?> PictureProperty = AvaloniaProperty.Register<FileFace, IImage?>(nameof(Picture));
    public static readonly StyledProperty<string?> KindProperty = AvaloniaProperty.Register<FileFace, string?>(nameof(Kind));
    public IImage? Picture { get => GetValue(PictureProperty); set => SetValue(PictureProperty, value); }
    /// <summary>Its ending, or "folder".</summary>
    public string? Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
    /// <summary>How large the page of its kind is.</summary>
    public double Page { get; set; } = 32;
    public double Round { get; set; } = 8;

    readonly Border _shown = new() { Opacity = 0, ClipToBounds = true, Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = System.TimeSpan.FromMilliseconds(180) }] };
    Control? _page;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == KindProperty)
        {
            if (_page is not null) Children.Remove(_page);
            _page = FileIcons.View(Kind, Page);
            (_page.HorizontalAlignment, _page.VerticalAlignment) = (Avalonia.Layout.HorizontalAlignment.Center, Avalonia.Layout.VerticalAlignment.Center);
            Children.Insert(0, _page);
            _page.IsVisible = Picture is null;
        }
        else if (e.Property == PictureProperty)
        {
            if (!Children.Contains(_shown)) Children.Add(_shown);
            _shown.CornerRadius = new(Round);
            _shown.Background = Picture is Avalonia.Media.Imaging.Bitmap b ? new ImageBrush(b) { Stretch = Stretch.UniformToFill } : null;
            _shown.Opacity = Picture is null ? 0 : 1;
            if (_page is not null) _page.IsVisible = Picture is null;
        }
    }
}
