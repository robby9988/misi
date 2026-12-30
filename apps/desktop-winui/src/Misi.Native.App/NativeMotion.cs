using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Experience;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Misi.Native.App;

/// <summary>
/// WinUI 3 native compositor motion, optical numeral runs, and layered duotone icon helpers.
/// Uses Microsoft.UI.Composition (Windows App SDK 1.8) and respects UISettings.AnimationsEnabled.
/// </summary>
internal static class NativeMotion
{
    private static readonly UISettings? UiSettings = TryCreateUiSettings();

    private static UISettings? TryCreateUiSettings()
    {
        try { return new UISettings(); }
        catch (Exception)
        {
            // Unpackaged headless or restricted environments may not expose WinRT UISettings.
            return null;
        }
    }

    internal static bool AnimationsEnabled
    {
        get
        {
            if (UiSettings is null) return true;
            try { return UiSettings.AnimationsEnabled; }
            catch (Exception)
            {
                // Fall back to animations enabled if the system query fails transiently.
                return true;
            }
        }
    }

    internal static Color FromRgb(uint rgb, byte alpha = 255) =>
        Color.FromArgb(alpha, (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));

    /// <summary>Runs a gentle spring translate-and-fade entrance on the compositor thread when animations are enabled.</summary>
    internal static void AnimateEnter(UIElement element, float offsetY = 10f, bool fade = true)
    {
        if (!AnimationsEnabled)
        {
            element.Translation = Vector3.Zero;
            if (fade) element.Opacity = 1;
            return;
        }

        try
        {
            var compositor = CompositionTarget.GetCompositorForCurrentThread();
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            element.Translation = new Vector3(0, offsetY, 0);

            var spring = compositor.CreateSpringVector3Animation();
            spring.Target = "Translation";
            spring.InitialValue = new Vector3(0, offsetY, 0);
            spring.FinalValue = Vector3.Zero;
            spring.DampingRatio = 0.82f;
            spring.Period = TimeSpan.FromMilliseconds(46);
            element.StartAnimation(spring);

            if (fade)
            {
                element.Opacity = 0;
                var opacity = compositor.CreateScalarKeyFrameAnimation();
                opacity.Target = "Opacity";
                opacity.InsertKeyFrame(0f, 0f);
                opacity.InsertKeyFrame(1f, 1f);
                opacity.Duration = TimeSpan.FromMilliseconds(180);
                element.StartAnimation(opacity);
            }
        }
        catch (Exception)
        {
            // Keep final layout intact if compositor target is unavailable during teardown or off-tree init.
            element.Translation = Vector3.Zero;
            if (fade) element.Opacity = 1;
        }
    }

    /// <summary>Slides a bottom drawer or toast overlay into view using a crisp spring animation.</summary>
    internal static void AnimateDrawerOpen(UIElement element, float fromY = 20f) =>
        AnimateEnter(element, offsetY: fromY, fade: true);

    /// <summary>Adds subtle compositor-only hover lift and press settle to elevated cards and shortcut tiles.</summary>
    internal static void AttachInteractiveLift(UIElement element, float hoverOffsetY = -1.5f)
    {
        void SpringTo(float y)
        {
            if (!AnimationsEnabled)
            {
                element.Translation = Vector3.Zero;
                return;
            }

            try
            {
                var compositor = CompositionTarget.GetCompositorForCurrentThread();
                ElementCompositionPreview.SetIsTranslationEnabled(element, true);
                var spring = compositor.CreateSpringVector3Animation();
                spring.Target = "Translation";
                spring.FinalValue = new Vector3(0, y, 0);
                spring.DampingRatio = 0.78f;
                spring.Period = TimeSpan.FromMilliseconds(40);
                element.StartAnimation(spring);
            }
            catch (Exception)
            {
                // Non-fatal: hover lift is purely decorative.
                element.Translation = Vector3.Zero;
            }
        }

        element.PointerEntered += (_, _) => SpringTo(hoverOffsetY);
        element.PointerExited += (_, _) => SpringTo(0f);
        element.PointerPressed += (_, _) => SpringTo(0.5f);
        element.PointerReleased += (_, _) => SpringTo(hoverOffsetY);
        element.PointerCaptureLost += (_, _) => SpringTo(0f);
    }

    /// <summary>
    /// Builds a sculpted optical numeral TextBlock where prefixes, decimals, and units step down in
    /// size and contrast while the integer core stays crisp with tabular numerals.
    /// </summary>
    internal static TextBlock CreateOpticalNumeral(
        string rawValue,
        double coreSize,
        Brush primaryBrush,
        Brush secondaryBrush,
        bool lightCore = true)
    {
        var parts = OpticalNumeralParts.Split(rawValue);
        var block = new TextBlock
        {
            TextWrapping = TextWrapping.NoWrap,
            CharacterSpacing = -26,
            LineHeight = Math.Round(coreSize * 1.18),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typography.SetNumeralAlignment(block, FontNumeralAlignment.Tabular);

        if (parts.Prefix.Length > 0)
        {
            block.Inlines.Add(new Run
            {
                Text = parts.Prefix,
                FontSize = Math.Max(12, Math.Round(coreSize * 0.54)),
                FontWeight = FontWeights.Normal,
                Foreground = secondaryBrush,
            });
        }

        if (parts.Core.Length > 0)
        {
            block.Inlines.Add(new Run
            {
                Text = parts.Core,
                FontSize = coreSize,
                FontWeight = lightCore ? FontWeights.Normal : FontWeights.Medium,
                Foreground = primaryBrush,
            });
        }

        if (parts.Suffix.Length > 0)
        {
            block.Inlines.Add(new Run
            {
                Text = parts.Suffix,
                FontSize = Math.Max(12, Math.Round(coreSize * 0.56)),
                FontWeight = FontWeights.Normal,
                Foreground = secondaryBrush,
            });
        }

        return block;
    }

    /// <summary>Creates a 4-tone layered squircle duotone icon badge with translucent semantic backplate.</summary>
    internal static Border CreateDuotoneIconTile(
        string glyph,
        Brush foreground,
        Brush tintBackground,
        Brush? ringBrush = null,
        double boxSize = 28,
        double glyphSize = 14,
        double cornerRadius = 8) => new()
    {
        Width = boxSize,
        Height = boxSize,
        CornerRadius = new CornerRadius(cornerRadius),
        Background = tintBackground,
        BorderBrush = ringBrush ?? tintBackground,
        BorderThickness = new Thickness(1),
        Child = new FontIcon
        {
            Glyph = glyph,
            FontSize = glyphSize,
            Foreground = foreground,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    /// <summary>Encloses isolated icon buttons (&lt;, …, refresh) in a consistent 28x28 tactile bordered container.</summary>
    internal static Button StyleMicroButton(Button button, Brush background, Brush borderBrush, Brush foreground)
    {
        NativeStyles.ApplyMicroButton(button);
        button.Width = 28;
        button.Height = 28;
        button.MinWidth = 0;
        button.MinHeight = 0;
        button.Padding = new Thickness(0);
        button.CornerRadius = new CornerRadius(8);
        return button;
    }
}
