using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Documents;
using Misi.Native.Core.Rendering;
using Windows.UI;
using Windows.UI.Text;
using FontWeights = Microsoft.UI.Text.FontWeights;

namespace Misi.Native.App;

public sealed partial class MainWindow : Window
{
    private static readonly FontFamily EditorialFont = new("Noto Serif SC, Source Han Serif SC, Georgia, SimSun");

    private void RefreshDocumentColors()
    {
        var palette = Misi.Native.Core.Experience.NativeThemePalette.For(_rootGrid.ActualTheme == ElementTheme.Dark);
        _paperCanvas.Color = NativeMotion.FromRgb(palette.PaperCanvas);
        _paperAccent.Color = NativeMotion.FromRgb(palette.PaperAccent);
        _paperAccentBorder.Color = NativeMotion.FromRgb(palette.PaperAccentBorder);
    }

    private static Task DocumentCommand(Action action)
    {
        action();
        return Task.CompletedTask;
    }

    private MenuFlyoutItem DocumentMenuItem(string text, Func<Task> action)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += async (_, _) => await DocumentActionAsync(action);
        return item;
    }

    private Button PaperButton(string label, Func<Task> action, Button? button = null)
    {
        button = NativeStyles.ApplySecondary(button ?? new Button());
        button.Content = label;
        button.Height = 30;
        button.MinHeight = 30;
        button.MinWidth = 0;
        button.FontSize = 12;
        button.CornerRadius = new CornerRadius(8);
        button.Padding = new Thickness(10, 0, 10, 0);
        button.Click += async (_, _) => await DocumentActionAsync(action);
        return button;
    }

    private void BuildDocumentWorkspace()
    {
        RefreshDocumentColors();
        _rootGrid.ActualThemeChanged += (_, _) => RefreshDocumentColors();
        DocumentHost.BorderThickness = new Thickness(1, 0, 0, 0);
        DocumentHost.BorderBrush = _lineBrush;
        DocumentHost.Background = _paperCanvas;
        DocumentHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(52) });
        DocumentHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        DocumentHost.RowDefinitions.Add(new RowDefinition());
        var bar = new Grid
        {
            Background = _surfaceBrush, BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = _lineBrush, Padding = new Thickness(10, 0, 10, 0), ColumnSpacing = 6
        };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var open = ShellButton("\uE8A5", "文档菜单");
        open.Foreground = _blueIcon;
        open.Flyout = new MenuFlyout
        {
            Items =
            {
                DocumentMenuItem("打开本机文件…", PickDocumentAsync),
                DocumentMenuItem("打开会话产物…", PickSessionDocumentAsync),
                DocumentMenuItem("使用最新回复新建文档", () => ReplaceDocumentAsync("会话草稿.md",
                    LastDocumentReply() ?? throw new InvalidDataException("当前会话没有已完成的回复"), true, "")),
                DocumentMenuItem("新建空白文档", () => ReplaceDocumentAsync("新文档", "", false, "")),
                new MenuFlyoutSeparator(),
                DocumentMenuItem("让 Misi 润色选区", () => DocumentCommand(ComposeDocumentEdit)),
                DocumentMenuItem("复制全文", () => DocumentCommand(CopyDocument)),
                DocumentMenuItem("保存副本…", SaveDocumentTextAsync),
                DocumentMenuItem("导出 Word…", () => SaveDocumentAsync(".docx")),
                DocumentMenuItem("导出 PDF…", () => SaveDocumentAsync(".pdf"))
            }
        };
        bar.Children.Add(open);
        Grid.SetColumn(_documentName, 1);
        _documentName.Foreground = _inkBrush;
        bar.Children.Add(_documentName);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(actions, 2);
        bar.Children.Add(actions);
        PaperButton("保存副本", SaveDocumentTextAsync, _documentSave);
        _documentSave.CornerRadius = new CornerRadius(8);
        _documentSave.Height = 30;
        _documentSave.MinHeight = 30;
        actions.Children.Add(_documentSave);
        PaperButton("阅读", () => DocumentCommand(() => ShowDocument(_proposal == null && !_documentReading)), _documentRead);
        PaperButton("修订", () => DocumentCommand(ReviewDocument), _documentReview);
        actions.Children.Add(new Border
        {
            Height = 30, CornerRadius = new CornerRadius(8), Background = _washBrush, Padding = new Thickness(3),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _documentRead, _documentReview } }
        });
        var outline = ShellButton("\uE8FD", "文档大纲");
        outline.Click += (_, _) => ShowDocumentOutline(outline);
        var copy = ShellButton("\uE8C8", "复制全文", () => _ = DocumentActionAsync(() => DocumentCommand(CopyDocument)));
        var word = PaperButton("导出 Word", () => SaveDocumentAsync(".docx"));
        var pdf = PaperButton("导出 PDF", () => SaveDocumentAsync(".pdf"));
        pdf.Foreground = _paperAccent;
        pdf.Background = _tintBrush;
        pdf.BorderBrush = _paperAccentBorder;
        actions.Children.Add(outline);
        actions.Children.Add(copy);
        actions.Children.Add(word);
        actions.Children.Add(pdf);
        actions.Children.Add(ShellButton("\uE711", "收起文档", CloseDocument));
        DocumentHost.Children.Add(bar);
        Grid.SetRow(_documentNotice, 1);
        _documentNotice.Foreground = _secondaryBrush;
        DocumentHost.Children.Add(_documentNotice);
        var paper = new Border
        {
            MaxWidth = 800, Background = _surfaceBrush, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), BorderBrush = _lineBrush, Child = _documentPage
        };
        _documentScroll.Content = paper;
        _documentScroll.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Grid.SetRow(_documentScroll, 2);
        DocumentHost.Children.Add(_documentScroll);
        DocumentHost.SizeChanged += (_, e) =>
        {
            var width = e.NewSize.Width;
            var narrow = width < 620;
            copy.Visibility = outline.Visibility = width < 660 ? Visibility.Collapsed : Visibility.Visible;
            word.Visibility = pdf.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            _documentSave.Visibility = width < 400 ? Visibility.Collapsed : Visibility.Visible;
            _documentScroll.Padding = new Thickness(narrow ? 10 : 28, 16, narrow ? 10 : 28, 16);
            paper.Padding = new Thickness(narrow ? 16 : 44, 32, narrow ? 16 : 44, 32);
            paper.MinHeight = Math.Max(0, e.NewSize.Height - 84 - _documentNotice.ActualHeight);
        };
        NativeStyles.ApplyBorderlessTextBox(_documentEditor);
        _documentEditor.Foreground = _inkBrush;
        _documentEditor.PlaceholderForeground = _mutedBrush;
        LabelShellControl(_documentEditor, "文档正文");
        _documentEditor.TextChanged += (_, _) => UpdateDocumentStatus();
        ShowDocument(false);
    }

    private Task SaveDocumentTextAsync() =>
        SaveDocumentAsync(_documentName.Text.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? ".txt" : ".md");

    private void ShowDocumentOutline(Button anchor)
    {
        var menu = new MenuFlyout();
        var offset = 0;
        foreach (var line in _documentEditor.Text.Split('\r'))
        {
            var title = line.TrimStart('#');
            if (title.Length < line.Length && title.StartsWith(' '))
            {
                var position = offset;
                menu.Items.Add(DocumentMenuItem(title.Trim(), () => DocumentCommand(() =>
                {
                    ShowDocument(false);
                    _documentEditor.Focus(FocusState.Programmatic);
                    _documentEditor.Select(position, line.Length);
                })));
            }
            offset += line.Length + 1;
        }
        if (menu.Items.Count == 0) DocumentNotice("使用 # 加空格标记标题后，可从大纲跳转");
        else menu.ShowAt(anchor);
    }

    private TextBlock PaperText(string text, double size = 14.5, bool mono = false) => new()
    {
        Text = text, FontSize = size, LineHeight = size >= 20 ? 30 : 26,
        FontFamily = mono ? MonoFont : EditorialFont,
        Foreground = _inkBrush, FontWeight = size > 15 ? FontWeights.Medium : FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true
    };

    private void ShowDocument(bool read)
    {
        _documentReading = read;
        _documentPage.Children.Clear();
        if (_proposal != null && read)
        {
            RenderDocumentText(_proposal.Draft[.._proposal.Start]);
            _documentPage.Children.Add(RevisionPanel(_proposal));
            RenderDocumentText(_proposal.Draft[(_proposal.Start + _proposal.Length)..]);
        }
        else if (_proposal != null) RenderDocumentText(_proposal.Draft);
        else if (read) RenderDocumentText(_documentEditor.Text);
        else _documentPage.Children.Add(_documentEditor);
        UpdateDocumentStatus();
        NativeMotion.AnimateEnter(_documentPage, 6f);
        _documentScroll.ChangeView(null, 0, null, true);
    }

    private void RenderDocumentText(string text)
    {
        if (text.Length == 0) return;
        var blocks = TranscriptParser.ParseMarkdown(text.ReplaceLineEndings("\n"));
        if (blocks.Count > 500)
        {
            _documentPage.Children.Add(PaperText(text));
            return;
        }
        foreach (var block in blocks)
        {
            switch (block)
            {
                case HeadingBlock heading:
                    _documentPage.Children.Add(PaperText(heading.Text, heading.Level == 1 ? 21 : 16));
                    break;
                case ParagraphBlock paragraph:
                    _documentPage.Children.Add(PaperTable(paragraph.Text) ?? PaperText(paragraph.Text));
                    break;
                case CodeBlock code:
                    _documentPage.Children.Add(PaperText(code.Code, 12.5, mono: true));
                    break;
                case DiffBlock diff:
                    _documentPage.Children.Add(PaperText(string.Join("\n", diff.Lines.Select(line => line.Text)), 12.5, mono: true));
                    break;
            }
        }
    }

    private FrameworkElement? PaperTable(string paragraph)
    {
        if (!paragraph.StartsWith('|')) return null;
        var lines = paragraph.Split('\n');
        if (lines.Length is < 3 or > 100 || !lines.All(line => line.EndsWith('|'))) return null;
        var rows = lines.Select(line => line.Trim('|').Split('|', StringSplitOptions.TrimEntries)).ToArray();
        var columns = rows[0].Length;
        if (columns is < 2 or > 8 || rows.Any(row => row.Length != columns) ||
            rows[1].Any(cell => cell.Trim(':').Length < 3 || cell.Trim(':').Any(c => c != '-'))) return null;
        var grid = new Grid { BorderThickness = new Thickness(1), BorderBrush = _lineBrush, CornerRadius = new CornerRadius(8) };
        for (var i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        foreach (var row in rows.Where((_, index) => index != 1))
        {
            var index = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var i = 0; i < columns; i++)
            {
                var value = PaperText(row[i], index == 0 ? 12 : 13);
                value.TextAlignment = i == 0 ? TextAlignment.Left : TextAlignment.Right;
                if (index == 0) value.Foreground = _secondaryBrush;
                var cell = new Border
                {
                    Background = index == 0 ? _tintBrush : _surfaceBrush, Padding = new Thickness(8, 5, 8, 5),
                    BorderThickness = new Thickness(0, index == 0 ? 0 : 1, 0, 0), BorderBrush = _lineBrush, Child = value
                };
                Grid.SetRow(cell, index);
                Grid.SetColumn(cell, i);
                grid.Children.Add(cell);
            }
        }
        return grid;
    }

    private void ReviewDocument()
    {
        if (_proposal != null)
        {
            ShowDocument(true);
            return;
        }
        var reply = LastDocumentReply();
        if (reply == null) throw new InvalidDataException("先在会话中获取润色回复，再选中原文进行修订");
        var text = _documentEditor.Text;
        if (text.Length == 0) throw new InvalidDataException("请先输入正文，或从文档菜单导入最新回复");
        var selected = !_documentReading && _documentEditor.SelectionLength > 0;
        var start = selected ? _documentEditor.SelectionStart : 0;
        var length = selected ? _documentEditor.SelectionLength : text.Length;
        _proposal = new DocumentRevision(text, start, length, DocumentFiles.Validate(reply));
        ShowDocument(true);
    }

    private Border RevisionPanel(DocumentRevision revision)
    {
        var original = PaperText("原文　" + revision.Original, 13);
        original.TextDecorations = TextDecorations.Strikethrough;
        original.Foreground = _secondaryBrush;
        var title = PaperText(revision.Length == revision.Draft.Length ? "修订建议 · 替换全文" : "修订建议 · 替换段落", 12);
        title.Foreground = _paperAccent;
        var keep = PaperButton("保留原文", () => DocumentCommand(() =>
        {
            _proposal = null;
            ShowDocument(false);
        }));
        var accept = PaperButton("采纳润色", () => DocumentCommand(() =>
        {
            _documentEditor.Text = revision.Accept(_documentEditor.Text);
            _proposal = null;
            ShowDocument(false);
        }));
        NativeStyles.ApplyPrimary(accept);
        accept.Height = 30;
        accept.MinHeight = 30;
        accept.FontSize = 12;
        accept.CornerRadius = new CornerRadius(8);
        accept.Padding = new Thickness(12, 0, 12, 0);
        var stack = new StackPanel
        {
            BorderBrush = _paperAccent, BorderThickness = new Thickness(3, 0, 0, 0),
            Padding = new Thickness(12, 0, 0, 0), Spacing = 8,
            Children =
            {
                title, new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8, Children = { keep, accept }
                },
                original, PaperText("建议　" + revision.Suggestion, 13)
            }
        };
        return new Border
        {
            Background = _tintBrush, BorderBrush = _paperAccentBorder, BorderThickness = new Thickness(1),
            Padding = new Thickness(12), CornerRadius = new CornerRadius(10), Child = stack
        };
    }
}
