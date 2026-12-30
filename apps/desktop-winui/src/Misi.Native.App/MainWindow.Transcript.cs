using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Misi.Native.Core.Rendering;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private const int InitialTranscriptWindowSize = 60;
    private const int TranscriptWindowPageSize = 40;

    private int _transcriptWindowStart;
    private int _transcriptSettledEnd;
    private int _lastSnapshotVersion = -1;
    private int _lastStructuralVersion = -1;
    private bool _transcriptStructureDirty = true;
    private Button? _loadEarlierButton;
    private bool _suppressTranscriptAutoScroll;

    private void AppendSystemNote(string text)
    {
        _messages.Add(new NativeConversationMessage { Role = MessageRole.System, RawText = text });
        RedrawTranscript();
    }

    private NativeMessageRenderer _messageRenderer = null!;
    private TranscriptColors _transcriptColors = null!;
    private readonly Dictionary<string, A2UiView> _interactiveSurfaces = [];

    private void ConfigureTranscriptRenderer()
    {
        _transcriptPanel.MaxWidth = 828;
        _transcriptPanel.Padding = new Thickness(24, 14, 24, 8);
        _transcriptPanel.Spacing = 18;
        var elevated = new SolidColorBrush();
        void UpdateColors()
        {
            var palette = Misi.Native.Core.Experience.NativeThemePalette.For(_rootGrid.ActualTheme == ElementTheme.Dark);
            elevated.Color = NativeMotion.FromRgb(palette.PaperCanvas);
        }
        UpdateColors();
        _rootGrid.ActualThemeChanged += (_, _) => UpdateColors();
        _transcriptColors = new(_inkBrush, _secondaryBrush, _surfaceBrush, elevated, _lineBrush,
            _outlineBrush, _tintBrush, _primaryActionBrush, _positiveBrush, _orangeIcon, _dangerBrush);
        _messageRenderer = new NativeMessageRenderer(_transcriptColors);
        InitializeA2UiHost();
    }

    private void ResetInteractiveSurfaces()
    {
        CloseTaskDrawer();
        A2UiResetHosts();
        foreach (var view in _interactiveSurfaces.Values) view.Dispose();
        _interactiveSurfaces.Clear();
    }

    private A2UiView ViewFor(A2UiSurface surface)
    {
        if (!_interactiveSurfaces.TryGetValue(surface.Id, out var view))
        {
            view = new A2UiView(_transcriptColors, _messageRenderer, _rpc!, _activeSessionId!,
                A2UiStateFor(surface), ReviewCard);
            _interactiveSurfaces.Add(surface.Id, view);
        }
        view.Update(surface);
        A2UiApply(surface, view, A2UiDesiredDock(surface));
        return view;
    }

    private void RebuildTranscript()
    {
        _rendered.Clear();
        _transcriptSettledEnd = _transcriptWindowStart;
        _transcriptStructureDirty = true;
        RedrawTranscript();
    }

    private static bool IsMessageSettled(NativeConversationMessage message)
    {
        if (message.IsStreaming || message.Surface is not null) return false;
        for (var i = 0; i < message.ToolCalls.Count; i++)
        {
            if (!message.ToolCalls[i].IsCompleted) return false;
        }
        return true;
    }

    private Button EnsureLoadEarlierButton()
    {
        if (_loadEarlierButton is not null) return _loadEarlierButton;
        var btn = NativeStyles.ApplySecondary(new Button
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            FontSize = 12,
            MinHeight = 30,
            CornerRadius = new CornerRadius(15),
            Padding = new Thickness(14, 4, 14, 4),
            Margin = new Thickness(0, 0, 0, 4),
        });
        btn.Click += (_, _) =>
        {
            if (_transcriptWindowStart <= 0) return;
            _transcriptWindowStart = Math.Max(0, _transcriptWindowStart - TranscriptWindowPageSize);
            _suppressTranscriptAutoScroll = true;
            _rendered.Clear();
            _transcriptSettledEnd = _transcriptWindowStart;
            _transcriptStructureDirty = true;
            RedrawTranscript();
        };
        _loadEarlierButton = btn;
        return btn;
    }

    private void SyncLoadEarlierBanner()
    {
        var needBanner = _transcriptWindowStart > 0;
        var hasBanner = _transcriptPanel.Children.Count > 0 && ReferenceEquals(_transcriptPanel.Children[0], _loadEarlierButton);
        if (needBanner)
        {
            var btn = EnsureLoadEarlierButton();
            btn.Content = $"加载更早的消息（还有 {_transcriptWindowStart} 条）";
            if (!hasBanner) _transcriptPanel.Children.Insert(0, btn);
        }
        else if (hasBanner)
        {
            _transcriptPanel.Children.RemoveAt(0);
        }
    }

    private void RedrawTranscript(int? snapshotVersion = null, int? structuralVersion = null)
    {
        if (snapshotVersion.HasValue && snapshotVersion.Value != _lastSnapshotVersion)
        {
            _lastSnapshotVersion = snapshotVersion.Value;
            _transcriptStructureDirty = true;
            _rendered.Clear();
            _transcriptWindowStart = Math.Max(0, _messages.Count - InitialTranscriptWindowSize);
            _transcriptSettledEnd = _transcriptWindowStart;
        }

        if (structuralVersion.HasValue)
        {
            if (structuralVersion.Value != _lastStructuralVersion)
            {
                _lastStructuralVersion = structuralVersion.Value;
                _transcriptStructureDirty = true;
            }
        }
        else
        {
            _transcriptStructureDirty = true;
        }

        if (_messages.Count == 0)
        {
            _transcriptWindowStart = 0;
            _transcriptSettledEnd = 0;
            _transcriptStructureDirty = false;
            ClearRenderedCards(0);
            _rendered.Clear();
            ReleaseExpiredA2UiSurfaces();
            return;
        }

        if (_rendered.Count == 0 || _transcriptWindowStart >= _messages.Count)
        {
            _transcriptWindowStart = Math.Max(0, _messages.Count - InitialTranscriptWindowSize);
            _transcriptSettledEnd = _transcriptWindowStart;
            _transcriptStructureDirty = true;
        }

        var hasBanner = _transcriptPanel.Children.Count > 0 && ReferenceEquals(_transcriptPanel.Children[0], _loadEarlierButton);
        var panelOffset = hasBanner ? 1 : 0;

        // O(1) streaming delta fast path: when no structural event occurred since the last redraw,
        // append directly to the live tail card without scanning settled cards or touching A2UI sidebar tabs.
        if (!_transcriptStructureDirty
            && _rendered.Count > 0
            && _transcriptWindowStart + _rendered.Count == _messages.Count
            && _transcriptPanel.Children.Count == panelOffset + _rendered.Count)
        {
            var tailMessage = _messages[^1];
            if (ReferenceEquals(_rendered[^1], tailMessage)
                && _transcriptPanel.Children[^1] is Border tailCard
                && tailCard.Tag is NativeMessageRenderer.LiveContent liveTail
                && tailMessage.IsStreaming
                && tailMessage.ToolCalls.Count == 0)
            {
                liveTail.Append(tailMessage);
                return;
            }
        }

        _transcriptStructureDirty = false;
        SyncLoadEarlierBanner();
        hasBanner = _transcriptPanel.Children.Count > 0 && ReferenceEquals(_transcriptPanel.Children[0], _loadEarlierButton);
        panelOffset = hasBanner ? 1 : 0;

        // Keep any A2UI surfaces located before the visible window synced (for sidebar/float docks).
        for (var i = 0; i < _transcriptWindowStart; i++)
        {
            if (_messages[i].Surface is { } hiddenSurface)
            {
                A2UiSyncSurface(hiddenSurface);
            }
        }

        var renderedEnd = _transcriptWindowStart + _rendered.Count;
        var keep = Math.Clamp(_transcriptSettledEnd, _transcriptWindowStart, renderedEnd);

        // Verify the settled prefix still matches the current message references and panel count.
        if (_rendered.Count == 0
            || _transcriptPanel.Children.Count - panelOffset != _rendered.Count
            || (keep > _transcriptWindowStart
                && (keep > _messages.Count
                    || !ReferenceEquals(_rendered[0], _messages[_transcriptWindowStart])
                    || !ReferenceEquals(_rendered[keep - 1 - _transcriptWindowStart], _messages[keep - 1]))))
        {
            keep = _transcriptWindowStart;
        }

        var newSettledEnd = keep;
        var stillSettled = true;

        while (keep < renderedEnd && keep < _messages.Count && ReferenceEquals(_rendered[keep - _transcriptWindowStart], _messages[keep]))
        {
            var message = _messages[keep];
            var panelIndex = panelOffset + (keep - _transcriptWindowStart);
            var card = (Border)_transcriptPanel.Children[panelIndex];
            if (message.Surface is { } surface)
            {
                stillSettled = false;
                A2UiSyncSurface(surface);
                if (!A2UiCardCurrent(surface)) break;
            }
            else if (card.Tag is NativeMessageRenderer.LiveContent live)
            {
                stillSettled = false;
                if (!message.IsStreaming || message.ToolCalls.Count > 0) break;
                live.Append(message);
            }
            else if (card.Tag is NativeMessageRenderer.ToolSnapshot tools)
            {
                if (!tools.Calls.SequenceEqual(message.ToolCalls))
                {
                    var first = keep == 0 || _messages[keep - 1].Role != MessageRole.Assistant;
                    _transcriptPanel.Children[panelIndex] = TranscriptCard(message, first);
                }
                if (!IsMessageSettled(message)) stillSettled = false;
            }
            else if (message.IsStreaming || message.ToolCalls.Count > 0)
            {
                stillSettled = false;
                break;
            }
            else if (!IsMessageSettled(message))
            {
                stillSettled = false;
            }

            keep++;
            if (stillSettled) newSettledEnd = keep;
        }

        var keepRenderedCount = keep - _transcriptWindowStart;
        if (keep == _messages.Count && keepRenderedCount == _transcriptPanel.Children.Count - panelOffset)
        {
            _transcriptSettledEnd = newSettledEnd;
            return;
        }

        ClearRenderedCards(panelOffset + keepRenderedCount);
        if (_rendered.Count > keepRenderedCount)
        {
            _rendered.RemoveRange(keepRenderedCount, _rendered.Count - keepRenderedCount);
        }

        ReleaseExpiredA2UiSurfaces();

        for (var i = keep; i < _messages.Count; i++)
        {
            var message = _messages[i];
            var first = i == 0 || _messages[i - 1].Role != MessageRole.Assistant;
            var content = message.Surface is { } surface ? A2UiCardContent(surface) : null;
            if (content?.Parent is Panel old) old.Children.Remove(content);
            _transcriptPanel.Children.Add(TranscriptCard(message, first, content));
            _rendered.Add(message);
            if (stillSettled && IsMessageSettled(message)) newSettledEnd = i + 1;
            else stillSettled = false;
        }

        _transcriptSettledEnd = newSettledEnd;
    }

    private void ClearRenderedCards(int targetPanelCount)
    {
        while (_transcriptPanel.Children.Count > targetPanelCount)
        {
            var last = _transcriptPanel.Children.Count - 1;
            if (_transcriptPanel.Children[last] is Border card) card.Tag = null;
            _transcriptPanel.Children.RemoveAt(last);
        }
    }

    private void ReleaseExpiredA2UiSurfaces()
    {
        if (_a2uiStates.Count == 0) return;
        foreach (var id in _a2uiStates.Keys.ToArray())
        {
            if (_messages.Any(m => m.Surface?.Id == id)) continue;
            _interactiveSurfaces.Remove(id, out var expired);
            A2UiReleaseSurface(id, expired);
            expired?.Dispose();
        }
    }
}
