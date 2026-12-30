using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Misi.Native.Core.Interaction;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private UserQuestionClient? _questions;
    private readonly StackPanel _questionPanel = new();
    private readonly Dictionary<string, (FrameworkElement Card, CancellationTokenSource Lifetime)> _liveQuestions = [];
    private readonly Dictionary<string, FrameworkElement> _continuedQuestions = [];
    private long _questionSequence = -1;

    private void ResetDeliveries()
    {
        foreach (var id in _liveQuestions.Keys.ToArray()) RemoveQuestion(id);
        _approvals.Clear();
        RefreshApproval();
    }

    private void RemoveQuestion(string eventId)
    {
        if (!_liveQuestions.Remove(eventId, out var entry)) return;
        _questionPanel.Children.Remove(entry.Card);
        entry.Lifetime.Cancel();
        entry.Lifetime.Dispose();
    }

    private void ShowQuestion(RemoteWaterfallRequest delivery)
    {
        if (_questions is not { } client || _mux?.ReadyInfo is not { } ready) return;
        QuestionRequest request;
        try { request = UserQuestionClient.ReadRequest(delivery); }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            ShellNotice("无法读取提问，请重新打开任务。");
            return;
        }
        RemoveQuestion(delivery.EventId);
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_windowLifetime.Token);
        var token = lifetime.Token;
        var card = QuestionCard(delivery.AgentId, request.Questions, async answer =>
        {
            await client.ReplyAsync(ready.ClientId, delivery.EventId, answer, token);
            if (!token.IsCancellationRequested) RemoveQuestion(delivery.EventId);
        });
        _liveQuestions.Add(delivery.EventId, (card, lifetime));
        _questionPanel.Children.Add(card);
        if (request.Wait is { Timed: true } wait)
            _ = HoldQuestionAsync(client, delivery, wait.CallId, token);
    }

    private async Task HoldQuestionAsync(UserQuestionClient client, RemoteWaterfallRequest delivery,
        string callId, CancellationToken token)
    {
        try
        {
            await client.AttachWaitAsync(delivery.AgentId, callId, token);
            if (!token.IsCancellationRequested) RemoveQuestion(delivery.EventId);
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception) { ShellNotice("提问等待连接中断，请重新打开任务查看待答问题。"); }
    }

    private void ResetQuestionProjection()
    {
        _questionSequence = -1;
        foreach (var card in _continuedQuestions.Values) _questionPanel.Children.Remove(card);
        _continuedQuestions.Clear();
    }

    private void ApplyQuestions(string sessionId, QuestionProjection projection)
    {
        if (sessionId != _activeSessionId || projection.Sequence <= _questionSequence) return;
        _questionSequence = projection.Sequence;
        // Open calls receive a fresh waterfall delivery on every $events connection.
        var continued = projection.Active.Where(q => q.State == "continued").ToDictionary(q => q.CallId);
        foreach (var key in _continuedQuestions.Keys.Except(continued.Keys).ToArray())
        {
            _questionPanel.Children.Remove(_continuedQuestions[key]);
            _continuedQuestions.Remove(key);
        }
        foreach (var (callId, pending) in continued)
        {
            if (_continuedQuestions.ContainsKey(callId)) continue;
            var token = _followLifetime!.Token;
            var card = QuestionCard(sessionId, pending.Questions, async answer =>
            {
                var accepted = await _questions!.AnswerAsync(sessionId, callId, answer, token);
                if (token.IsCancellationRequested) return;
                if (!accepted) ShellNotice("该问题已结束。");
                if (_continuedQuestions.Remove(callId, out var current)) _questionPanel.Children.Remove(current);
            });
            _continuedQuestions.Add(callId, card);
            _questionPanel.Children.Add(card);
        }
    }

    internal FrameworkElement QuestionCard(string sessionId, UserQuestion[] questions, Func<QuestionAnswers, Task> submit)
    {
        var panel = new StackPanel { Spacing = 12 };
        var owner = _allSessions.FirstOrDefault(s => s.SessionId == sessionId);
        var head = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                NativeMotion.CreateDuotoneIconTile("\uE897", _blueIcon, _blueTint, null, 24, 12, 6),
                new TextBlock
                {
                    Text = owner?.Title ?? sessionId,
                    FontSize = 13.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                    Foreground = _inkBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            },
        };
        panel.Children.Add(head);
        var inputs = new List<Func<QuestionAnswer>>();
        foreach (var question in questions)
        {
            var group = new StackPanel { Spacing = 8, Padding = new Thickness(12), Background = _trayBrush, CornerRadius = new CornerRadius(10) };
            if (question.Header is { Length: > 0 } header) group.Children.Add(WrappedText(header, _secondaryBrush));
            group.Children.Add(WrappedText(question.Question, _inkBrush));
            if (question.Detail is { Length: > 0 } detail) group.Children.Add(WrappedText(detail, _mutedBrush));
            var choices = new List<(ToggleButton Control, string Label)>();
            foreach (var option in question.Options ?? [])
            {
                ToggleButton choice = question.MultiSelect ? new CheckBox() : new RadioButton();
                choice.Content = WrappedText(option.Description is { Length: > 0 }
                    ? $"{option.Label}\n{option.Description}" : option.Label, _inkBrush);
                choices.Add((choice, option.Label));
                group.Children.Add(choice);
            }
            TextBox? custom = null;
            if (question.AllowsCustom)
            {
                custom = new TextBox
                {
                    PlaceholderText = choices.Count == 0 ? "输入回答" : "其他答案（可选）",
                    TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MaxHeight = 120,
                };
                if (!question.MultiSelect)
                {
                    custom.TextChanged += (_, _) =>
                    {
                        if (!string.IsNullOrWhiteSpace(custom.Text))
                            foreach (var choice in choices) choice.Control.IsChecked = false;
                    };
                    foreach (var choice in choices) choice.Control.Checked += (_, _) => custom.Text = "";
                }
                group.Children.Add(custom);
            }
            inputs.Add(() => question.Answer(choices.Where(c => c.Control.IsChecked == true)
                .Select(c => c.Label).ToArray(), custom?.Text));
            panel.Children.Add(group);
        }
        var error = WrappedText("", _dangerBrush);
        error.Visibility = Visibility.Collapsed;
        panel.Children.Add(error);
        var send = NativeStyles.ApplyPrimary(new Button
        {
            Content = "提交回答",
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 6, 14, 6),
        });
        send.Click += async (_, _) =>
        {
            send.IsEnabled = false;
            error.Visibility = Visibility.Collapsed;
            try { await submit(new QuestionAnswers(inputs.Select(input => input()).ToArray())); }
            catch (OperationCanceledException) { }
            catch (Exception failure)
            {
                error.Text = failure is ArgumentException ? failure.Message : "提交失败，请检查连接后重试。";
                error.Visibility = Visibility.Visible;
            }
            finally { send.IsEnabled = true; }
        };
        panel.Children.Add(send);
        var card = new Border
        {
            Margin = new Thickness(16, 6, 16, 8),
            Padding = new Thickness(16, 14, 16, 14),
            CornerRadius = new CornerRadius(16),
            Background = _cardBrush,
            BorderBrush = _lineBrush,
            BorderThickness = new Thickness(1),
            Child = panel,
        };
        NativeMotion.AnimateEnter(card, 8f);
        return card;

        static TextBlock WrappedText(string text, Microsoft.UI.Xaml.Media.Brush foreground) => new()
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Foreground = foreground,
            IsTextSelectionEnabled = true,
        };
    }
}
