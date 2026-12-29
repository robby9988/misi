using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Experience;

namespace Misi.Native.App;

internal enum OnboardingFollowUp
{
    None,
    Account,
}

/// <summary>First-run getting-started guide shown once the main window is ready.</summary>
internal static class OnboardingDialog
{
    public static ContentDialog Create(
        AppStrings strings,
        bool closeToTray,
        bool trayAvailable,
        Action<bool> onCloseToTrayChanged,
        Action<OnboardingFollowUp> onFollowUp)
    {
        string T(string key) => strings.Get(key);

        var panel = new StackPanel { Spacing = 14, MinWidth = 380, MaxWidth = 460 };
        panel.Children.Add(new TextBlock { Text = T(AppStringKeys.OnboardingIntro), TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });

        void Section(string titleKey, string bodyKey, FrameworkElement? extra = null)
        {
            var section = new StackPanel { Spacing = 4 };
            section.Children.Add(new TextBlock { Text = T(titleKey), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            section.Children.Add(new TextBlock { Text = T(bodyKey), TextWrapping = TextWrapping.Wrap, Opacity = 0.85, FontSize = 13 });
            if (extra is not null) section.Children.Add(extra);
            panel.Children.Add(section);
        }

        var dialog = new ContentDialog
        {
            Title = T(AppStringKeys.OnboardingTitle),
            PrimaryButtonText = T(AppStringKeys.OnboardingDone),
            CloseButtonText = T(AppStringKeys.OnboardingLater),
            DefaultButton = ContentDialogButton.Primary,
        };

        var account = new Button { Content = T(AppStringKeys.OnboardingAccountAction), FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
        account.Click += (_, _) =>
        {
            onFollowUp(OnboardingFollowUp.Account);
            dialog.Hide();
        };
        Section(AppStringKeys.OnboardingAccountTitle, AppStringKeys.OnboardingAccountBody, account);
        Section(AppStringKeys.OnboardingVoiceTitle, AppStringKeys.OnboardingVoiceBody);
        Section(AppStringKeys.OnboardingSnapTitle, AppStringKeys.OnboardingSnapBody);

        var tray = new ToggleSwitch
        {
            IsOn = closeToTray,
            IsEnabled = trayAvailable,
            OnContent = T(AppStringKeys.OnboardingTrayToggle),
            OffContent = T(AppStringKeys.OnboardingTrayToggle),
            Margin = new Thickness(0, 4, 0, 0),
        };
        tray.Toggled += (_, _) => onCloseToTrayChanged(tray.IsOn);
        Section(AppStringKeys.OnboardingTrayTitle, AppStringKeys.OnboardingTrayBody, tray);
        Section(AppStringKeys.OnboardingDropTitle, AppStringKeys.OnboardingDropBody);

        panel.Children.Add(new TextBlock { Text = T(AppStringKeys.OnboardingReopenHint), FontSize = 12, Opacity = 0.65, TextWrapping = TextWrapping.Wrap });
        dialog.Content = new ScrollViewer { Content = panel, MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return dialog;
    }
}
