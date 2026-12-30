using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Rendering;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace Misi.Native.App;

internal sealed record TranscriptColors(Brush Ink, Brush Secondary, Brush Surface, Brush Card,
    Brush Line, Brush Outline, Brush Tint, Brush Accent, Brush Success, Brush Warning, Brush Danger);

internal sealed class NativeMessageRenderer(TranscriptColors colors)
{
    internal sealed record ToolSnapshot(ToolCallBlock[] Calls);
    private const int LargeDiffLineThreshold = 100;
    private static readonly FontFamily MonoFont = new("Cascadia Code, Consolas, Courier New");
    private readonly SolidColorBrush _diffAddedBg = new(Color.FromArgb(30, 45, 119, 94));
    private readonly SolidColorBrush _diffRemovedBg = new(Color.FromArgb(30, 168, 77, 69));
    private readonly SolidColorBrush _transparentBrush = new(Colors.Transparent);
    private readonly Dictionary<string, Microsoft.UI.Xaml.Media.Imaging.BitmapImage?> _brandMarkCache = new(StringComparer.OrdinalIgnoreCase);

    public Border BuildMessageCard(NativeConversationMessage message, int fontSize, bool first,
        FrameworkElement? surface = null)
    {
        var user = message.Role == MessageRole.User;
        var assistant = message.Role == MessageRole.Assistant;
        var root = new Border
        {
            HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
            MaxWidth = user ? 580 : double.PositiveInfinity,
            Padding = user ? new Thickness(18, 12, 18, 12) : new Thickness(0),
            Background = user ? colors.Tint : null,
            CornerRadius = new CornerRadius(16, 16, 4, 16),
        };
        var stack = new StackPanel { Spacing = 12 };
        if (surface is not null) stack.Children.Add(surface);
        else if (message.IsStreaming && message.ToolCalls.Count == 0)
        {
            var live = new LiveContent(stack, fontSize);
            live.Append(message);
            root.Tag = live;
        }
        else
        {
            foreach (var block in message.Blocks)
                stack.Children.Add(RenderBlock(block, fontSize));
            if (message.ToolCalls.Count > 0) root.Tag = new ToolSnapshot(message.ToolCalls.ToArray());
        }
        if (assistant)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            if (first) row.Children.Add(AgentMark());
            Grid.SetColumn(stack, 1);
            row.Children.Add(stack);
            root.Child = row;
        }
        else root.Child = stack;
        return root;
    }

    private Microsoft.UI.Xaml.Media.Imaging.BitmapImage? GetBrandMarkBitmap(bool dark)
    {
        var name = dark ? "misi-dark.png" : "misi-light.png";
        if (_brandMarkCache.TryGetValue(name, out var cached)) return cached;
        var asset = Path.Combine(AppContext.BaseDirectory, "Assets", "Brand", name);
        var bitmap = File.Exists(asset) ? new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(asset)) : null;
        _brandMarkCache[name] = bitmap;
        return bitmap;
    }

    private FrameworkElement AgentMark()
    {
        var mark = new Grid { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        var image = new Image();
        var fallback = new TextBlock { Text = "M", FontSize = 17, FontWeight = FontWeights.Medium,
            HorizontalAlignment = HorizontalAlignment.Center, Foreground = colors.Accent };
        mark.Children.Add(image);
        mark.Children.Add(fallback);
        void Refresh()
        {
            var bitmap = GetBrandMarkBitmap(mark.ActualTheme == ElementTheme.Dark);
            image.Source = bitmap;
            fallback.Visibility = bitmap == null ? Visibility.Visible : Visibility.Collapsed;
        }
        mark.Loaded += (_, _) => Refresh();
        mark.ActualThemeChanged += (_, _) => Refresh();
        return mark;
    }

    /// <summary>Append runs in place until the durable message supplies the complete Markdown.</summary>
    internal sealed class LiveContent
    {
        private const int MaxRunChars = 4096;
        private readonly Paragraph _reasoning = new();
        private readonly Paragraph _answer = new();
        private readonly Expander _details;
        private Run? _reasoningTail;
        private Run? _answerTail;
        private int _reasoningLength;
        private int _answerLength;

        public LiveContent(StackPanel parent, int fontSize)
        {
            var reasoning = new RichTextBlock { FontSize = 12, IsTextSelectionEnabled = true };
            reasoning.Blocks.Add(_reasoning);
            _details = new Expander
            {
                Header = "正在思考…", Content = reasoning,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Visibility = Visibility.Collapsed,
            };
            parent.Children.Add(_details);
            var answer = new RichTextBlock { FontSize = fontSize, IsTextSelectionEnabled = true };
            answer.Blocks.Add(_answer);
            parent.Children.Add(answer);
        }

        public void Append(NativeConversationMessage message)
        {
            var reasoning = message.ReadDelta(_reasoningLength, reasoning: true);
            if (reasoning.Length > 0)
            {
                _details.Visibility = Visibility.Visible;
                AppendChunked(_reasoning, ref _reasoningTail, reasoning);
                _reasoningLength += reasoning.Length;
            }
            var answer = message.ReadDelta(_answerLength, reasoning: false);
            if (answer.Length > 0)
            {
                AppendChunked(_answer, ref _answerTail, answer);
                _answerLength += answer.Length;
            }
        }

        private static void AppendChunked(Paragraph paragraph, ref Run? tail, string delta)
        {
            var offset = 0;
            while (offset < delta.Length)
            {
                if (tail is null || tail.Text.Length >= MaxRunChars)
                {
                    var take = Math.Min(MaxRunChars, delta.Length - offset);
                    if (offset + take < delta.Length && take > 1 && char.IsHighSurrogate(delta[offset + take - 1]))
                        take--;
                    tail = new Run { Text = offset == 0 && take == delta.Length ? delta : delta.Substring(offset, take) };
                    paragraph.Inlines.Add(tail);
                    offset += take;
                }
                else
                {
                    var space = MaxRunChars - tail.Text.Length;
                    var take = Math.Min(space, delta.Length - offset);
                    if (offset + take < delta.Length && take > 1 && char.IsHighSurrogate(delta[offset + take - 1]))
                        take--;
                    tail.Text += offset == 0 && take == delta.Length ? delta : delta.Substring(offset, take);
                    offset += take;
                }
            }
        }
    }

    internal UIElement RenderBlock(NativeContentBlock block, int fontSize) => block switch
    {
        ThinkingBlock thinking => RenderThinking(thinking),
        HeadingBlock heading => RenderHeading(heading),
        ParagraphBlock paragraph => RenderParagraph(paragraph, fontSize),
        CodeBlock code => RenderCodeBlock(code),
        DiffBlock diff => RenderDiffBlock(diff),
        ToolCallBlock tool => RenderToolCard(tool),
        _ => new TextBlock { Text = block.ToString() ?? string.Empty },
    };

    private static UIElement RenderThinking(ThinkingBlock thinking)
    {
        var expander = new Expander
        {
            Header = thinking.IsStreaming ? "正在思考…" : "思考过程",
            IsExpanded = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new TextBlock
            {
                Text = thinking.Text,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                FontSize = 12,
                Opacity = 0.78,
            },
        };
        return expander;
    }

    private static UIElement RenderHeading(HeadingBlock heading)
    {
        return new TextBlock
        {
            Text = heading.Text,
            FontSize = heading.Level switch { 1 => 22, 2 => 18, 3 => 16, _ => 14 },
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Margin = new Thickness(0, 4, 0, 0),
        };
    }

    private UIElement RenderParagraph(ParagraphBlock paragraph, int fontSize)
    {
        var rtb = new RichTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            FontSize = fontSize,
            LineHeight = fontSize + 8, Foreground = colors.Ink,
        };
        var p = new Paragraph();
        // Lightweight inline `code` span highlighting
        var parts = paragraph.Text.Split('`');
        for (var i = 0; i < parts.Length; i++)
        {
            if (string.IsNullOrEmpty(parts[i])) continue;
            var run = new Run { Text = parts[i] };
            if (i % 2 == 1)
            {
                run.FontFamily = MonoFont;
                run.FontSize = 12.5;
            }
            p.Inlines.Add(run);
        }
        rtb.Blocks.Add(p);
        return rtb;
    }

    private UIElement RenderCodeBlock(CodeBlock code)
    {
        var container = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            BorderBrush = colors.Line,
            Background = colors.Card,
        };

        var outer = new StackPanel();
        var topBar = new Grid
        {
            Padding = new Thickness(14, 8, 8, 8),
            BorderBrush = colors.Line,
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var langLabel = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(code.Language) ? "text" : code.Language,
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = colors.Secondary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var copyBtn = NativeStyles.ApplySecondary(new Button
        {
            Content = "复制",
            FontSize = 11,
            MinHeight = 24,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 2, 8, 2),
        });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(copyBtn, "复制代码");
        copyBtn.Click += async (_, _) => await CopyWithFeedbackAsync(copyBtn, "复制", code.Code);
        Grid.SetColumn(copyBtn, 1);
        topBar.Children.Add(langLabel);
        topBar.Children.Add(copyBtn);
        outer.Children.Add(topBar);

        var lines = code.Code.Split('\n');
        var numbered = string.Join('\n', lines.Select((line, idx) => $"{idx + 1,4}  {line}"));
        var scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(10, 8, 10, 8),
            Content = new TextBlock
            {
                Text = numbered,
                FontFamily = MonoFont,
                FontSize = 12,
                Foreground = colors.Ink,
                IsTextSelectionEnabled = true,
            },
        };
        outer.Children.Add(scroller);
        container.Child = outer;
        return container;
    }

    private UIElement RenderDiffBlock(DiffBlock diff)
    {
        var container = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            BorderBrush = colors.Line,
            Background = colors.Card,
        };

        var outer = new StackPanel();
        var topBar = new Grid
        {
            Padding = new Thickness(14, 8, 8, 8),
            BorderBrush = colors.Line,
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.Children.Add(new TextBlock
        {
            Text = $"DIFF · {diff.Header}",
            FontFamily = MonoFont,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Foreground = colors.Secondary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var copyBtn = NativeStyles.ApplySecondary(new Button
        {
            Content = "复制差异",
            FontSize = 11,
            MinHeight = 24,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 2, 8, 2),
        });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(copyBtn, "复制差异");
        copyBtn.Click += async (_, _) => await CopyWithFeedbackAsync(copyBtn, "复制差异", string.Join('\n', diff.Lines.Select(l => l.Text)));
        Grid.SetColumn(copyBtn, 1);
        topBar.Children.Add(copyBtn);
        outer.Children.Add(topBar);

        if (diff.Lines.Count > LargeDiffLineThreshold)
        {
            var rtb = new RichTextBlock
            {
                FontFamily = MonoFont,
                FontSize = 12,
                IsTextSelectionEnabled = true,
                TextWrapping = TextWrapping.NoWrap,
                Padding = new Thickness(10, 6, 10, 6),
            };
            var paragraph = new Paragraph();
            var sb = new System.Text.StringBuilder();
            DiffLineKind? currentKind = null;

            void FlushRun()
            {
                if (sb.Length == 0 || !currentKind.HasValue) return;
                paragraph.Inlines.Add(new Run
                {
                    Text = sb.ToString(),
                    Foreground = DiffForeground(currentKind.Value),
                });
                sb.Clear();
            }

            for (var i = 0; i < diff.Lines.Count; i++)
            {
                var line = diff.Lines[i];
                if (currentKind.HasValue && currentKind.Value != line.Kind)
                {
                    FlushRun();
                }
                currentKind = line.Kind;
                sb.Append(line.Text);
                if (i + 1 < diff.Lines.Count) sb.Append('\n');
            }
            FlushRun();
            rtb.Blocks.Add(paragraph);

            outer.Children.Add(new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = 560,
                Content = rtb,
            });
            container.Child = outer;
            return container;
        }

        var linesStack = new StackPanel { Padding = new Thickness(0, 4, 0, 4) };
        foreach (var line in diff.Lines)
        {
            var bg = line.Kind switch
            {
                DiffLineKind.Added => _diffAddedBg,
                DiffLineKind.Removed => _diffRemovedBg,
                DiffLineKind.HunkHeader => colors.Tint,
                _ => _transparentBrush,
            };
            var fg = DiffForeground(line.Kind);

            var tb = new TextBlock
            {
                Text = line.Text,
                FontFamily = MonoFont,
                FontSize = 12,
                Foreground = fg,
                IsTextSelectionEnabled = true,
            };
            linesStack.Children.Add(new Border
            {
                Background = bg,
                Padding = new Thickness(10, 1, 10, 1),
                Child = tb,
            });
        }

        outer.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = linesStack,
        });
        container.Child = outer;
        return container;
    }

    private Brush DiffForeground(DiffLineKind kind) => kind switch
    {
        DiffLineKind.Added => colors.Success,
        DiffLineKind.Removed => colors.Danger,
        DiffLineKind.HunkHeader => colors.Accent,
        _ => colors.Ink,
    };

    private UIElement RenderToolCard(ToolCallBlock tool)
    {
        var statusText = tool.ToolName switch
        {
            "load_tools" => tool.IsError ? "工具加载失败" : tool.IsCompleted ? "已加载工具" : "正在加载工具",
            "render_ui" => tool.IsError ? "交互界面加载失败" : tool.IsCompleted || tool.SurfaceCreated ? "已显示交互界面" : "正在准备交互界面",
            "update_ui" => tool.IsError ? "交互界面更新失败" : tool.IsCompleted ? "已更新交互界面" : "正在更新交互界面",
            _ => $"{(tool.IsError ? "执行失败" : tool.IsCompleted ? "已完成" : "执行中")} · {tool.ToolName}",
        };
        var details = new StackPanel { Spacing = 6 };
        if (!string.IsNullOrWhiteSpace(tool.ArgumentsPreview))
        {
            details.Children.Add(new TextBlock { Text = "输入", FontSize = 11, FontWeight = FontWeights.Medium, Foreground = colors.Secondary });
            details.Children.Add(new TextBlock
            {
                Text = Truncate(tool.ArgumentsPreview, 2000),
                FontFamily = MonoFont,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            });
        }
        if (!string.IsNullOrWhiteSpace(tool.OutputPreview))
        {
            details.Children.Add(new TextBlock { Text = "输出", FontSize = 11, FontWeight = FontWeights.Medium, Foreground = colors.Secondary });
            details.Children.Add(new TextBlock
            {
                Text = Truncate(tool.OutputPreview, 4000),
                FontFamily = MonoFont,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            });
        }

        var panel = new StackPanel { Spacing = 6 };
        var toggle = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
        {
            Padding = new Thickness(12, 4, 12, 4), MinHeight = 28,
            BorderBrush = colors.Line, Background = colors.Card, CornerRadius = new CornerRadius(16),
            Content = new TextBlock { Text = $"{statusText}  ⌄", TextWrapping = TextWrapping.Wrap,
                FontSize = 12, Foreground = tool.IsError ? colors.Danger : colors.Secondary },
        };
        details.Visibility = Visibility.Collapsed;
        toggle.Click += (_, _) =>
        {
            var opening = toggle.IsChecked == true;
            details.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
            if (opening) NativeMotion.AnimateEnter(details, 6f);
        };
        panel.Children.Add(toggle);
        panel.Children.Add(details);
        return panel;
    }

    private static async Task CopyWithFeedbackAsync(Button button, string originalLabel, string text)
    {
        CopyText(text);
        button.Content = "已复制";
        await Task.Delay(1500);
        if (Equals(button.Content, "已复制")) button.Content = originalLabel;
    }

    private static void CopyText(string text)
    {
        var pkg = new DataPackage();
        pkg.SetText(text);
        Clipboard.SetContent(pkg);
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "\n…（已截断）";
}
