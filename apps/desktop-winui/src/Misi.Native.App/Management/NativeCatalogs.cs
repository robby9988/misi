using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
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
        var results = new StackPanel { Spacing = 8 };
        Body.Children.Add(search);
        Body.Children.Add(results);
        search.TextChanged += (_, _) => ShowMatches();
        ShowMatches();

        void ShowMatches()
        {
            results.Children.Clear();
            foreach (var skill in skills)
            {
                var name = Field(skill, "name");
                var description = Field(skill, "description");
                if (!(name + " " + description).Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                var insert = Command(AppStrings.Current[AppStringKeys.NativeInsertIntoDraft], () =>
                {
                    _owner.InsertSkill(_session!, name);
                    return Task.CompletedTask;
                });
                results.Children.Add(Feature("\uE74C", name, description, insert));
            }
            if (results.Children.Count == 0) results.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeNoMatchingSkills]));
        }
    }

    private async Task WebProviders()
    {
        var providers = await Api.WebListProvidersAsync(new { }, Token);
        var client = new SettingsParityClient(Api.Rpc);
        var document = await client.DescribeAsync(Token);
        var settings = document.Namespace("web");
        foreach (var (kind, title) in new[] { ("search", AppStrings.Current[AppStringKeys.NativeWebSearch]), ("fetch", AppStrings.Current[AppStringKeys.NativeReadWebPages]) })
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
                PlaceholderText = AppStrings.Current[AppStringKeys.NativeSavedServiceUnavailable], HorizontalAlignment = HorizontalAlignment.Stretch
            };
            Body.Children.Add(selector);
            if (settings == null || !document.Writable) { selector.IsEnabled = false; continue; }
            ActionButton(AppStrings.Current[AppStringKeys.NativeSave] + title + AppStrings.Current[AppStringKeys.NativeSettings], async () =>
            {
                if (selector.SelectedIndex < 0) { Notice(AppStrings.Current[AppStringKeys.NativeSelectAnAvailableService]); return; }
                var target = selector.SelectedIndex == 0 ? null : Field(options[selector.SelectedIndex - 1], "id");
                await client.SetFieldAsync(settings.Ns, key, target, settings.Revision, Token);
                await LoadAsync();
            });
        }
    }

    private async Task Catalogs()
    {
        var rows = await Api.A2uiListCatalogsAsync(new { }, Token);
        foreach (var row in rows.EnumerateArray())
        {
            var parts = row.GetProperty("components").EnumerateArray().Select(part => part.GetString()).ToArray();
            var title = row.TryGetProperty("description", out var description) ? description.GetString() : Field(row, "id");
            Body.Children.Add(new Expander
            {
                Header = Label(AppStrings.Current.Format(AppStringKeys.NativeComponents, title, parts.Length)), Content = Label(string.Join("、", parts)),
                HorizontalAlignment = HorizontalAlignment.Stretch
            });
        }
        if (rows.GetArrayLength() == 0) Line(AppStrings.Current[AppStringKeys.NativeNoInteractiveComponentsAvailable]);
    }

    private async Task Fleet()
    {
        if (!HasSession()) return;
        var result = await Api.InsightsGetFleetAsync(new { sessionId = _session }, Token);
        var sum = result.GetProperty("rollup");
        Line(AppStrings.Current.Format(AppStringKeys.NativeTasksLoadedTurns, Field(sum, "agentCount"), Field(sum, "liveCount"), Field(sum, "turns")));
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
            card.Margin = new Thickness(Math.Min(row.Depth, 4) * 12, 0, 0, 0);
            Body.Children.Add(card);
            foreach (var child in node.GetProperty("children").EnumerateArray().Reverse())
                pending.Push((child, row.Depth + 1));
        }
    }

    private async Task Upcoming()
    {
        var client = new Misi.Native.Core.AutomationParity.AutomationParityClient(Api.Rpc);
        var tasks = await client.UpcomingAsync(Token);
        foreach (var task in tasks)
            Body.Children.Add(Feature("\uE787", task.Title, task.Prompt));
        if (tasks.Length == 0) Line(AppStrings.Current[AppStringKeys.NativeNoScheduledTasksRunning]);
    }
}
