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
    private static readonly FontFamily MonoFont = new("Cascadia Code, Consolas, Courier New");

    public Border BuildMessageCard(NativeConversationMessage message, int fontSize, bool first,
        FrameworkElement? surface = null)
    {
        var user = message.Role == MessageRole.User;
        var assistant = message.Role == MessageRole.Assistant;
        var root = new Border
        {
            HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
            MaxWidth = user ? 580 : double.PositiveInfinity,
            Padding = user ? new Thickness(16, 8, 16, 8) : new Thickness(0),
            Background = user ? colors.Tint : null,
            CornerRadius = new CornerRadius(12),
        };
        var stack = new StackPanel { Spacing = 10 };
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

    private FrameworkElement AgentMark()
    {
        var mark = new Grid { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        var image = new Image();
        var fallback = new TextBlock { Text = "M", FontSize = 17, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, Foreground = colors.Accent };
        mark.Children.Add(image);
        mark.Children.Add(fallback);
        void Refresh()
        {
            var name = mark.ActualTheme == ElementTheme.Dark ? "misi-dark.png" : "misi-light.png";
            var asset = Path.Combine(AppContext.BaseDirectory, "Assets", "Brand", name);
            image.Source = File.Exists(asset) ? new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(asset)) : null;
            fallback.Visibility = image.Source == null ? Visibility.Visible : Visibility.Collapsed;
        }
        mark.Loaded += (_, _) => Refresh();
        mark.ActualThemeChanged += (_, _) => Refresh();
        return mark;
    }

    /// <summary>Append runs in place until the durable message supplies the complete Markdown.</summary>
    internal sealed class LiveContent
    {
        private readonly Paragraph _reasoning = new();
        private readonly Paragraph _answer = new();
        private readonly Expander _details;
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
                _reasoning.Inlines.Add(new Run { Text = reasoning });
                _reasoningLength += reasoning.Length;
            }
            var answer = message.ReadDelta(_answerLength, reasoning: false);
            if (answer.Length > 0)
            {
                _answer.Inlines.Add(new Run { Text = answer });
                _answerLength += answer.Length;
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
            FontSize = heading.Level switch { 1 => 19, 2 => 16.5, 3 => 15, _ => 14 },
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

    private static UIElement RenderCodeBlock(CodeBlock code)
    {
        var container = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(44, 128, 128, 128)),
            Background = new SolidColorBrush(Color.FromArgb(26, 0, 0, 0)),
        };

        var outer = new StackPanel();
        var topBar = new Grid
        {
            Padding = new Thickness(10, 4, 6, 4),
            Background = new SolidColorBrush(Color.FromArgb(20, 128, 128, 128)),
        };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var langLabel = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(code.Language) ? "text" : code.Language,
            FontFamily = MonoFont,
            FontSize = 11,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var copyBtn = new Button
        {
            Content = "复制",
            FontSize = 11,
            Padding = new Thickness(8, 2, 8, 2),
        };
        copyBtn.Click += (_, _) => CopyText(code.Code);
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
                IsTextSelectionEnabled = true,
            },
        };
        outer.Children.Add(scroller);
        container.Child = outer;
        return container;
    }

    private static UIElement RenderDiffBlock(DiffBlock diff)
    {
        var container = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(52, 128, 128, 128)),
            Background = new SolidColorBrush(Color.FromArgb(26, 0, 0, 0)),
        };

        var outer = new StackPanel();
        var topBar = new Grid
        {
            Padding = new Thickness(10, 4, 6, 4),
            Background = new SolidColorBrush(Color.FromArgb(24, 128, 128, 128)),
        };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.Children.Add(new TextBlock
        {
            Text = $"DIFF · {diff.Header}",
            FontFamily = MonoFont,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Opacity = 0.8,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var copyBtn = new Button { Content = "复制差异", FontSize = 11, Padding = new Thickness(8, 2, 8, 2) };
        copyBtn.Click += (_, _) => CopyText(string.Join('\n', diff.Lines.Select(l => l.Text)));
        Grid.SetColumn(copyBtn, 1);
        topBar.Children.Add(copyBtn);
        outer.Children.Add(topBar);

        var linesStack = new StackPanel { Padding = new Thickness(0, 4, 0, 4) };
        foreach (var line in diff.Lines)
        {
            var bg = line.Kind switch
            {
                DiffLineKind.Added => new SolidColorBrush(Color.FromArgb(46, 34, 197, 94)),
                DiffLineKind.Removed => new SolidColorBrush(Color.FromArgb(46, 239, 68, 68)),
                DiffLineKind.HunkHeader => new SolidColorBrush(Color.FromArgb(34, 59, 130, 246)),
                _ => new SolidColorBrush(Colors.Transparent),
            };
            var fg = line.Kind switch
            {
                DiffLineKind.Added => new SolidColorBrush(Color.FromArgb(255, 74, 222, 128)),
                DiffLineKind.Removed => new SolidColorBrush(Color.FromArgb(255, 248, 113, 113)),
                DiffLineKind.HunkHeader => new SolidColorBrush(Color.FromArgb(255, 96, 165, 250)),
                _ => null,
            };

            var tb = new TextBlock
            {
                Text = line.Text,
                FontFamily = MonoFont,
                FontSize = 12,
                IsTextSelectionEnabled = true,
            };
            if (fg is not null) tb.Foreground = fg;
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
            details.Children.Add(new TextBlock { Text = "输入", FontSize = 10, FontWeight = FontWeights.SemiBold, Opacity = 0.6 });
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
            details.Children.Add(new TextBlock { Text = "输出", FontSize = 10, FontWeight = FontWeights.SemiBold, Opacity = 0.6 });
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
        toggle.Click += (_, _) => details.Visibility = toggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        panel.Children.Add(toggle);
        panel.Children.Add(details);
        return panel;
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
