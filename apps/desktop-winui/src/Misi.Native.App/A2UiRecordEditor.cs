using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Rendering;
using static Misi.Native.Core.Rendering.A2UiExpressions;

namespace Misi.Native.App;

internal sealed partial class A2UiView
{
    private FrameworkElement ActionReview(string message, JsonObject action, A2UiExpressions expressions)
    {
        if (action["includePaths"] is not JsonArray paths) return Label(message);
        var included = paths.Select(item => expressions.Bind(Text(item))).ToHashSet();
        var checks = _reviewChecks.Where(item => item.Scope.LastIndexOf('/') is var end && end > 0
            && included.Contains(item.Scope[..end])).ToArray();
        if (checks.Length == 0) return Label(message);
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Label(message));
        panel.Children.Add(Label($"已选 {checks.Count(item => item.Check.IsChecked == true)} / {checks.Length} 项", 14, colors.Accent));
        var choices = _reviewChoices.ToLookup(item => item.Scope, item => item.Picker);
        foreach (var (scope, check, label) in checks)
        {
            var selected = check.IsChecked == true;
            var entry = new StackPanel { Spacing = 4 };
            entry.Children.Add(Label(label, 14, selected ? colors.Ink : colors.Secondary));
            if (!selected) entry.Children.Add(Label("未选中", 12, colors.Secondary));
            foreach (var picker in choices[scope])
                entry.Children.Add(Label(picker.SelectedItem?.ToString() ?? "未选择", 12, colors.Secondary));
            panel.Children.Add(Box(entry, true));
        }
        return new ScrollViewer { Content = panel, MaxHeight = Root.XamlRoot.Size.Height * 0.55,
            HorizontalContentAlignment = HorizontalAlignment.Stretch };
    }

    private async Task EditRecordAsync(JsonObject[] fields, JsonObject row, string rowsPath, int index)
    {
        if (_dialog != null || _disposed || _busy || index < 0 || Root.XamlRoot == null) return;
        var generation = _generation;
        var recordPath = $"{rowsPath}/{index}";
        var form = new StackPanel { Spacing = 12 };
        var inputs = new List<(string Path, JsonValue Original, TextBox Editor)>();
        var toggles = new List<(string Path, bool Original, CheckBox Editor)>();
        foreach (var field in fields.DistinctBy(field => Text(field["key"])))
        {
            var key = Text(field["key"]);
            if (row[key] is not JsonValue original) continue;
            var path = recordPath + "/" + key.Replace("~", "~0").Replace("/", "~1");
            if (A2UiData.Resolve(path) == null) continue;
            var caption = Text(field["label"] ?? field["key"]);
            if (original.TryGetValue<bool>(out var value))
            {
                var toggle = new CheckBox { Content = caption, IsChecked = value };
                toggles.Add((path, value, toggle));
                form.Children.Add(toggle);
            }
            else
            {
                var editor = new TextBox { Header = caption, Text = original.ToString() };
                inputs.Add((path, original, editor));
                form.Children.Add(editor);
            }
        }
        if (form.Children.Count == 0) return;
        var error = Label("", 13, colors.Danger);
        form.Children.Add(error);
        var edits = new List<JsonObject>();
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme,
            Title = "编辑此行", PrimaryButtonText = "应用到草稿", CloseButtonText = "取消",
            Content = new ScrollViewer { Content = form, MaxHeight = Math.Min(400, Root.XamlRoot.Size.Height * 0.55) },
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            edits.Clear();
            foreach (var (path, original, editor) in inputs)
            {
                if (original.ToString() == editor.Text) continue;
                JsonNode? next = editor.Text;
                if (original.GetValueKind() == JsonValueKind.Number)
                {
                    try { next = JsonNode.Parse(editor.Text); }
                    catch (JsonException) { next = null; }
                    if (next?.GetValueKind() != JsonValueKind.Number || Number(next) is not double n || !double.IsFinite(n))
                    {
                        args.Cancel = true;
                        error.Text = $"请为“{editor.Header}”输入有效数字";
                        editor.Focus(FocusState.Programmatic);
                        return;
                    }
                }
                edits.Add(new JsonObject { ["path"] = path, ["value"] = next });
            }
            foreach (var (path, original, editor) in toggles)
                if (editor.IsChecked is bool value && value != original)
                    edits.Add(new JsonObject { ["path"] = path, ["value"] = value });
        };
        _dialog = dialog;
        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || edits.Count == 0 || _disposed) return;
            if (_generation != generation || !JsonNode.DeepEquals(row, A2UiData.Read(_model, recordPath)))
            {
                Notice("表格已更新，请重新选择要编辑的行", true);
                return;
            }
            Change(edits);
        }
        catch (System.Runtime.InteropServices.COMException) when (!_disposed)
        {
            Notice("暂时无法编辑，请关闭其他对话框后重试", true);
        }
        finally { _dialog = null; }
    }
}
