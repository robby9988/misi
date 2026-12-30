using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Host;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.Rendering;
using Misi.Native.Core.Terminal;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace Misi.Native.App;

/// <summary>
/// Independent native window hosting one A2UI surface docked to the float placement.
/// Closing the window notifies its host so the surface returns to the inline transcript.
/// </summary>
internal sealed class A2UiFloatWindow : Window
{
    private readonly Grid _root = new();
    private readonly Grid _header = new();
    private readonly TextBlock _heading = new();
    private readonly Button _returnButton = new();
    private readonly ScrollViewer _scroll = new();
    private readonly StackPanel _body = new() { Spacing = 8 };
    private readonly TranscriptColors _colors;
    private readonly A2UiView _view;
    private readonly Action<A2UiFloatWindow> _closed;
    private readonly Action _returnToChat;
    private bool _silent;

    public A2UiFloatWindow(string surfaceId, A2UiSurface surface, A2UiView view, TranscriptColors colors,
        ElementTheme theme, Action<A2UiFloatWindow> closed, Action returnToChat)
    {
        _colors = colors;
        _view = view;
        _closed = closed;
        _returnToChat = returnToChat;
        Title = surface.Title.Length > 0 ? surface.Title : "交互界面";
        _root.Background = colors.Surface;
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(52) });
        _root.RowDefinitions.Add(new RowDefinition());
        _header.Background = colors.Card;
        _header.BorderBrush = colors.Line;
        _header.BorderThickness = new Thickness(0, 0, 0, 1);
        _header.Padding = new Thickness(12, 0, 10, 0);
        _header.ColumnDefinitions.Add(new ColumnDefinition());
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _heading.Text = surface.Title;
        _heading.FontSize = 16;
        _heading.FontWeight = FontWeights.Medium;
        _heading.Foreground = colors.Ink;
        _heading.VerticalAlignment = VerticalAlignment.Center;
        _heading.TextTrimming = TextTrimming.CharacterEllipsis;
        _header.Children.Add(_heading);
        _returnButton.Content = new TextBlock
        {
            Text = "返回对话", FontSize = 12, Foreground = colors.Ink, VerticalAlignment = VerticalAlignment.Center,
        };
        _returnButton.Padding = new Thickness(10, 4, 10, 4);
        _returnButton.CornerRadius = new CornerRadius(8);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_returnButton, "返回对话");
        ToolTipService.SetToolTip(_returnButton, "收回至主窗口对话");
        _returnButton.Click += (_, _) => _returnToChat();
        Grid.SetColumn(_returnButton, 1);
        _header.Children.Add(_returnButton);
        _root.Children.Add(_header);
        _body.Padding = new Thickness(18);
        if (view.Root.Parent is Panel oldParent) oldParent.Children.Remove(view.Root);
        _body.Children.Add(view.Root);
        _scroll.Content = _body;
        _scroll.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _scroll.HorizontalScrollMode = ScrollMode.Disabled;
        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Grid.SetRow(_scroll, 1);
        _root.Children.Add(_scroll);
        Content = _root;
        _root.RequestedTheme = theme;
        Closed += (_, _) =>
        {
            if (_silent) return;
            _silent = true;
            _closed(this);
        };
        if (AppWindow is not null) WindowPlacement.Center(this, 560, 720);
    }

    internal void UpdateSurface(A2UiSurface surface, ElementTheme theme)
    {
        if (surface.Title.Length > 0) _heading.Text = surface.Title;
        _root.RequestedTheme = theme;
    }

    internal void ApplyTheme(ElementTheme theme) => _root.RequestedTheme = theme;

    internal void Open() => Activate();

    internal void CloseSilently()
    {
        _silent = true;
        Close();
    }

    internal A2UiView View => _view;
}
