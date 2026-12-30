using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.FeedbackNative;
using Misi.Native.Core.Rendering;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private Border TranscriptCard(NativeConversationMessage message, bool first, FrameworkElement? content = null)
    {
        var card = _messageRenderer.BuildMessageCard(message, _conversationSize, first, content);
        if (message.Role != MessageRole.Assistant || message.IsStreaming || content != null ||
            card.Child is not Grid row || row.Children.LastOrDefault() is not StackPanel stack ||
            _activeSessionId is not string sessionId || _followLifetime == null || _api == null)
            return card;

        var token = _followLifetime.Token;
        var client = new FeedbackClient(_api.Rpc, sessionId);
        var button = NativeStyles.ApplyGhost(new Button
        {
            Content = AppStrings.Current[AppStringKeys.NativeRateMessage],
            Foreground = _secondaryBrush, FontSize = 12, Padding = new Thickness(10, 4, 10, 4),
        });
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            button.Content = AppStrings.Current[AppStringKeys.NativeLoading];
            try
            {
                var history = await client.HistoryAsync(token);
                if (token.IsCancellationRequested || !_messages.Contains(message)) return;
                var matches = history.Messages.Where(x => x.Matches(message)).ToArray();
                if (matches.Length != 1 || _messages.Count(m => m.Role == MessageRole.Assistant &&
                    m.Surface == null && matches[0].Matches(m)) != 1)
                {
                    ShellNotice(AppStrings.Current[AppStringKeys.NativeSelectTheMessageByNumberUnderTask]);
                    return;
                }
                var target = matches[0];
                var saved = (await client.ListAsync(token)).GetValueOrDefault(target.MessageId);
                if (token.IsCancellationRequested || !_messages.Contains(message)) return;
                if (await ManagementPage.EditFeedback(_rootGrid, client, target, saved, token) && !token.IsCancellationRequested)
                    ShellNotice(AppStrings.Current[AppStringKeys.NativeMessageFeedbackVerified]);
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            catch (FeedbackFailure error) { ShellNotice(error.Message); }
            catch (Exception) { ShellNotice(AppStrings.Current[AppStringKeys.NativeCouldNotConfirmFeedbackReopenItTo]); }
            finally
            {
                button.Content = AppStrings.Current[AppStringKeys.NativeRateMessage];
                button.IsEnabled = true;
            }
        };
        stack.Children.Add(button);
        return card;
    }
}
