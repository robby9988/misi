using Misi.Native.Core.Experience;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.DynamicNative;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task DynamicNative()
    {
        var runner = new DynamicRunner(Api.Rpc);
        var registry = Label(AppStrings.Current[AppStringKeys.NativeMeasureRegistryResponseTimesOnTheHost]);
        Body.Children.Add(SurfaceCard(new StackPanel
        {
            Spacing = 8, Children = { registry, Command(AppStrings.Current[AppStringKeys.NativeCheckRegistries], async () =>
            {
                registry.Text = AppStrings.Current[AppStringKeys.NativeAwaitingResults];
                var result = await Api.PluginRegistryProbeFastestAsync(new { }, Token);
                if (result.ValueKind == JsonValueKind.Null) registry.Text = AppStrings.Current[AppStringKeys.NativeProbesDisabledOrNoRegistriesAvailable];
                else if (Uri.TryCreate(result.GetString(), UriKind.Absolute, out var url) && url.Scheme is "https" or "http")
                    registry.Text = AppStrings.Current[AppStringKeys.NativeFastestResponse] + url.Host;
                else registry.Text = AppStrings.Current[AppStringKeys.NativeUnrecognizedRegistryAddress];
            }) }
        }));

        var inspect = NativeInspection.For(Api);
        var status = Label(inspect.Status);
        async Task Publish(bool enabled)
        {
            status.Text = AppStrings.Current[AppStringKeys.NativeWaitingForInventorySync];
            await inspect.Publish(enabled, Token);
            status.Text = inspect.Status;
        }
        Body.Children.Add(new Expander
        {
            Header = AppStrings.Current[AppStringKeys.NativeClientInspection], HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Spacing = 8, Children =
                {
                    status,
                    ConfirmButton(AppStrings.Current[AppStringKeys.NativePublishLocalCapabilities], AppStrings.Current[AppStringKeys.NativeReplaceInspectionManifestsForAllClientsOn], () => Publish(true)),
                    ConfirmButton(AppStrings.Current[AppStringKeys.NativeClearClientManifests], AppStrings.Current[AppStringKeys.NativeClearAllClientManifestsOnThisHost], () => Publish(false)),
                    Command(AppStrings.Current[AppStringKeys.NativeViewResponseStatus], () => { status.Text = inspect.Status; return Task.CompletedTask; })
                }
            }
        });

        var surfaces = new StackPanel { Spacing = 12 };
        Body.Children.Add(surfaces);
        var list = new StackPanel { Spacing = 12 };
        var dispatcher = DispatcherQueue;
        void OnBroadcast(string name, JsonElement args)
        {
            if (name is "cordis/request-run" or "cordis/request-run-resolved" or "cordis/dynamic-package")
            {
                dispatcher.TryEnqueue(() =>
                {
                    if (list.IsLoaded && !Busy) Notice(AppStrings.Current[AppStringKeys.NativeRunRequestChangedRefreshToReview], true);
                });
                return;
            }
            if (name != "cordis/dynamic-retract" || args.ValueKind != JsonValueKind.Array || args.GetArrayLength() != 1 ||
                args[0].ValueKind != JsonValueKind.Object) return;
            var item = args[0];
            var plugin = Field(item, "pluginId");
            var run = new DynamicRun(Field(item, "packageId"), Field(item, "pluginRunId"));
            dispatcher.TryEnqueue(() =>
            {
                if (runner.Retract(plugin, run) && list.IsLoaded) Notice(AppStrings.Current[AppStringKeys.NativeRunWithdrawnRefreshToReview], true);
            });
        }
        void OnDisconnected(Exception? error) => dispatcher.TryEnqueue(() =>
        {
            runner.Dispose();
            if (list.IsLoaded) Notice(AppStrings.Current[AppStringKeys.NativeDisconnectedLocalExtensionsUnloadedReconnectAndRefresh], true);
        });
        list.Loaded += (_, _) =>
        {
            Api.Mux.BroadcastEventReceived += OnBroadcast;
            Api.Mux.Disconnected += OnDisconnected;
        };
        list.Unloaded += (_, _) =>
        {
            Api.Mux.BroadcastEventReceived -= OnBroadcast;
            Api.Mux.Disconnected -= OnDisconnected;
            runner.Dispose();
        };
        Body.Children.Add(list);
        async Task RefreshList() => Render(await runner.Inventory(Token));
        async Task Activate(DynamicPlugin row, DynamicPackage package)
        {
            var result = await runner.Activate(row, package, new DynamicSurface(this, surfaces, RefreshList), Token);
            Render(result.Rows);
            Notice(result.Message, result.Failed);
        }
        async Task Change(DynamicPlugin row, string action, DynamicPackage? package = null)
        {
            var result = await runner.Change(row, action, package, Token);
            Render(result.Rows);
            Notice(result.Message, result.Failed);
        }

        void Render(DynamicPlugin[] rows)
        {
            list.Children.Clear();
            if (rows.Length == 0)
                list.Children.Add(EmptyCard("\uE945", AppStrings.Current[AppStringKeys.NativeNoDynamicExtensions], AppStrings.Current[AppStringKeys.NativeManageVersionsOnceATaskRegistersAn], "刷新", () => _ = RefreshList()));
            foreach (var row in rows)
            {
                var panel = new StackPanel { Spacing = 8 };
                list.Children.Add(Tray(SurfaceCard(panel)));
                panel.Children.Add(Label(row.PluginId, 16, heading: true));
                panel.Children.Add(Label(AppStrings.Current.Format(AppStringKeys.NativeSessionCurrentTarget, row.AgentId, row.CurrentPackageId ?? AppStrings.Current[AppStringKeys.NativeNone], row.NextPackageId ?? AppStrings.Current[AppStringKeys.NativeNone]), 13, MutedText));
                if (row.ActiveRun is { } run)
                {
                    panel.Children.Add(Label(AppStrings.Current.Format(AppStringKeys.NativeActiveVersionRun, run.PackageId, run.PluginRunId)));
                    var runButtons = new List<FrameworkElement>
                    {
                        ConfirmButton(AppStrings.Current[AppStringKeys.NativeStopExtension], AppStrings.Current.Format(AppStringKeys.NativeStopRunOfVersionsWillBeKept, row.PluginId, run.PluginRunId),
                            () => Change(row, "stop"), destructive: true),
                    };
                    if (row.Packages.Any(p => p.PackageId == run.PackageId && p.HasClientHalf))
                        runButtons.Add(Command(AppStrings.Current[AppStringKeys.NativeViewClientSource], async () =>
                        {
                            var code = await runner.Source(row, Token);
                            var dialog = new ContentDialog
                            {
                                XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = run.PackageId,
                                Content = new ScrollViewer { MaxHeight = 420, Content = new TextBlock
                                    { Text = code, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Code, Consolas, Courier New"), FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true } },
                                CloseButtonText = AppStrings.Current[AppStringKeys.NativeClose]
                            };
                            await dialog.ShowAsync();
                        }));
                    panel.Children.Add(ActionBar(runButtons.ToArray()));
                }
                if (row.LatestRun is { } attempt)
                {
                    panel.Children.Add(Label(AppStrings.Current.Format(AppStringKeys.NativeLastAttempt, attempt.PackageId, attempt.Status)));
                    var waiting = attempt.Host.WaitingFor.Concat(attempt.Client.WaitingFor).Distinct().ToArray();
                    panel.Children.Add(Label(AppStrings.Current.Format(AppStringKeys.NativeHostClient, attempt.Host.Status, attempt.Client.Status) +
                        (waiting.Length == 0 ? "" : AppStrings.Current[AppStringKeys.NativeNwaitingForService] + string.Join("、", waiting)), 13, MutedText));
                    if (attempt.CanReject)
                        panel.Children.Add(ActionBar(ConfirmButton(AppStrings.Current[AppStringKeys.NativeRejectRun], AppStrings.Current.Format(AppStringKeys.NativeRejectTheRequestToRunVersion, row.PluginId, attempt.PackageId),
                            () => Change(row, "reject"), destructive: true)));
                }
                foreach (var package in row.Packages)
                {
                    panel.Children.Add(Label($"{package.Name} · {package.PackageId}", 14, heading: true));
                    panel.Children.Add(Label(package.Purpose, 13, MutedText));
                    if (package.HasClientHalf)
                    {
                        var active = row.ActiveRun?.PackageId == package.PackageId;
                        if (active && runner.Loaded(row))
                            panel.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeLoadedLocally], 13, Success));
                        else if (row.ClientMode(package) is { } clientMode)
                        {
                            var request = row.LatestRun?.CanApprove == true;
                            var title = request ? AppStrings.Current[AppStringKeys.NativeApproveThisVersionAndRun] : active ? AppStrings.Current[AppStringKeys.NativeLoadThisVersionLocally] :
                                clientMode == "update" ? AppStrings.Current[AppStringKeys.NativeSwitchAndLoad] : AppStrings.Current[AppStringKeys.NativeRunAndLoad];
                            var host = package.HasHostHalf ? AppStrings.Current[AppStringKeys.NativeHostCodeWillRunAndMayReplace] : AppStrings.Current[AppStringKeys.NativeTheCurrentRunMayBeReplaced];
                            panel.Children.Add(ActionBar(ConfirmButton(title,
                                AppStrings.Current.Format(AppStringKeys.NativeSessionNextensionNversionN, row.AgentId, row.PluginId, package.PackageId) +
                                (request ? AppStrings.Current.Format(AppStringKeys.NativeRequestN, row.LatestRun!.ApprovalRequestId) : "") +
                                host + AppStrings.Current[AppStringKeys.NativeApprovalAppliesOnlyToThisVersionRestricted] +
                                AppStrings.Current[AppStringKeys.NativeNativeControlsUnloadWhenYouLeaveOr],
                                () => Activate(row, package), primary: true)));
                        }
                    }
                    else if (row.Mode(package) is { } mode)
                        panel.Children.Add(ActionBar(ConfirmButton(mode == "update" ? AppStrings.Current[AppStringKeys.NativeSwitchToThisVersion] : AppStrings.Current[AppStringKeys.NativeRunThisVersion],
                            AppStrings.Current.Format(AppStringKeys.NativeRunVersionOnTheHostThisMay, row.PluginId, package.PackageId),
                            () => Change(row, mode, package), primary: true)));
                }
                panel.Children.Add(ActionBar(ConfirmButton(AppStrings.Current[AppStringKeys.NativeDeleteExtension], AppStrings.Current.Format(AppStringKeys.NativeStopAndDeleteAllVersionsInSession, row.AgentId, row.PluginId, row.Packages.Length),
                    () => Change(row, "remove"), destructive: true)));
            }
        }
        await RefreshList();
    }
}
