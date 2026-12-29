using Misi.Native.Core.Experience;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task EditViewerAccess(JsonElement share)
    {
        var shareId = share.GetProperty("shareId").GetString();
        var offers = await Api.LiveshareSharesCapabilitiesAsync(new { }, Token);
        var original = share.GetProperty("viewerPlugins");
        var policies = original.EnumerateArray().ToDictionary(row => Field(row, "plugin"));
        var access = Field(share, "viewerPluginAccess");
        var mode = new ComboBox
        {
            ItemsSource = new[] { AppStrings.Current[AppStringKeys.NativeBlockPluginAccess], AppStrings.Current[AppStringKeys.NativeAllowSelectedActionsOnly], AppStrings.Current[AppStringKeys.NativeAllowAllPluginsAndFutureActions] },
            SelectedIndex = access switch { "custom" => 1, "all" => 2, _ => 0 },
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var list = new StackPanel { Spacing = 8, Visibility = mode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed };
        mode.SelectionChanged += (_, _) => list.Visibility = mode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        var choices = new Dictionary<string, List<CheckBox>>();
        foreach (var offer in offers.GetProperty("capabilities").EnumerateArray())
        {
            var plugin = Field(offer, "plugin");
            var title = offer.TryGetProperty("titles", out var titles) && titles.TryGetProperty("zh-CN", out var zh)
                ? zh.GetString() : plugin;
            var group = new StackPanel { Spacing = 4 };
            var controls = choices[plugin] = [];
            var hasPolicy = policies.TryGetValue(plugin, out var policy);
            foreach (var endpoint in offer.GetProperty("endpoints").EnumerateArray())
            {
                var name = endpoint.GetString()!;
                var enabled = hasPolicy && (Field(policy, "mode") == "all" || Field(policy, "mode") == "selected" &&
                    policy.TryGetProperty("endpoints", out var allowed) && allowed.EnumerateArray().Any(e => e.GetString() == name));
                var check = new CheckBox { Content = name, IsChecked = enabled };
                group.Children.Add(check);
                controls.Add(check);
            }
            list.Children.Add(new Expander { Header = title, Content = group, HorizontalAlignment = HorizontalAlignment.Stretch });
        }
        if (choices.Count == 0) list.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeNoPluginsToAuthorize]));
        var form = new StackPanel { Spacing = 12 };
        form.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeChangesAffectAllVisitorsToThisLink]));
        form.Children.Add(mode);
        form.Children.Add(list);
        var dialog = new ContentDialog
        {
            Title = Field(share, "sessionTitle"), XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
            PrimaryButtonText = AppStrings.Current[AppStringKeys.NativeSaveGuestAccess], CloseButtonText = AppStrings.Current[AppStringKeys.NativeCancel],
            Content = new ScrollViewer { Content = form, MaxHeight = XamlRoot.Size.Height * 0.6 }
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || Token.IsCancellationRequested) return;
        var viewerPluginAccess = mode.SelectedIndex switch { 1 => "custom", 2 => "all", _ => "none" };
        var viewerPlugins = choices.Select(pair => new
        {
            plugin = pair.Key, mode = "selected",
            endpoints = pair.Value.Where(check => check.IsChecked == true).Select(check => (string)check.Content).ToArray()
        }).Where(row => row.endpoints.Length > 0).ToArray();
        var current = await Api.LiveshareSharesListAsync(new { }, Token);
        var match = current.GetProperty("shares").EnumerateArray().FirstOrDefault(row => Field(row, "shareId") == shareId);
        if (match.ValueKind != JsonValueKind.Object || Field(match, "viewerPluginAccess") != access ||
            match.GetProperty("viewerPlugins").GetRawText() != original.GetRawText())
        {
            Notice(AppStrings.Current[AppStringKeys.NativeSharingPermissionsChangedRefreshAndSelectAgain]);
            return;
        }
        object request = viewerPluginAccess == "custom" ? new { shareId, viewerPluginAccess, viewerPlugins }
            : new { shareId, viewerPluginAccess };
        var saved = await Api.LiveshareSharesSetCapabilitiesAsync(new { request }, Token);
        await LoadAsync();
        Notice(Field(saved, "viewerPluginAccess") == viewerPluginAccess ? AppStrings.Current[AppStringKeys.NativeGuestAccessSaved] : AppStrings.Current[AppStringKeys.NativeVerifyGuestAccess]);
    }
}
