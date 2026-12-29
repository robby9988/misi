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

    private async Task ObserveQuestionsAsync(string sessionId, CancellationToken token)
    {
        try
        {
            await foreach (var projection in _questions!.ObserveAsync(sessionId, token))
            {
                token.ThrowIfCancellationRequested();
                ApplyQuestions(sessionId, projection);
            }
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception) { ShellNotice("待答问题同步中断，请重新打开任务。"); }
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
        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(16, 8, 16, 8) };
        var owner = _allSessions.FirstOrDefault(s => s.SessionId == sessionId);
        panel.Children.Add(WrappedText(owner?.Title ?? sessionId));
        var inputs = new List<Func<QuestionAnswer>>();
        foreach (var question in questions)
        {
            var group = new StackPanel { Spacing = 4 };
            if (question.Header is { Length: > 0 } header) group.Children.Add(WrappedText(header));
            group.Children.Add(WrappedText(question.Question));
            if (question.Detail is { Length: > 0 } detail) group.Children.Add(WrappedText(detail));
            var choices = new List<(ToggleButton Control, string Label)>();
            foreach (var option in question.Options ?? [])
            {
                ToggleButton choice = question.MultiSelect ? new CheckBox() : new RadioButton();
                choice.Content = WrappedText(option.Description is { Length: > 0 }
                    ? $"{option.Label}\n{option.Description}" : option.Label);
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
        var error = WrappedText("");
        error.Visibility = Visibility.Collapsed;
        panel.Children.Add(error);
        var send = new Button { Content = "提交回答" };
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
        return panel;

        static TextBlock WrappedText(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    }
}
