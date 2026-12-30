using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.FileNative;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.WorkspaceParity;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task FileNative()
    {
        var client = new FileNativeClient(Api.Rpc);
        var path = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeHostFileOrFolder], PlaceholderText = AppStrings.Current[AppStringKeys.NativeEnterAFullPath] };
        var handlers = new StackPanel { Spacing = 8 };
        path.TextChanged += (_, _) => handlers.Children.Clear();
        if (_session is { } session)
        {
            var query = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeReferenceInMessage], PlaceholderText = AppStrings.Current[AppStringKeys.NativeFileFolderOrSessionName] };
            var matches = new StackPanel { Spacing = 8 };
            query.TextChanged += (_, _) => matches.Children.Clear();
            var findButton = Command(AppStrings.Current[AppStringKeys.NativeFindFilesAndSessions], async () =>
            {
                matches.Children.Clear();
                var search = query.Text;
                await Request(async () =>
                {
                    var files = await client.FilesAsync(session, search, Token);
                    if (files.Length == 0) matches.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeNoMatchingFiles], 13, MutedText));
                    foreach (var file in files)
                    {
                        var folder = file.Kind == "directory";
                        var location = file.Path;
                        if (!Path.IsPathRooted(location) && _owner.FileReferenceDirectory(session) is { Length: > 0 } cwd)
                            location = Path.Combine(cwd, location);
                        var selected = location;
                        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                        actions.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeReference], () => InsertNativePath(selected, folder), primary: true));
                        actions.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeOpenWith], async () =>
                        {
                            path.Text = selected;
                            await ShowFileHandlers(client, selected, handlers);
                            path.StartBringIntoView();
                        }));
                        matches.Children.Add(Feature(folder ? "\uE8B7" : "\uE8A5", file.Path, "", actions));
                    }
                });
                await Request(async () =>
                {
                    var sessions = await client.SessionsAsync(session, search, Token);
                    if (sessions.Length == 0) matches.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeNoMatchingSessions], 13, MutedText));
                    foreach (var item in sessions)
                        matches.Children.Add(Feature("\uE8BD", item.DisplayTitle ?? item.Label, item.Cwd ?? "",
                            Command(AppStrings.Current[AppStringKeys.NativeReferenceSession], () => InsertNativeMention(item.Mention), primary: true)));
                });
            }, primary: true);
            Body.Children.Add(SectionTray("在当前任务中引用", "搜索当前工作区文件或会话并插入草稿引用",
                SurfaceCard(new StackPanel { Spacing = 10, Children = { query, ActionBar(findButton), matches } })));
        }
        else
        {
            Body.Children.Add(EmptyCard(
                "\uE8B7",
                AppStrings.Current[AppStringKeys.NativeOpenATaskToFindFilesAnd],
                "你仍可在下方直接浏览本机目录或使用系统程序打开文件；新建任务后即可直接插入文件引用。",
                "新建任务",
                () => _owner.StartNewSessionFromManagement(),
                "返回工作区",
                _close));
        }

        var pathPanel = new StackPanel { Spacing = 10 };
        pathPanel.Children.Add(path);
        var pathActions = new List<FrameworkElement>
        {
            Command(AppStrings.Current[AppStringKeys.NativeOpenWith], () => ShowFileHandlers(client, path.Text, handlers), primary: true),
            Command(AppStrings.Current[AppStringKeys.NativeReferenceThisFolder], () => InsertNativePath(path.Text, true)),
        };
        var folders = new StackPanel { Spacing = 8 };
        try
        {
            RenderNativeFolder(client, await client.ListAsync(null, Token), folders, path);
        }
        catch (RemoteError error) when (error.Code == "directory-picker/unavailable")
        {
            pathActions.Add(Command(AppStrings.Current[AppStringKeys.NativeSelectAHostFolder], async () =>
            {
                if (await client.PickAsync(Token) is { } picked) path.Text = picked;
            }));
        }
        pathPanel.Children.Add(ActionBar(pathActions.ToArray()));
        pathPanel.Children.Add(handlers);
        Body.Children.Add(SectionTray("本机目录与系统打开", "检查本机路径并调用系统关联应用", SurfaceCard(pathPanel), folders));
    }

    private Task InsertNativePath(string path, bool folder)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(c => char.IsControl(c) || c == '"'))
        {
            Notice(AppStrings.Current[AppStringKeys.NativeCheckReferencePath], true);
            return Task.CompletedTask;
        }
        var reference = folder ? path.TrimEnd('/', '\\') + "/" : path;
        return InsertNativeMention($"@\"{reference}\"");
    }

    private Task InsertNativeMention(string mention)
    {
        if (_owner.InsertFileNativeReference(_session, mention)) Notice(AppStrings.Current[_center.InConversation ? AppStringKeys.ReferenceAdded : AppStringKeys.NativeAddedToDraftReturnToTheWorkspace]);
        else Notice(AppStrings.Current[AppStringKeys.NativeTaskChangedOrSendingReopenFilesAnd], true);
        return Task.CompletedTask;
    }

    private async Task ShowFileHandlers(FileNativeClient client, string path, StackPanel handlers)
    {
        handlers.Children.Clear();
        if (string.IsNullOrWhiteSpace(path)) { Notice(AppStrings.Current[AppStringKeys.NativeEnterAFullPathText], true); return; }
        if (!await client.CanOpenAsync(Token)) { Notice(AppStrings.Current[AppStringKeys.NativeThisHostCannotOpenDesktopApplications], true); return; }
        var desktop = new WorkspaceParityClient(Api.Rpc, Api.Mux);
        Button Open(string title, string? application, bool reveal = false) =>
            ConfirmButton(title, path, async () =>
            {
                await desktop.OpenWorkspacePathAsync(path, reveal, application, Token);
                Notice(AppStrings.Current[AppStringKeys.NativeTheHostAcceptedTheRequest]);
            });
        handlers.Children.Add(Open(AppStrings.Current[AppStringKeys.NativeOpenWithDefaultApp], null));
        handlers.Children.Add(Open(AppStrings.Current[AppStringKeys.NativeShowInFolder], null, true));
        foreach (var app in await client.ApplicationsAsync(path, Token))
            handlers.Children.Add(Feature("\uE8A5", app.Name, app.Default ? AppStrings.Current[AppStringKeys.NativeDefaultApp] : "",
                Open(AppStrings.Current.Format(AppStringKeys.NativeOpenWithText, app.Name), app.Id)));
    }

    private void RenderNativeFolder(FileNativeClient client, FolderListing listing, StackPanel panel, TextBox path)
    {
        panel.Children.Clear();
        path.Text = listing.Path;
        async Task Browse(string? target) =>
            RenderNativeFolder(client, await client.ListAsync(target, Token), panel, path);
        panel.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeBrowseEnteredDirectory], () => Browse(path.Text)));
        panel.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeHomeFolder], () => Browse(listing.Home)));
        if (listing.Crumbs.Length > 1)
            panel.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeUpOneLevel], () => Browse(listing.Crumbs[^2].Path)));
        panel.Children.Add(Label(listing.Path, 14, heading: true));
        var name = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeNewSubfolderName] };
        panel.Children.Add(name);
        panel.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeNewFolder], async () =>
        {
            var leaf = name.Text;
            if (string.IsNullOrWhiteSpace(leaf) || leaf is "." or ".." || leaf.IndexOfAny(['/', '\\']) >= 0)
            {
                Notice(AppStrings.Current[AppStringKeys.NativeEnterASingleFolderName], true);
                return;
            }
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = AppStrings.Current[AppStringKeys.NativeConfirmNewFolder],
                Content = Path.Combine(listing.Path, leaf), PrimaryButtonText = AppStrings.Current[AppStringKeys.NativeCreate], CloseButtonText = AppStrings.Current[AppStringKeys.NativeCancel],
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || Token.IsCancellationRequested) return;
            try
            {
                var created = await client.CreateAsync(listing.Path, leaf, Token);
                RenderNativeFolder(client, created, panel, path);
                Notice(AppStrings.Current[AppStringKeys.NativeCreatedAndOpened] + created.Path);
            }
            catch (Exception) when (!Token.IsCancellationRequested)
            {
                Notice(AppStrings.Current[AppStringKeys.NativeCreationUnconfirmedCheckTheParentFolder], true);
            }
        }));
        if (listing.Truncated) panel.Children.Add(Label(AppStrings.Current[AppStringKeys.NativePartialListingEnterAFullPathTo], 13, Secondary));
        var list = new ListView { ItemsSource = listing.Entries, DisplayMemberPath = nameof(FolderEntry.Name), MaxHeight = 240 };
        panel.Children.Add(list);
        panel.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeOpenSelectedDirectory], async () =>
        {
            if (list.SelectedItem is FolderEntry selected) await Browse(selected.Path);
            else Notice(AppStrings.Current[AppStringKeys.NativeSelectADirectoryFirst], true);
        }));
    }
}
