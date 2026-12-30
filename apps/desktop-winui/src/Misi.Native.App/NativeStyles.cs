using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Misi.Native.App;

/// <summary>
/// Centralized WinUI 3 style helpers referencing theme-reactive App.xaml styles and
/// stripping default TextBox/ComboBox template chrome inside custom surfaces.
/// </summary>
internal static class NativeStyles
{
    private static readonly SolidColorBrush Clear = new(Colors.Transparent);

    internal static T ApplyStyle<T>(T control, string resourceKey) where T : Control
    {
        if (Application.Current?.Resources is { } resources
            && resources.TryGetValue(resourceKey, out var value)
            && value is Style style)
        {
            control.Style = style;
        }
        return control;
    }

    internal static Button ApplyPrimary(Button button)
    {
        ApplyStyle(button, "MisiPrimaryButtonStyle");
        button.ClearValue(Control.BackgroundProperty);
        button.ClearValue(Control.ForegroundProperty);
        button.ClearValue(Control.BorderBrushProperty);
        button.ClearValue(Control.BorderThicknessProperty);
        return button;
    }

    internal static Button ApplyDanger(Button button)
    {
        ApplyStyle(button, "MisiDangerButtonStyle");
        button.ClearValue(Control.BackgroundProperty);
        button.ClearValue(Control.ForegroundProperty);
        button.ClearValue(Control.BorderBrushProperty);
        button.ClearValue(Control.BorderThicknessProperty);
        return button;
    }

    internal static Button ApplySecondary(Button button)
    {
        ApplyStyle(button, "MisiSecondaryButtonStyle");
        button.ClearValue(Control.BackgroundProperty);
        button.ClearValue(Control.ForegroundProperty);
        button.ClearValue(Control.BorderBrushProperty);
        button.ClearValue(Control.BorderThicknessProperty);
        return button;
    }

    internal static Button ApplyDangerOutline(Button button)
    {
        ApplyStyle(button, "MisiDangerOutlineButtonStyle");
        button.ClearValue(Control.BackgroundProperty);
        button.ClearValue(Control.ForegroundProperty);
        button.ClearValue(Control.BorderBrushProperty);
        button.ClearValue(Control.BorderThicknessProperty);
        return button;
    }

    internal static Button ApplyGhost(Button button)
    {
        ApplyStyle(button, "MisiGhostButtonStyle");
        button.ClearValue(Control.BackgroundProperty);
        button.ClearValue(Control.ForegroundProperty);
        button.ClearValue(Control.BorderBrushProperty);
        button.ClearValue(Control.BorderThicknessProperty);
        return button;
    }

    internal static Button ApplySelectedPill(Button button)
    {
        ApplyStyle(button, "MisiSelectedPillButtonStyle");
        button.ClearValue(Control.BackgroundProperty);
        button.ClearValue(Control.ForegroundProperty);
        button.ClearValue(Control.BorderBrushProperty);
        button.ClearValue(Control.BorderThicknessProperty);
        return button;
    }

    internal static Button ApplyRailSelected(Button button)
    {
        ApplyStyle(button, "MisiRailSelectedButtonStyle");
        button.ClearValue(Control.BackgroundProperty);
        button.ClearValue(Control.ForegroundProperty);
        button.ClearValue(Control.BorderBrushProperty);
        button.ClearValue(Control.BorderThicknessProperty);
        return button;
    }

    internal static Button ApplyCardButton(Button button)
    {
        ApplyStyle(button, "MisiCardButtonStyle");
        button.ClearValue(Control.BackgroundProperty);
        button.ClearValue(Control.ForegroundProperty);
        button.ClearValue(Control.BorderBrushProperty);
        button.ClearValue(Control.BorderThicknessProperty);
        return button;
    }

    internal static Button ApplyMicroButton(Button button)
    {
        ApplyStyle(button, "MisiMicroButtonStyle");
        button.ClearValue(Control.BackgroundProperty);
        button.ClearValue(Control.ForegroundProperty);
        button.ClearValue(Control.BorderBrushProperty);
        button.ClearValue(Control.BorderThicknessProperty);
        return button;
    }

    /// <summary>
    /// Removes all WinUI 3 default TextBox borders, background fills, and the thick bottom focus
    /// accent line across Normal, PointerOver, Focused, and Disabled visual states so an embedded
    /// input (composer or document paper) lets its outer card own the single focus ring.
    /// </summary>
    internal static TextBox ApplyBorderlessTextBox(TextBox box)
    {
        var zero = new Thickness(0);
        box.BorderThickness = zero;
        box.BorderBrush = Clear;
        box.Background = Clear;
        box.UseSystemFocusVisuals = false;
        box.FocusVisualPrimaryThickness = zero;
        box.FocusVisualSecondaryThickness = zero;

        var r = box.Resources;
        r["TextControlBackground"] = Clear;
        r["TextControlBackgroundPointerOver"] = Clear;
        r["TextControlBackgroundFocused"] = Clear;
        r["TextControlBackgroundDisabled"] = Clear;
        r["TextControlBorderBrush"] = Clear;
        r["TextControlBorderBrushPointerOver"] = Clear;
        r["TextControlBorderBrushFocused"] = Clear;
        r["TextControlBorderBrushDisabled"] = Clear;
        r["TextControlBorderThemeThickness"] = zero;
        r["TextControlBorderThemeThicknessFocused"] = zero;
        r["TextControlElevationBorderBrush"] = Clear;
        r["TextControlElevationBorderFocusedBrush"] = Clear;
        return box;
    }

    /// <summary>
    /// Configures a borderless compact toolbar ComboBox (e.g. workspace picker inside the composer)
    /// with theme-reactive wash hover/press states and balanced compact padding.
    /// </summary>
    internal static ComboBox ApplyToolbarComboBox(ComboBox combo)
    {
        combo.Height = 32;
        combo.MinHeight = 32;
        combo.MinWidth = 0;
        combo.CornerRadius = new CornerRadius(8);
        combo.BorderThickness = new Thickness(0);
        combo.BorderBrush = Clear;
        combo.Background = Clear;
        combo.Padding = new Thickness(8, 5, 6, 5);
        combo.VerticalAlignment = VerticalAlignment.Center;

        var lightHover = new SolidColorBrush(NativeMotion.FromRgb(0xEDEEF0));
        var lightPressed = new SolidColorBrush(NativeMotion.FromRgb(0xE3E5EA));
        var darkHover = new SolidColorBrush(NativeMotion.FromRgb(0x272B34));
        var darkPressed = new SolidColorBrush(NativeMotion.FromRgb(0x313642));

        var light = new ResourceDictionary
        {
            ["ComboBoxBackground"] = Clear,
            ["ComboBoxBackgroundUnfocused"] = Clear,
            ["ComboBoxBackgroundFocused"] = Clear,
            ["ComboBoxBackgroundDisabled"] = Clear,
            ["ComboBoxBackgroundPointerOver"] = lightHover,
            ["ComboBoxBackgroundPressed"] = lightPressed,
            ["ComboBoxBorderBrush"] = Clear,
            ["ComboBoxBorderBrushPointerOver"] = Clear,
            ["ComboBoxBorderBrushPressed"] = Clear,
            ["ComboBoxBorderBrushDisabled"] = Clear,
            ["ComboBoxBackgroundBorderBrushFocused"] = Clear,
            ["ComboBoxBackgroundBorderBrushUnfocused"] = Clear,
        };
        var dark = new ResourceDictionary
        {
            ["ComboBoxBackground"] = Clear,
            ["ComboBoxBackgroundUnfocused"] = Clear,
            ["ComboBoxBackgroundFocused"] = Clear,
            ["ComboBoxBackgroundDisabled"] = Clear,
            ["ComboBoxBackgroundPointerOver"] = darkHover,
            ["ComboBoxBackgroundPressed"] = darkPressed,
            ["ComboBoxBorderBrush"] = Clear,
            ["ComboBoxBorderBrushPointerOver"] = Clear,
            ["ComboBoxBorderBrushPressed"] = Clear,
            ["ComboBoxBorderBrushDisabled"] = Clear,
            ["ComboBoxBackgroundBorderBrushFocused"] = Clear,
            ["ComboBoxBackgroundBorderBrushUnfocused"] = Clear,
        };
        combo.Resources.ThemeDictionaries["Light"] = light;
        combo.Resources.ThemeDictionaries["Dark"] = dark;
        return combo;
    }
}
