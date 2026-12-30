using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.Rendering;
using Windows.UI;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private sealed record A2UiCardSignature(int Revision, string Title, string Status, string Dock);

    private readonly ColumnDefinition _a2uiSidebarColumn = new() { Width = new GridLength(0) };
    private readonly Grid _a2uiSidebarHost = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel _a2uiSidebarTabs = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly Button _a2uiSidebarReturn = new();
    private readonly StackPanel _a2uiSidebarContent = new() { Spacing = 8 };
    private readonly ScrollViewer _a2uiSidebarScroll = new();
    private readonly Dictionary<string, string> _a2uiServerPlacements = [];
    private readonly Dictionary<string, string> _a2uiDocks = [];
    private readonly Dictionary<string, string> _a2uiPresented = [];
    private readonly Dictionary<string, A2UiCardSignature> _a2uiCardSignatures = [];
    private readonly Dictionary<string, A2UiState> _a2uiStates = [];
    private readonly List<string> _a2uiSidebarIds = [];
    private readonly Dictionary<string, A2UiFloatWindow> _a2uiFloatWindows = [];
    private string? _a2uiSidebarActiveId;
    private string? _a2uiSidebarFingerprint;
    private bool _a2uiInitialized;
    private bool _a2uiResetting;
    private ElementTheme _a2uiTheme = ElementTheme.Default;

    /// <summary>Installs the right A2UI side bar and theme/window subscriptions into the conversation surface.</summary>
    private void InitializeA2UiHost()
    {
        if (_a2uiInitialized) return;
        _a2uiInitialized = true;
        _a2uiTheme = _rootGrid.ActualTheme;
        _a2uiSidebarHost.Background = _surfaceBrush;
        _a2uiSidebarHost.BorderBrush = _lineBrush;
        _a2uiSidebarHost.BorderThickness = new Thickness(1, 0, 0, 0);
        _a2uiSidebarHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        _a2uiSidebarHost.RowDefinitions.Add(new RowDefinition());
        var header = new Grid
        {
            Padding = new Thickness(10, 0, 10, 0), Background = _surfaceBrush,
            BorderBrush = _lineBrush, BorderThickness = new Thickness(0, 0, 0, 1),
        };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _a2uiSidebarTabs.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(new ScrollViewer
        {
            Content = _a2uiSidebarTabs,
            HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        _a2uiSidebarReturn.Content = new TextBlock
        {
            Text = "关闭右侧栏", FontSize = 12, Foreground = _inkBrush, VerticalAlignment = VerticalAlignment.Center,
        };
        _a2uiSidebarReturn.Padding = new Thickness(10, 4, 10, 4);
        _a2uiSidebarReturn.CornerRadius = new CornerRadius(8);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_a2uiSidebarReturn, "关闭右侧栏");
        ToolTipService.SetToolTip(_a2uiSidebarReturn, "将当前交互卡片收回至对话");
        _a2uiSidebarReturn.Click += (_, _) => A2UiReturnActiveFromSidebar();
        Grid.SetColumn(_a2uiSidebarReturn, 1);
        header.Children.Add(_a2uiSidebarReturn);
        _a2uiSidebarHost.Children.Add(header);
        _a2uiSidebarContent.Padding = new Thickness(10, 10, 10, 20);
        _a2uiSidebarScroll.Content = _a2uiSidebarContent;
        _a2uiSidebarScroll.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _a2uiSidebarScroll.HorizontalScrollMode = ScrollMode.Disabled;
        _a2uiSidebarScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Grid.SetRow(_a2uiSidebarScroll, 1);
        _a2uiSidebarHost.Children.Add(_a2uiSidebarScroll);
        _conversation.ColumnDefinitions.Add(_a2uiSidebarColumn);
        Grid.SetColumn(_a2uiSidebarHost, 2);
        _conversation.Children.Add(_a2uiSidebarHost);
        _rootGrid.ActualThemeChanged += (_, _) => A2UiUpdateTheme();
        Closed += (_, _) => A2UiResetHosts();
        A2UiUpdateTheme();
    }

    private void A2UiUpdateTheme()
    {
        if (!_a2uiInitialized) return;
        _a2uiTheme = _rootGrid.ActualTheme;
        foreach (var window in _a2uiFloatWindows.Values) window.ApplyTheme(_a2uiTheme);
        foreach (var view in _interactiveSurfaces.Values) view.RefreshModalTheme();
    }

    private A2UiState A2UiStateFor(A2UiSurface surface)
    {
        if (!_a2uiStates.TryGetValue(surface.Id, out var state)) _a2uiStates[surface.Id] = state = new A2UiState();
        return state;
    }

    /// <summary>Reconciles the server placement with the local dock choice and returns where to show it now.</summary>
    private string A2UiDesiredDock(A2UiSurface surface)
    {
        var id = surface.Id;
        var placement = surface.Placement ?? "inline";
        if (!_a2uiDocks.ContainsKey(id))
        {
            _a2uiServerPlacements[id] = placement;
            _a2uiDocks[id] = A2UiDocking.Text(A2UiDocking.Initial(placement));
        }
        else
        {
            var previous = _a2uiServerPlacements.GetValueOrDefault(id, placement);
            var merged = A2UiDocking.Merge(A2UiDocking.Parse(_a2uiDocks[id]), previous, placement);
            _a2uiServerPlacements[id] = placement;
            _a2uiDocks[id] = A2UiDocking.Text(merged);
        }
        return _a2uiDocks[id];
    }

    /// <summary>Keeps a surface presented where its dock says, without creating the transcript host view for a float.</summary>
    private void A2UiSyncSurface(A2UiSurface surface)
    {
        if (!_a2uiInitialized || _a2uiResetting) return;
        var dock = A2UiDesiredDock(surface);
        if (dock == "float")
        {
            _interactiveSurfaces.TryGetValue(surface.Id, out var host);
            A2UiApply(surface, host, "float");
            return;
        }
        ViewFor(surface);
    }

    /// <summary>Moves one surface to its docked location, releasing whatever it left behind.</summary>
    private void A2UiApply(A2UiSurface surface, A2UiView? host, string dock)
    {
        if (!_a2uiInitialized || _a2uiResetting) return;
        var id = surface.Id;
        var previous = _a2uiPresented.GetValueOrDefault(id, "");
        if (previous == "float" && dock == "float" && _a2uiFloatWindows.ContainsKey(id))
        {
            A2UiShowFloat(surface);
            return;
        }
        if (previous == dock && dock != "float")
        {
            if (dock == "sidebar") A2UiRefreshSidebar();
            return;
        }
        if (previous == "float" && _a2uiFloatWindows.Remove(id, out var window))
        {
            window!.View.Dispose();
            window.CloseSilently();
        }
        if (_a2uiSidebarIds.Remove(id) && _a2uiSidebarActiveId == id)
            _a2uiSidebarActiveId = _a2uiSidebarIds.Count > 0 ? _a2uiSidebarIds[0] : null;
        _a2uiPresented[id] = dock;
        if (dock == "float")
        {
            // A XAML element cannot live in two windows, so the float window renders its own view
            // from the shared state and the transcript host view is released until it returns.
            if (host is not null)
            {
                DetachRoot(host);
                _interactiveSurfaces.Remove(id);
                host.Dispose();
            }
            A2UiShowFloat(surface);
            A2UiRefreshSidebar();
            return;
        }
        if (host is null)
        {
            A2UiRefreshSidebar();
            return;
        }
        DetachRoot(host);
        if (dock == "sidebar")
        {
            if (!_a2uiSidebarIds.Contains(id)) _a2uiSidebarIds.Add(id);
            _a2uiSidebarActiveId = id;
        }
        A2UiRefreshSidebar();
    }

    private static void DetachRoot(A2UiView view)
    {
        var parent = view.InlinePanel ?? view.Root.Parent as Panel;
        parent?.Children.Remove(view.Root);
        view.InlinePanel = null;
    }

    private void A2UiShowFloat(A2UiSurface surface)
    {
        var id = surface.Id;
        if (_a2uiFloatWindows.TryGetValue(id, out var existing))
        {
            existing!.View.Update(surface);
            existing.UpdateSurface(surface, _a2uiTheme);
            return;
        }
        var view = new A2UiView(_transcriptColors, _messageRenderer, _rpc!, _activeSessionId!, A2UiStateFor(surface), ReviewCard);
        view.Update(surface);
        var window = new A2UiFloatWindow(id, surface, view, _transcriptColors, _a2uiTheme,
            closed => A2UiOnFloatClosed(id, closed), () => A2UiRequestDock(id, "inline"));
        _a2uiFloatWindows[id] = window;
        window.Open();
    }

    private void A2UiOnFloatClosed(string id, A2UiFloatWindow window)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_a2uiResetting) return;
            window.View.Dispose();
            if (!_a2uiFloatWindows.TryGetValue(id, out var present) || !ReferenceEquals(present, window)) return;
            _a2uiFloatWindows.Remove(id);
            if (_a2uiPresented.GetValueOrDefault(id, "") != "float") return;
            _a2uiDocks[id] = "inline";
            _a2uiPresented[id] = "inline";
            RebuildTranscript();
        });
    }

    private void A2UiRequestDock(string id, string destination)
    {
        if (!_a2uiDocks.ContainsKey(id) || _a2uiDocks[id] == destination) return;
        _a2uiDocks[id] = destination;
        if (_interactiveSurfaces.TryGetValue(id, out var view)) A2UiApply(view.Surface, view, destination);
        RebuildTranscript();
    }

    private void A2UiReturnActiveFromSidebar()
    {
        if (_a2uiSidebarActiveId is { } id) A2UiRequestDock(id, "inline");
    }

    private void A2UiRefreshSidebar()
    {
        if (!_a2uiInitialized) return;
        for (var i = _a2uiSidebarIds.Count - 1; i >= 0; i--)
            if (!_interactiveSurfaces.ContainsKey(_a2uiSidebarIds[i])) _a2uiSidebarIds.RemoveAt(i);
        if (_a2uiSidebarActiveId is { } active && !_a2uiSidebarIds.Contains(active))
            _a2uiSidebarActiveId = _a2uiSidebarIds.Count > 0 ? _a2uiSidebarIds[0] : null;
        if (_a2uiSidebarActiveId is null && _a2uiSidebarIds.Count > 0)
            _a2uiSidebarActiveId = _a2uiSidebarIds[0];
        if (_a2uiSidebarIds.Count == 0)
        {
            if (_a2uiSidebarFingerprint == "" && _a2uiSidebarHost.Visibility == Visibility.Collapsed) return;
            _a2uiSidebarTabs.Children.Clear();
            _a2uiSidebarContent.Children.Clear();
            _a2uiSidebarHost.Visibility = Visibility.Collapsed;
            _a2uiSidebarFingerprint = "";
            UpdateConversationColumns();
            return;
        }

        var fingerprintBuilder = new System.Text.StringBuilder();
        fingerprintBuilder.Append(_a2uiSidebarActiveId ?? "");
        foreach (var id in _a2uiSidebarIds)
        {
            if (!_interactiveSurfaces.TryGetValue(id, out var view)) continue;
            var title = view.Surface.Title;
            if (title.Length == 0) title = "交互界面";
            fingerprintBuilder.Append('|').Append(id).Append('=').Append(title);
        }
        var fingerprint = fingerprintBuilder.ToString();

        var tabsChanged = !string.Equals(fingerprint, _a2uiSidebarFingerprint, StringComparison.Ordinal);
        var hostWasCollapsed = _a2uiSidebarHost.Visibility != Visibility.Visible;
        if (tabsChanged)
        {
            _a2uiSidebarTabs.Children.Clear();
            foreach (var id in _a2uiSidebarIds)
            {
                if (!_interactiveSurfaces.TryGetValue(id, out var view)) continue;
                var title = view.Surface.Title;
                if (title.Length == 0) title = "交互界面";
                var tab = new Button
                {
                    Content = new TextBlock
                    {
                        Text = title, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                        Foreground = id == _a2uiSidebarActiveId ? _primaryActionBrush : _secondaryBrush,
                    },
                    Padding = new Thickness(8, 3, 8, 3), CornerRadius = new CornerRadius(6),
                    Background = id == _a2uiSidebarActiveId ? _tintBrush : _clearBrush,
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tab, title);
                var boundId = id;
                tab.Click += (_, _) => { _a2uiSidebarActiveId = boundId; A2UiRefreshSidebar(); };
                _a2uiSidebarTabs.Children.Add(tab);
            }
            _a2uiSidebarFingerprint = fingerprint;
        }

        if (hostWasCollapsed)
        {
            CloseTaskDrawer();
            _a2uiSidebarHost.Visibility = Visibility.Visible;
        }
        if (tabsChanged || hostWasCollapsed)
        {
            UpdateConversationColumns();
        }
        if (_a2uiSidebarActiveId is { } currentId && _interactiveSurfaces.TryGetValue(currentId, out var activeView))
        {
            var present = false;
            foreach (var child in _a2uiSidebarContent.Children)
                if (ReferenceEquals(child, activeView.Root)) { present = true; break; }
            if (!present)
            {
                DetachRoot(activeView);
                _a2uiSidebarContent.Children.Clear();
                _a2uiSidebarContent.Children.Add(activeView.Root);
                NativeMotion.AnimateEnter(activeView.Root, 6f);
            }
        }
    }

    /// <summary>Returns the transcript body of one surface: the live card with dock actions, or a docked strip.</summary>
    private FrameworkElement A2UiCardContent(A2UiSurface surface)
    {
        var dock = A2UiDesiredDock(surface);
        _a2uiCardSignatures[surface.Id] = A2UiCardSignatureOf(surface);
        if (dock == "float")
        {
            _interactiveSurfaces.TryGetValue(surface.Id, out var leaving);
            A2UiApply(surface, leaving, "float");
            return A2UiBuildDockStrip(surface, dock);
        }
        var view = ViewFor(surface);
        _a2uiCardSignatures[surface.Id] = A2UiCardSignatureOf(surface);
        if (dock == "sidebar") return A2UiBuildDockStrip(surface, dock);
        var panel = new StackPanel { Spacing = 6 };
        DetachRoot(view);
        panel.Children.Add(view.Root);
        view.InlinePanel = panel;
        if (surface.Status != "closed") panel.Children.Add(A2UiBuildDockBar(surface));
        return panel;
    }

    private bool A2UiCardCurrent(A2UiSurface surface)
    {
        if (!_a2uiCardSignatures.TryGetValue(surface.Id, out var signature)) return false;
        return signature == A2UiCardSignatureOf(surface);
    }

    private A2UiCardSignature A2UiCardSignatureOf(A2UiSurface surface) =>
        new(surface.Revision, surface.Title, surface.Status, _a2uiDocks.GetValueOrDefault(surface.Id, "inline"));

    private FrameworkElement A2UiBuildDockBar(A2UiSurface surface)
    {
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right,
        };
        bar.Children.Add(A2UiDockButton(surface.Id, "在右侧栏打开", "sidebar"));
        bar.Children.Add(A2UiDockButton(surface.Id, "浮动窗口打开", "float"));
        return bar;
    }

    private Button A2UiDockButton(string id, string label, string destination)
    {
        var button = new Button
        {
            Content = new TextBlock
            {
                Text = label, FontSize = 12, Foreground = _secondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Padding = new Thickness(8, 3, 8, 3), CornerRadius = new CornerRadius(6),
        };
        button.Click += (_, _) => A2UiRequestDock(id, destination);
        return button;
    }

    private FrameworkElement A2UiBuildDockStrip(A2UiSurface surface, string dock)
    {
        var id = surface.Id;
        var strip = new Border
        {
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            BorderBrush = _lineBrush, Background = _cardBrush, Padding = new Thickness(12, 8, 12, 8),
        };
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = surface.Title, FontSize = 13, FontWeight = FontWeights.Medium, Foreground = _inkBrush,
        });
        text.Children.Add(new TextBlock
        {
            Text = dock == "float" ? "已在浮动窗口打开" : "已在右侧栏打开",
            FontSize = 11, Foreground = _secondaryBrush,
        });
        row.Children.Add(text);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
        };
        void AddButton(string label, string destination)
        {
            var button = new Button
            {
                Content = new TextBlock
                {
                    Text = label, FontSize = 12, Foreground = _inkBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                Padding = new Thickness(8, 3, 8, 3), CornerRadius = new CornerRadius(6),
            };
            button.Click += (_, _) => A2UiRequestDock(id, destination);
            buttons.Children.Add(button);
        }
        AddButton("返回对话", "inline");
        AddButton(dock == "sidebar" ? "浮动窗口打开" : "在右侧栏打开", dock == "sidebar" ? "float" : "sidebar");
        Grid.SetColumn(buttons, 1);
        row.Children.Add(buttons);
        strip.Child = row;
        return strip;
    }

    private void A2UiReleaseSurface(string id, A2UiView? view)
    {
        if (view != null) DetachRoot(view);
        if (_a2uiFloatWindows.Remove(id, out var window))
        {
            window!.View.Dispose();
            window.CloseSilently();
        }
        if (_a2uiSidebarIds.Remove(id) && _a2uiSidebarActiveId == id)
            _a2uiSidebarActiveId = _a2uiSidebarIds.Count > 0 ? _a2uiSidebarIds[0] : null;
        _a2uiDocks.Remove(id);
        _a2uiServerPlacements.Remove(id);
        _a2uiPresented.Remove(id);
        _a2uiCardSignatures.Remove(id);
        _a2uiStates.Remove(id);
        if (_a2uiInitialized) A2UiRefreshSidebar();
    }

    private void A2UiResetHosts()
    {
        if (!_a2uiInitialized) return;
        _a2uiResetting = true;
        try
        {
            foreach (var window in _a2uiFloatWindows.Values)
            {
                window.View.Dispose();
                window.CloseSilently();
            }
            _a2uiFloatWindows.Clear();
            _a2uiSidebarIds.Clear();
            _a2uiSidebarActiveId = null;
            _a2uiSidebarFingerprint = null;
            _a2uiSidebarContent.Children.Clear();
            _a2uiSidebarTabs.Children.Clear();
            _a2uiDocks.Clear();
            _a2uiServerPlacements.Clear();
            _a2uiPresented.Clear();
            _a2uiCardSignatures.Clear();
            _a2uiStates.Clear();
            _a2uiSidebarHost.Visibility = Visibility.Collapsed;
            UpdateConversationColumns();
        }
        finally { _a2uiResetting = false; }
    }
}
