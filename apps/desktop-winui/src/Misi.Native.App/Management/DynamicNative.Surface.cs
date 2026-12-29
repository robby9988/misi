using Misi.Native.Core.Experience;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.DynamicNative;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    /// <summary>Plugin controls are confined to their labeled card inside the management panel.</summary>
    private sealed class DynamicSurface(ManagementPage page, StackPanel parent, Func<Task> refresh) : IDynamicSurface
    {
        private readonly StackPanel content = new() { Spacing = 8 };
        private readonly List<(Button Button, RoutedEventHandler Handler)> buttons = [];
        private Border? card;

        public async Task<bool> Approve(DynamicClient client, string method, JsonElement args)
        {
            client.Token.ThrowIfCancellationRequested();
            var dialog = new ContentDialog
            {
                XamlRoot = page.XamlRoot,
                RequestedTheme = page.ActualTheme,
                Title = AppStrings.Current[AppStringKeys.NativeAllowExtensionToCallAHostMethod],
                Content = new ScrollViewer
                {
                    MaxHeight = 360,
                    Content = page.Label(AppStrings.Current.Format(AppStringKeys.NativeSessionNextensionNversionN, client.AgentId, client.PluginId, client.Run.PackageId) +
                        AppStrings.Current.Format(AppStringKeys.NativeRunNmethodNarguments, client.Run.PluginRunId, JsonSerializer.Serialize(method), args.GetRawText()))
                },
                PrimaryButtonText = AppStrings.Current[AppStringKeys.NativeAllowThisCall],
                CloseButtonText = AppStrings.Current[AppStringKeys.NativeCancel],
                DefaultButton = ContentDialogButton.Close
            };
            var dispatcher = page.DispatcherQueue;
            using var cancel = client.Token.Register(() => dispatcher.TryEnqueue(() => dialog.Hide()));
            return await dialog.ShowAsync() == ContentDialogResult.Primary && !client.Token.IsCancellationRequested;
        }

        public void BeginRender(DynamicClient client)
        {
            Clear();
            if (card == null)
            {
                card = page.SurfaceCard(content);
                parent.Children.Add(card);
            }
            content.Children.Add(page.Label(AppStrings.Current.Format(AppStringKeys.NativeLocalExtension, client.PluginId, client.Run.PackageId), 15, heading: true));
        }

        public void Show(DynamicClient client, string slot, DynamicNode? root)
        {
            content.Children.Add(page.Label(slot, 13, page.Secondary));
            if (root != null) content.Children.Add(ControlFor(client, root));
        }

        private UIElement ControlFor(DynamicClient client, DynamicNode node)
        {
            if (node.Tag == "text") return page.Label(node.Text);
            var children = new StackPanel { Spacing = 4 };
            foreach (var child in node.Children) children.Children.Add(ControlFor(client, child));
            if (node.Tag != "button") return children;

            var button = new Button
            {
                Content = children, IsEnabled = !node.Disabled && node.Action.HasValue,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            static string Caption(DynamicNode item) => item.Tag == "text"
                ? item.Text
                : string.Join(" ", item.Children.Select(Caption));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, Caption(node).Trim());
            async void Click(object sender, RoutedEventArgs args)
            {
                await page.RunAsync(async () =>
                {
                    var failure = await client.Display(node.Action);
                    if (failure == null || page.Token.IsCancellationRequested) return;
                    page.Notice(failure, true);
                    await refresh();
                });
            }
            buttons.Add((button, Click));
            button.Click += Click;
            return button;
        }

        private void Clear()
        {
            foreach (var (button, handler) in buttons) button.Click -= handler;
            buttons.Clear();
            content.Children.Clear();
        }

        public void Remove()
        {
            Clear();
            if (card != null) parent.Children.Remove(card);
            card = null;
        }
    }
}
