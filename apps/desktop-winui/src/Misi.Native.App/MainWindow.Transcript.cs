using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Misi.Native.Core.Rendering;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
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
        _transcriptPanel.Spacing = 12;
        var elevated = new SolidColorBrush();
        var success = new SolidColorBrush();
        var warning = new SolidColorBrush();
        var danger = new SolidColorBrush();
        void UpdateColors()
        {
            var dark = _rootGrid.ActualTheme == ElementTheme.Dark;
            elevated.Color = dark ? Color.FromArgb(255, 33, 36, 43) : Color.FromArgb(255, 253, 251, 247);
            success.Color = dark ? Color.FromArgb(255, 52, 193, 120) : Color.FromArgb(255, 22, 121, 74);
            warning.Color = dark ? Color.FromArgb(255, 240, 172, 70) : Color.FromArgb(255, 178, 90, 10);
            danger.Color = dark ? Color.FromArgb(255, 255, 107, 107) : Color.FromArgb(255, 200, 35, 35);
        }
        UpdateColors();
        _rootGrid.ActualThemeChanged += (_, _) => UpdateColors();
        _transcriptColors = new(_inkBrush, _secondaryBrush, _surfaceBrush, elevated, _lineBrush,
            _outlineBrush, _tintBrush, _accentBrush, success, warning, danger);
        _messageRenderer = new NativeMessageRenderer(_transcriptColors);
        InitializeA2UiHost();
    }

    private void ResetInteractiveSurfaces()
    {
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
        RedrawTranscript();
    }

    private void RedrawTranscript()
    {
        var keep = 0;
        while (keep < _rendered.Count && keep < _messages.Count && _rendered[keep] == _messages[keep])
        {
            var message = _messages[keep];
            var card = (Border)_transcriptPanel.Children[keep];
            if (message.Surface is { } surface)
            {
                A2UiSyncSurface(surface);
                if (!A2UiCardCurrent(surface)) break;
            }
            else if (card.Tag is NativeMessageRenderer.LiveContent live)
            {
                if (!message.IsStreaming || message.ToolCalls.Count > 0) break;
                live.Append(message);
            }
            else if (card.Tag is NativeMessageRenderer.ToolSnapshot tools)
            {
                if (!tools.Calls.SequenceEqual(message.ToolCalls))
                {
                    var first = keep == 0 || _messages[keep - 1].Role != MessageRole.Assistant;
                    _transcriptPanel.Children[keep] = _messageRenderer.BuildMessageCard(message, _conversationSize, first);
                }
            }
            else if (message.IsStreaming || message.ToolCalls.Count > 0) break;
            keep++;
        }
        if (keep == _messages.Count && keep == _transcriptPanel.Children.Count) return;
        while (_transcriptPanel.Children.Count > keep)
        {
            var last = _transcriptPanel.Children.Count - 1;
            if (_transcriptPanel.Children[last] is Border card) card.Tag = null;
            _transcriptPanel.Children.RemoveAt(last);
        }
        _rendered.RemoveRange(keep, _rendered.Count - keep);
        foreach (var id in _a2uiStates.Keys.ToArray())
        {
            if (_messages.Any(m => m.Surface?.Id == id)) continue;
            _interactiveSurfaces.Remove(id, out var expired);
            A2UiReleaseSurface(id, expired);
            expired?.Dispose();
        }
        for (var i = keep; i < _messages.Count; i++)
        {
            var message = _messages[i];
            var first = i == 0 || _messages[i - 1].Role != MessageRole.Assistant;
            var content = message.Surface is { } surface ? A2UiCardContent(surface) : null;
            if (content?.Parent is Panel old) old.Children.Remove(content);
            _transcriptPanel.Children.Add(_messageRenderer.BuildMessageCard(message, _conversationSize, first, content));
            _rendered.Add(message);
        }
    }
}
