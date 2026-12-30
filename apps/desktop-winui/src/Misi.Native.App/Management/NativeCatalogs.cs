using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.SettingsParity;
using System.Text.Json;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task SessionSkills()
    {
        if (!HasSession()) return;
        var reply = await Api.SkillsListAsync(new { request = new { sessionId = _session } }, Token);
        var skills = reply.GetProperty("skills").EnumerateArray().ToArray();
        var search = new TextBox { PlaceholderText = AppStrings.Current[AppStringKeys.NativeSearchTaskSkills] };
        AutomationProperties.SetName(search, AppStrings.Current[AppStringKeys.NativeSearchTaskSkills]);
        var results = new StackPanel { Spacing = 8 };
        Body.Children.Add(SurfaceCard(search));
        Body.Children.Add(results);
        search.TextChanged += (_, _) => ShowMatches();
        ShowMatches();

        void ShowMatches()
        {
            results.Children.Clear();
            var list = new StackPanel { Spacing = 8 };
            foreach (var skill in skills)
            {
                var name = Field(skill, "name");
                var description = Field(skill, "description");
                if (!(name + " " + description).Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                var insert = Command(AppStrings.Current[AppStringKeys.NativeInsertIntoDraft], () =>
                {
                    _owner.InsertSkill(_session!, name);
                    return Task.CompletedTask;
                }, primary: true);
                list.Children.Add(Feature("\uE74C", name, description, insert));
            }
            if (list.Children.Count == 0)
            {
                var hasQuery = !string.IsNullOrWhiteSpace(search.Text);
                results.Children.Add(EmptyCard(
                    "\uE74C",
                    AppStrings.Current[AppStringKeys.NativeNoMatchingSkills],
                    hasQuery ? $"没有技能匹配“{search.Text.Trim()}”。" : "当前任务暂无可用技能，可在技能市场中安装。",
                    hasQuery ? "清除搜索" : "前往技能市场",
                    hasQuery ? () => { search.Text = ""; ShowMatches(); } : () => _owner.OpenExtensionsFromManagement()));
            }
            else results.Children.Add(SectionTray($"匹配技能 · {list.Children.Count} 项", null, list));
        }
    }

    private async Task WebProviders()
    {
        var providers = await Api.WebListProvidersAsync(new { }, Token);
        var client = new SettingsParityClient(Api.Rpc);
        var document = await client.DescribeAsync(Token);
        var settings = document.Namespace("web");
        var cards = new StackPanel { Spacing = 10 };
        foreach (var (kind, title, glyph) in new[]
        {
            ("search", AppStrings.Current[AppStringKeys.NativeWebSearch], "\uE721"),
            ("fetch", AppStrings.Current[AppStringKeys.NativeReadWebPages], "\uE774"),
        })
        {
            var key = kind + "Provider";
            var options = providers.GetProperty(kind).EnumerateArray().ToArray();
            var names = options.Select(row => row.TryGetProperty("title", out var label)
                ? label.GetString() : Field(row, "id")).Prepend(AppStrings.Current[AppStringKeys.NativeAutomatic]).ToArray();
            var current = settings != null && settings.Value.TryGetProperty(key, out var value) ? value.GetString() : null;
            var index = Array.FindIndex(options, row => Field(row, "id") == current);
            var selector = new ComboBox
            {
                Header = title, ItemsSource = names, SelectedIndex = current != null && index < 0 ? -1 : index + 1,
                PlaceholderText = AppStrings.Current[AppStringKeys.NativeSavedServiceUnavailable],
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetName(selector, title);
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { IconTile(glyph, 26, 13, 7), Label(title, 14.5, Primary, heading: true) },
            });
            panel.Children.Add(selector);
            if (settings == null || !document.Writable)
            {
                selector.IsEnabled = false;
                panel.Children.Add(Label("当前配置为只读，无法保存修改", 12, MutedText));
            }
            else
            {
                panel.Children.Add(ActionBar(Command(
                    AppStrings.Current[AppStringKeys.NativeSave] + title + AppStrings.Current[AppStringKeys.NativeSettings],
                    async () =>
                    {
                        if (selector.SelectedIndex < 0) { Notice(AppStrings.Current[AppStringKeys.NativeSelectAnAvailableService]); return; }
                        var target = selector.SelectedIndex == 0 ? null : Field(options[selector.SelectedIndex - 1], "id");
                        await client.SetFieldAsync(settings.Ns, key, target, settings.Revision, Token);
                        await LoadAsync();
                    }, primary: true)));
            }
            cards.Children.Add(SurfaceCard(panel));
        }
        Body.Children.Add(SectionTray("网页访问提供方", "选择默认用于搜索与网页读取的后端服务", cards));
    }

    private async Task Catalogs()
    {
        var rows = await Api.A2uiListCatalogsAsync(new { }, Token);
        if (rows.GetArrayLength() == 0)
        {
            Body.Children.Add(EmptyCard(
                "\uECA5",
                AppStrings.Current[AppStringKeys.NativeNoInteractiveComponentsAvailable],
                "启用提供 A2UI 原生交互能力的扩展后，组件目录会显示在这里。",
                "打开办公扩展",
                () => _owner.OpenExtensionsFromManagement(),
                "刷新",
                () => _ = RefreshAsync()));
            return;
        }

        var list = new StackPanel { Spacing = 8 };
        foreach (var row in rows.EnumerateArray())
        {
            var parts = row.GetProperty("components").EnumerateArray().Select(part => part.GetString()).ToArray();
            var title = row.TryGetProperty("description", out var description) ? description.GetString() : Field(row, "id");
            var detail = Label(string.Join("、", parts), 13, Secondary);
            detail.IsTextSelectionEnabled = true;
            list.Children.Add(new Expander
            {
                Header = Label(AppStrings.Current.Format(AppStringKeys.NativeComponents, title, parts.Length), 14, Primary, heading: true),
                Content = detail,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            });
        }
        Body.Children.Add(SectionTray($"已注册组件目录 · {rows.GetArrayLength()} 组", "展开查看每组交互组件名称", list));
    }

    private async Task Fleet()
    {
        if (!HasSession()) return;
        var result = await Api.InsightsGetFleetAsync(new { sessionId = _session }, Token);
        var sum = result.GetProperty("rollup");
        Body.Children.Add(MetricStrip(
            ("任务总数", Field(sum, "agentCount"), "\uE8FD"),
            ("活跃运行", Field(sum, "liveCount"), "\uE73E"),
            ("累计轮次", Field(sum, "turns"), "\uE9D2")));

        var tree = new StackPanel { Spacing = 8 };
        var pending = new Stack<(JsonElement Node, int Depth)>();
        pending.Push((result.GetProperty("root"), 0));
        while (pending.TryPop(out var row))
        {
            var node = row.Node;
            var stats = node.GetProperty("stats");
            var tokens = node.GetProperty("tokenUsage").EnumerateObject().Sum(pair => pair.Value.GetInt64());
            var title = node.GetProperty("title").GetString() ?? (row.Depth == 0 ? AppStrings.Current[AppStringKeys.NativeMainTask] : AppStrings.Current[AppStringKeys.NativeSubtask]);
            var card = Feature("\uE8FD", title, AppStrings.Current.Format(AppStringKeys.NativeTurnsStepsNTokens, Field(stats, "turns"), Field(stats, "steps"), tokens),
                selected: node.GetProperty("isTarget").GetBoolean());
            card.Margin = new Thickness(Math.Min(row.Depth, 4) * 14, 0, 0, 0);
            tree.Children.Add(card);
            foreach (var child in node.GetProperty("children").EnumerateArray().Reverse())
                pending.Push((child, row.Depth + 1));
        }
        Body.Children.Add(SectionTray("关联任务树", "按委派层级汇总主任务与子智能体资源消耗", tree));
    }

    private async Task Upcoming()
    {
        var client = new Misi.Native.Core.AutomationParity.AutomationParityClient(Api.Rpc);
        var tasks = await client.UpcomingAsync(Token);
        if (tasks.Length == 0)
        {
            Body.Children.Add(EmptyCard(
                "\uE787",
                AppStrings.Current[AppStringKeys.NativeNoScheduledTasksRunning],
                "启用定时任务后，下次计划触发或排队运行中的任务会自动汇总在这里。",
                "管理定时任务",
                () => _owner.OpenAutomationFromManagement(),
                "刷新状态",
                () => _ = RefreshAsync()));
            return;
        }

        Body.Children.Add(MetricStrip(
            ("即将触发", tasks.Length.ToString(), "\uE787"),
            ("已启用计划", tasks.Count(t => t.Status == "active").ToString(), "\uE73E")));

        var list = new StackPanel { Spacing = 8 };
        foreach (var task in tasks)
        {
            var subtitle = $"{Misi.Native.Core.AutomationParity.AutomationFormat.RuleSummary(task)} · {Misi.Native.Core.AutomationParity.AutomationFormat.FormatUtc(task.ScheduledAt)}";
            if (!string.IsNullOrWhiteSpace(task.Prompt)) subtitle += "\n" + task.Prompt;
            var open = Command("查看计划", () =>
            {
                _owner.OpenAutomationFromManagement();
                return Task.CompletedTask;
            });
            list.Children.Add(Feature("\uE787", task.Title, subtitle, open));
        }
        Body.Children.Add(SectionTray("待执行计划列表", "按计划触发时间排列", list));
    }
}
