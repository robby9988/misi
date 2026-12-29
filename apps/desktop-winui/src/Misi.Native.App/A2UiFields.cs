using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Rendering;
using static Misi.Native.Core.Rendering.A2UiExpressions;

namespace Misi.Native.App;

internal sealed partial class A2UiView
{
    private FrameworkElement Field(string type, string label, Func<string, JsonNode?> prop, string? path, string? scope)
    {
        var value = A2UiData.Read(_model, path);
        var enabled = !_busy && _surface.Status != "closed" && path is not (null or "" or "/") && !Truth(prop("disabled"));
        var generation = _generation;
        void Write(JsonNode? next, bool rebuild = true)
        {
            if (!enabled || generation != _generation || JsonNode.DeepEquals(next, A2UiData.Read(_model, path))) return;
            Change([new JsonObject { ["path"] = path, ["value"] = next }], rebuild);
        }
        var panel = new StackPanel { Spacing = 4 };
        void ColorCheck(CheckBox box)
        {
            box.Resources["CheckBoxCheckBackgroundFillChecked"] = colors.Accent;
            box.Resources["CheckBoxCheckBackgroundStrokeChecked"] = colors.Accent;
        }
        var minimum = Number(prop("min"));
        var maximum = Number(prop("max"));
        var step = Number(prop("step")) ?? 1;
        if (step <= 0) step = 1;
        if (minimum > maximum) throw new InvalidDataException("数值范围无效");
        switch (type)
        {
            case "CheckBox":
                var check = new CheckBox { Content = Label(label), IsChecked = Truth(value), IsEnabled = enabled, MinWidth = 0 };
                ColorCheck(check);
                if (scope != null && path?.StartsWith(scope + "/", StringComparison.Ordinal) == true && label.Length > 0)
                    _reviewChecks.Add((scope, check, label));
                check.Click += (_, _) => Write(check.IsChecked == true);
                return check;
            case "Switch":
                var toggle = new ToggleSwitch { Header = label, IsOn = Truth(value), OnContent = "开", OffContent = "关", IsEnabled = enabled };
                toggle.Toggled += (_, _) => Write(toggle.IsOn);
                return toggle;
            case "NumberField":
                var number = new NumberBox
                {
                    Header = label, Minimum = minimum ?? -double.MaxValue, Maximum = maximum ?? double.MaxValue,
                    SmallChange = step, Value = Number(value) ?? double.NaN, IsEnabled = enabled,
                    SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                };
                number.ValueChanged += (_, e) => Write(double.IsFinite(e.NewValue) ? JsonValue.Create(e.NewValue) : null, false);
                return number;
            case "Slider":
                var low = minimum ?? 0;
                var high = maximum ?? 100;
                if (low > high) throw new InvalidDataException("滑块范围无效");
                var slider = new Slider
                {
                    Minimum = low, Maximum = high, StepFrequency = step, IsEnabled = enabled,
                    Value = Math.Clamp(Number(value) ?? low, low, high),
                };
                var caption = Label("");
                var unit = Text(prop("unit"));
                _bindings.Add(() => caption.Text = $"{label}  {slider.Value}{unit}");
                slider.ValueChanged += (_, e) => Write(e.NewValue, false);
                panel.Children.Add(caption);
                panel.Children.Add(slider);
                return panel;
            case "ChoicePicker":
                var options = (prop("options") as JsonArray)?.OfType<JsonObject>()
                    .Where(o => Text(o["value"]).Length > 0).ToArray() ?? [];
                if (options.Length == 0) return Label("暂无可选项", 12, colors.Secondary);
                if (Truth(prop("multiple")))
                {
                    if (label.Length > 0) panel.Children.Add(Label(label));
                    foreach (var option in options)
                    {
                        var key = Text(option["value"]);
                        var choice = new CheckBox
                        {
                            Content = Label(Text(option["label"] ?? option["value"])), IsEnabled = enabled,
                            IsChecked = value is JsonArray selected && selected.Any(v => Text(v) == key),
                        };
                        ColorCheck(choice);
                        choice.Click += (_, _) =>
                        {
                            var next = new JsonArray();
                            if (value is JsonArray prior)
                                foreach (var item in prior.Where(v => Text(v) != key)) next.Add(item?.DeepClone());
                            if (choice.IsChecked == true) next.Add(key);
                            Write(next);
                        };
                        panel.Children.Add(choice);
                    }
                    return panel;
                }
                var picker = new ComboBox { IsEnabled = enabled, HorizontalAlignment = HorizontalAlignment.Stretch,
                    PlaceholderText = "请选择", CornerRadius = new CornerRadius(6), MinWidth = 0, FontSize = 12 };
                if (label.Length > 0) picker.Header = label;
                foreach (var option in options) picker.Items.Add(Text(option["label"] ?? option["value"]));
                picker.SelectedIndex = Array.FindIndex(options, entry => Text(entry["value"]) == Text(value));
                if (scope != null && path?.StartsWith(scope + "/", StringComparison.Ordinal) == true)
                    _reviewChoices.Add((scope, picker));
                picker.SelectionChanged += (_, _) =>
                {
                    if (picker.SelectedIndex >= 0) Write(Text(options[picker.SelectedIndex]["value"]));
                };
                return picker;
            case "DateTimeInput":
                var mode = Text(prop("mode"));
                var dateTime = Text(value).Split('T');
                var dateText = mode == "time" ? "" : dateTime[0];
                var timeText = mode == "time" ? dateTime[0] : dateTime.ElementAtOrDefault(1) ?? "";
                void Commit()
                {
                    if (mode == "datetime-local" && dateText.Length > 0 && timeText.Length == 0) return;
                    Write(mode == "time" ? timeText : mode == "datetime-local" && dateText.Length > 0
                        ? $"{dateText}T{timeText}" : dateText, false);
                }
                if (label.Length > 0) panel.Children.Add(Label(label));
                if (mode != "time")
                {
                    var date = new CalendarDatePicker { IsEnabled = enabled, PlaceholderText = "选择日期" };
                    if (DateTimeOffset.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var parsed)) date.Date = parsed;
                    date.DateChanged += (_, e) =>
                    {
                        dateText = e.NewDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
                        Commit();
                    };
                    panel.Children.Add(date);
                }
                if (mode is "time" or "datetime-local")
                {
                    var time = new TimePicker { IsEnabled = enabled, ClockIdentifier = "24HourClock" };
                    if (TimeSpan.TryParse(timeText, CultureInfo.InvariantCulture, out var parsedTime)
                        && parsedTime >= TimeSpan.Zero && parsedTime < TimeSpan.FromDays(1)) time.SelectedTime = parsedTime;
                    time.SelectedTimeChanged += (_, e) =>
                    {
                        timeText = e.NewTime?.ToString(@"hh\:mm", CultureInfo.InvariantCulture) ?? "";
                        Commit();
                    };
                    panel.Children.Add(time);
                }
                return panel;
            default:
                var multiline = Truth(prop("multiline"));
                var field = new TextBox { Text = Text(value), PlaceholderText = Text(prop("placeholder")),
                    IsEnabled = enabled, AcceptsReturn = multiline, MinHeight = multiline ? 80 : 32,
                    TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap };
                if (label.Length > 0) field.Header = label;
                if (enabled) _editors[path!] = field;
                field.TextChanged += (_, _) => Write(field.Text, false);
                return field;
        }
    }
}
