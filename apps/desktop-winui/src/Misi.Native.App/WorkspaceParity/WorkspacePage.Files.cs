using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.WorkspaceParity;
using Windows.Storage.Streams;

namespace Misi.Native.App;

internal sealed partial class WorkspacePage
{
    private int _sort;
    private StackPanel? _preview;
    private bool _showPreview;
    private bool _wide;
    private Border? _treePane;
    private Border? _previewPane;

    private async Task Browse(string id, string path)
    {
        var listing = await _client.ListFilesAsync(id, path, Token);
        Token.ThrowIfCancellationRequested();
        _watch?.Cancel();
        _scope = id;
        _directory = listing.Path.Length == 0 ? "." : listing.Path;
        Search.Text = "";
        Search.PlaceholderText = "在工作区中搜索文件";
        AutomationProperties.SetName(Search, Search.PlaceholderText);
        _filter.Visibility = Visibility.Collapsed;
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        tools.Children.Add(Action("返回任务", () => { Render(); return Task.CompletedTask; }));
        if (_directory != ".")
        {
            var parent = WorkspaceParityFileRules.ParentPath(listing.Path);
            tools.Children.Add(Action("上一级", () => Browse(id, parent.Length == 0 ? "." : parent)));
        }
        tools.Children.Add(Action("刷新", () => Browse(id, path)));
        var rows = FilePanes(tools);
        var sort = new ComboBox { ItemsSource = new[] { "名称升序", "名称降序", "大文件优先" }, SelectedIndex = _sort };
        AutomationProperties.SetName(sort, "文件排序");
        var title = new Grid { ColumnSpacing = 8 };
        title.ColumnDefinitions.Add(new());
        title.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var location = _directory == "." ? "工作区根目录" : _directory;
        title.Children.Add(Label($"{location} · {listing.Entries.Count} 项", 14, heading: true));
        Add(title, sort, 1);
        rows.Children.Add(title);
        var status = Label("", 12, Secondary);
        rows.Children.Add(status);
        _ = WatchDirectoryAsync(id, _directory, status);
        var children = new StackPanel { Spacing = 4 };
        rows.Children.Add(children);
        sort.SelectionChanged += (_, _) =>
        {
            _sort = sort.SelectedIndex;
            DrawDirectory(children, id, listing);
        };
        DrawDirectory(children, id, listing);
    }

    private StackPanel FilePanes(FrameworkElement toolbar)
    {
        Body.Children.Clear();
        Body.Children.Add(toolbar);
        var panes = new Grid();
        var left = new ColumnDefinition();
        var right = new ColumnDefinition();
        panes.ColumnDefinitions.Add(left);
        panes.ColumnDefinitions.Add(right);
        var rows = new StackPanel { Spacing = 4 };
        _treePane = Tray(new ScrollViewer { Content = rows, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        _preview = new StackPanel { Spacing = 12, Padding = new(14), Background = Card, CornerRadius = new(14), BorderBrush = Stroke, BorderThickness = new(1) };
        _preview.Children.Add(Label("选择文件以预览", 14, Secondary));
        _previewPane = Tray(new ScrollViewer { Content = _preview, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        panes.Children.Add(_treePane);
        Add(panes, _previewPane, 1);
        _showPreview = false;
        panes.SizeChanged += (_, e) =>
        {
            if (panes.Parent != Body) return;
            _wide = e.NewSize.Width >= 680;
            panes.ColumnSpacing = _wide ? 16 : 0;
            left.Width = new(_wide ? Math.Clamp(e.NewSize.Width * .4, 300, 416) : 1,
                _wide ? GridUnitType.Pixel : GridUnitType.Star);
            right.Width = new(_wide ? 1 : 0, _wide ? GridUnitType.Star : GridUnitType.Pixel);
            Grid.SetColumn(_previewPane, _wide ? 1 : 0);
            UpdatePanes();
        };
        panes.Height = Math.Max(240, Scroller.ActualHeight - 96);
        void Resize(object sender, SizeChangedEventArgs e) => panes.Height = Math.Max(240, e.NewSize.Height - 96);
        Scroller.SizeChanged += Resize;
        panes.Unloaded += (_, _) => Scroller.SizeChanged -= Resize;
        Body.Children.Add(panes);
        return rows;
    }

    private void UpdatePanes()
    {
        if (_treePane == null || _previewPane == null) return;
        _treePane.Visibility = _wide || !_showPreview ? Visibility.Visible : Visibility.Collapsed;
        _previewPane.Visibility = _wide || _showPreview ? Visibility.Visible : Visibility.Collapsed;
        if (_preview?.Children.FirstOrDefault() is Button back)
            back.Content = _wide ? "关闭预览" : "返回列表";
    }

    private void DrawDirectory(StackPanel rows, string id, WorkspaceParityDirectoryListing listing)
    {
        rows.Children.Clear();
        var ordered = listing.Entries.OrderByDescending(e => e.Kind == "directory");
        var entries = _sort switch
        {
            1 => ordered.ThenByDescending(e => e.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => ordered.ThenByDescending(e => e.Size).ThenBy(e => e.Name),
            _ => ordered.ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
        };
        foreach (var entry in entries)
            FileRow(rows, id, WorkspaceParityFileRules.JoinPath(listing.Path, entry.Name), entry.Kind, entry.Size);
        if (listing.Entries.Count == 0) rows.Children.Add(Label("此文件夹为空", 13, Secondary));
        if (listing.Truncated) rows.Children.Add(Label("仅显示部分内容，请搜索文件", 12, Amber));
    }

    private void FileRow(StackPanel rows, string id, string path, string kind, long? size = null, bool search = false)
    {
        var directory = kind == "directory";
        var menu = new MenuFlyout();
        if (_folders.TryGetValue(id, out var folder) && folder != null && Path.IsPathFullyQualified(folder))
            Option(menu, "在文件夹中显示", () => _client.OpenWorkspacePathAsync(Path.Combine(folder, path), reveal: true, ct: Token));
        var title = search ? path : WorkspaceParityFileRules.LeafName(path);
        if (directory)
        {
            Option(menu, "进入目录", () => Browse(id, path));
            var branch = new StackPanel { Spacing = 4, Margin = new(12, 0, 0, 0), Visibility = Visibility.Collapsed };
            var arrow = new FontIcon { Glyph = "\uE76C", FontSize = 12, Foreground = Secondary };
            Row(title, "\uE8B7", async () =>
            {
                if (branch.Visibility == Visibility.Visible)
                {
                    branch.Visibility = Visibility.Collapsed;
                    branch.Children.Clear();
                    arrow.Glyph = "\uE76C";
                    return;
                }
                var listing = await _client.ListFilesAsync(id, path, Token);
                Token.ThrowIfCancellationRequested();
                DrawDirectory(branch, id, listing);
                branch.Visibility = Visibility.Visible;
                arrow.Glyph = "\uE70D";
            }, menu, arrow, rows);
            var guide = new Border
            {
                Child = branch, BorderBrush = Stroke, BorderThickness = new(1, 0, 0, 0),
                Margin = new(8, 0, 0, 0), Visibility = Visibility.Collapsed
            };
            branch.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => guide.Visibility = branch.Visibility);
            rows.Children.Add(guide);
            return;
        }
        Option(menu, "添加到所属任务", async () =>
        {
            var stat = await _client.StatFileAsync(id, path, Token);
            var absolute = stat.GetProperty("absolutePath").GetString();
            if (string.IsNullOrEmpty(absolute) || !Path.IsPathFullyQualified(absolute))
                throw new InvalidDataException("无法解析本机文件路径");
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(absolute);
            Token.ThrowIfCancellationRequested();
            await _owner.AttachWorkspaceFileAsync(id, file);
        });
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var glyph = extension switch
        {
            ".csv" or ".xlsx" => "\uE80A",
            ".pdf" => "\uEA90",
            _ when IsImage(extension) => "\uEB9F",
            _ => "\uE8A5"
        };
        Row(title, glyph, () => PreviewFileAsync(id, path, extension), menu,
            size.HasValue ? Label(WorkspaceParityFileRules.SizeLabel(size), 12, Secondary) : null, rows);
    }

    private static bool IsImage(string extension) =>
        extension is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" or ".tif" or ".tiff";

    private async Task PreviewFileAsync(string id, string path, string extension)
    {
        if (IsImage(extension) || extension is ".docx" or ".xlsx" or ".pptx")
        {
            var bytes = await _client.ReadMemoryAsync(id, path, Token);
            if (IsImage(extension))
            {
                using var backing = DshRpcClient.OpenReadOnlyMemoryStream(bytes);
                using var stream = backing.AsRandomAccessStream();
                var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
                var bitmap = new BitmapImage();
                if (decoder.PixelWidth >= decoder.PixelHeight)
                    bitmap.DecodePixelWidth = (int)Math.Min(1280u, decoder.PixelWidth);
                else
                    bitmap.DecodePixelHeight = (int)Math.Min(1280u, decoder.PixelHeight);
                stream.Seek(0);
                await bitmap.SetSourceAsync(stream);
                var image = new Image { Source = bitmap, MaxHeight = 640, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
                AutomationProperties.SetName(image, path);
                ShowFile(path, image);
            }
            else
            {
                var text = await Task.Run(() => OfficePreview.Read(bytes, extension, Token), Token);
                ShowFile(path, Selectable(text.Length == 0 ? "没有可显示的文字" : text));
            }
            return;
        }

        var offsets = new Stack<int>();
        string? version = null;
        async Task Page(int offset)
        {
            var file = await _client.ReadFileAsync(id, path, offset, 200, Token);
            if (string.IsNullOrEmpty(file.Version) || version != null && version != file.Version)
            {
                Notice("文件已修改，请重新打开预览");
                return;
            }
            version = file.Version;
            if (offsets.Count > 0 && offsets.Peek() > offset) offsets.Pop();
            if (offsets.Count == 0 || offsets.Peek() != offset) offsets.Push(offset);
            var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            if (offsets.Count > 1) tools.Children.Add(Action("上一页", () => Page(offsets.ElementAt(1))));
            if (!file.Eof && file.Lines > 0) tools.Children.Add(Action("下一页", () => Page(checked(offset + file.Lines))));
            var range = file.Lines == 0 ? "空文件" : $"第 {offset}–{offset + file.Lines - 1} 行";
            ShowFile(path, new StackPanel { Spacing = 8, Children = { Label(range, 12, MutedText), tools, Selectable(file.Text, mono: true) } });
        }
        await Page(1);
    }

    private TextBlock Selectable(string text, bool mono = false)
    {
        var block = Label(text);
        block.IsTextSelectionEnabled = true;
        if (mono)
        {
            block.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Code, Consolas, Courier New");
            block.FontSize = 12;
        }
        return block;
    }

    private void ShowFile(string path, FrameworkElement content)
    {
        Token.ThrowIfCancellationRequested();
        if (_preview == null) return;
        _preview.Children.Clear();
        _preview.Children.Add(Action("返回列表", () =>
        {
            _showPreview = false;
            _preview.Children.Clear();
            _preview.Children.Add(Label("选择文件以预览", 14, MutedText));
            UpdatePanes();
            return Task.CompletedTask;
        }));
        var title = Label(path, 14, heading: true);
        title.IsTextSelectionEnabled = true;
        _preview.Children.Add(title);
        _preview.Children.Add(content);
        NativeMotion.AnimateEnter(content, 6f);
        _showPreview = true;
        UpdatePanes();
        if (_previewPane?.Child is ScrollViewer scroll) scroll.ChangeView(null, 0, null);
    }
}
