using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace RedFox.UI.Controls;

/// <summary>
/// Lays out toolbar buttons and separators in a single row, moving the ones that do not fit into an overflow dropdown.
/// </summary>
public class OverflowToolBar : Panel
{
    /// <summary>
    /// Defines the <see cref="Spacing"/> property.
    /// </summary>
    public static readonly StyledProperty<double> SpacingProperty = AvaloniaProperty.Register<OverflowToolBar, double>(nameof(Spacing), 4.0);

    private readonly Button _overflowButton;
    private readonly PathIcon _overflowIcon = new();
    private int _visibleCount;

    /// <summary>
    /// Gets or sets the horizontal space between items.
    /// </summary>
    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="OverflowToolBar"/> class.
    /// </summary>
    public OverflowToolBar()
    {
        _overflowButton = new Button
        {
            Content = _overflowIcon,
        };

        _overflowButton.Classes.AddRange(["icon-btn", "toolbar-icon-btn"]);
        ToolTip.SetTip(_overflowButton, "More");
        _overflowButton.Click += OnOverflowClick;

        Children.Add(_overflowButton);
        ClipToBounds = true;
    }

    /// <inheritdoc/>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        if (this.TryFindResource("IconMore", out object? icon))
        {
            _overflowIcon.Data = icon as Geometry;
        }
    }

    /// <inheritdoc/>
    protected override Size MeasureOverride(Size availableSize)
    {
        Size unbounded	= new(double.PositiveInfinity, availableSize.Height);
        double height	= 0.0;

        foreach (Control child in Children)
        {
            child.Measure(unbounded);
            height = Math.Max(height, child.DesiredSize.Height);
        }

        List<Control> items	= GetItems();
        double total		= items.Sum(item => item.DesiredSize.Width) + Spacing * Math.Max(0, items.Count - 1);

        if (total <= availableSize.Width)
        {
            _visibleCount = items.Count;
            return new Size(total, height);
        }

        double limit	= availableSize.Width - _overflowButton.DesiredSize.Width - Spacing;
        double width	= 0.0;
        _visibleCount	= 0;

        while (_visibleCount < items.Count && width + items[_visibleCount].DesiredSize.Width <= limit)
        {
            width += items[_visibleCount].DesiredSize.Width + Spacing;
            _visibleCount++;
        }

        while (_visibleCount > 0 && items[_visibleCount - 1] is Separator)
        {
            _visibleCount--;
        }

        return new Size(availableSize.Width, height);
    }

    /// <inheritdoc/>
    protected override Size ArrangeOverride(Size finalSize)
    {
        List<Control> items	= GetItems();
        double x			= 0.0;

        for (int i = 0; i < items.Count; i++)
        {
            Control item = items[i];

            if (i < _visibleCount)
            {
                item.Arrange(new Rect(x, (finalSize.Height - item.DesiredSize.Height) / 2, item.DesiredSize.Width, item.DesiredSize.Height));
                x += item.DesiredSize.Width + Spacing;
            }
            else
            {
                item.Arrange(new Rect(finalSize.Width, 0, item.DesiredSize.Width, item.DesiredSize.Height));
            }
        }

        Size overflowSize	= _overflowButton.DesiredSize;
        double overflowX	= _visibleCount < items.Count ? finalSize.Width - overflowSize.Width : finalSize.Width;

        _overflowButton.Arrange(new Rect(overflowX, (finalSize.Height - overflowSize.Height) / 2, overflowSize.Width, overflowSize.Height));

        return finalSize;
    }

    private static Button CreateOverflowButton(Button source, Flyout flyout)
    {
        Button button = new()
        {
            Content				= CloneIcon(source.Content),
            Command				= source.Command,
            CommandParameter	= source.CommandParameter,
        };

        button.Classes.AddRange(source.Classes);
        ToolTip.SetTip(button, ToolTip.GetTip(source));
        button.Click += (_, _) => OnOverflowButtonClick(source, flyout);

        return button;
    }

    private static object? CloneIcon(object? content)
    {
        if (content is PathIcon icon)
        {
            PathIcon clone = new()
            {
                Data			= icon.Data,
                RenderTransform	= icon.RenderTransform,
            };

            clone.Classes.AddRange(icon.Classes);
            return clone;
        }

        if (content is Panel panel)
        {
            Panel clone = new();

            foreach (PathIcon child in panel.Children.OfType<PathIcon>())
            {
                clone.Children.Add((PathIcon)CloneIcon(child)!);
            }

            return clone;
        }

        return content;
    }

    private static void OnOverflowButtonClick(Button source, Flyout flyout)
    {
        flyout.Hide();

        if (source.Command is null)
        {
            source.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
    }

    private List<Control> GetItems()
    {
        return [.. Children.Where(child => child != _overflowButton)];
    }

    private void OnOverflowClick(object? sender, RoutedEventArgs e)
    {
        StackPanel column	= new() { Spacing = Spacing };
        Flyout flyout		= new()
        {
            Content		= column,
            Placement	= PlacementMode.Bottom,
        };

        flyout.FlyoutPresenterClasses.Add("toolbar-overflow-presenter");

        foreach (Control item in GetItems().Skip(_visibleCount))
        {
            if (item is Button button)
            {
                column.Children.Add(CreateOverflowButton(button, flyout));
            }
            else if (item is Separator && column.Children.Count > 0 && column.Children[^1] is Button)
            {
                Border separator = new();

                separator.Classes.Add("toolbar-overflow-sep");
                column.Children.Add(separator);
            }
        }

        flyout.ShowAt(_overflowButton);
    }
}
