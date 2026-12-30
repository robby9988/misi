using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Experience;

namespace Misi.Native.App;

/// <summary>First-run getting-started guide shown once the main window is ready.</summary>
internal static class OnboardingDialog
{
    public static ContentDialog Create(
        AppStrings strings,
        bool closeToTray,
        bool trayAvailable,
        Action<bool> onCloseToTrayChanged)
    {
        string T(string key) => strings.Get(key);

        var cards = new StackPanel { Spacing = 8 };
        var panel = new StackPanel { Spacing = 10, MaxWidth = 480 };
        panel.Children.Add(new TextBlock
        {
            Text = T(AppStringKeys.OnboardingIntro),
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.82,
            FontSize = 13,
        });

        var toneUpdates = new List<Action<NativeThemePalette, byte>>();
        var cardStroke = new SolidColorBrush();
        var cardFill = new SolidColorBrush();

        void Section(string glyph, Func<NativeThemePalette, uint> toneSelector, string titleKey, string bodyKey, FrameworkElement? extra = null)
        {
            var iconBrush = new SolidColorBrush();
            var tintBrush = new SolidColorBrush();
            toneUpdates.Add((palette, alpha) =>
            {
                var rgb = toneSelector(palette);
                iconBrush.Color = NativeMotion.FromRgb(rgb);
                tintBrush.Color = NativeMotion.FromRgb(rgb, alpha);
            });

            var copy = new StackPanel { Spacing = 3 };
            copy.Children.Add(new TextBlock { Text = T(titleKey), FontWeight = FontWeights.SemiBold, FontSize = 15, TextWrapping = TextWrapping.Wrap });
            copy.Children.Add(new TextBlock { Text = T(bodyKey), TextWrapping = TextWrapping.Wrap, Opacity = 0.9, FontSize = 14 });
            if (extra is not null) copy.Children.Add(extra);

            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var badge = NativeMotion.CreateDuotoneIconTile(glyph, iconBrush, tintBrush, null, 36, 16, 10);
            badge.VerticalAlignment = VerticalAlignment.Top;
            row.Children.Add(badge);
            Grid.SetColumn(copy, 1);
            row.Children.Add(copy);

            cards.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = cardFill,
                BorderThickness = new Thickness(1),
                BorderBrush = cardStroke,
                Padding = new Thickness(12, 10, 12, 10),
                Child = row,
            });
        }

        var dialog = new ContentDialog
        {
            Title = T(AppStringKeys.OnboardingTitle),
            PrimaryButtonText = T(AppStringKeys.OnboardingAccountAction),
            CloseButtonText = T(AppStringKeys.OnboardingDone),
            DefaultButton = ContentDialogButton.None,
        };
        if (Application.Current?.Resources is { } res)
        {
            if (res.TryGetValue("MisiPrimaryButtonStyle", out var primaryStyle) && primaryStyle is Style ps)
                dialog.PrimaryButtonStyle = ps;
            if (res.TryGetValue("MisiSecondaryButtonStyle", out var secondaryStyle) && secondaryStyle is Style ss)
                dialog.CloseButtonStyle = ss;
        }

        Section("\uE77B", p => p.BlueIcon, AppStringKeys.OnboardingAccountTitle, AppStringKeys.OnboardingAccountBody);
        Section("\uE720", p => p.GreenIcon, AppStringKeys.OnboardingVoiceTitle, AppStringKeys.OnboardingVoiceBody);
        Section("\uE722", p => p.OrangeIcon, AppStringKeys.OnboardingSnapTitle, AppStringKeys.OnboardingSnapBody);

        var tray = new ToggleSwitch
        {
            IsOn = closeToTray,
            IsEnabled = trayAvailable,
            OnContent = T(AppStringKeys.OnboardingTrayToggle),
            OffContent = T(AppStringKeys.OnboardingTrayToggle),
            Margin = new Thickness(0, 4, 0, 0),
        };
        tray.Toggled += (_, _) => onCloseToTrayChanged(tray.IsOn);
        Section("\uE713", p => p.BlueIcon, AppStringKeys.OnboardingTrayTitle, AppStringKeys.OnboardingTrayBody, tray);
        Section("\uE8B7", p => p.OrangeIcon, AppStringKeys.OnboardingDropTitle, AppStringKeys.OnboardingDropBody);

        void RefreshTheme()
        {
            var dark = dialog.ActualTheme == ElementTheme.Dark;
            var palette = NativeThemePalette.For(dark);
            byte alpha = dark ? (byte)52 : (byte)32;
            cardStroke.Color = NativeMotion.FromRgb(palette.Line);
            cardFill.Color = NativeMotion.FromRgb(palette.Tray);
            foreach (var update in toneUpdates) update(palette, alpha);
        }
        RefreshTheme();
        dialog.Loaded += (_, _) => RefreshTheme();
        dialog.ActualThemeChanged += (_, _) => RefreshTheme();

        panel.Children.Add(cards);
        panel.Children.Add(new TextBlock { Text = T(AppStringKeys.OnboardingReopenHint), FontSize = 12, Opacity = 0.82, TextWrapping = TextWrapping.Wrap });
        dialog.Content = new ScrollViewer { Content = panel, MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return dialog;
    }
}
