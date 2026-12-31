using System.Collections;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using ClassIsland.ExamReminder.Models;
using ClassIsland.ExamReminder.Services;

namespace ClassIsland.ExamReminder.Views;

// Shared by the plugin page and the host's reminder-provider settings.
internal sealed class SettingStatusView : StackPanel
{
    private readonly string _id;
    private readonly Border _badge;
    private readonly TextBlock _source = Label("", 12);
    private readonly TextBlock _value = Label("", 12);
    private readonly TextBlock _hint = Label("", 12);

    public SettingStatusView(string id)
    {
        _id = id;
        Spacing = 6;
        _badge = new Border
        {
            CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 3),
            BorderThickness = new Thickness(1), Child = _source,
            Margin = new Thickness(0, 0, 10, 0)
        };
        BindTheme(_badge, Border.BackgroundProperty, "ControlFillColorSecondaryBrush");
        BindTheme(_badge, Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        _value.VerticalAlignment = VerticalAlignment.Center;
        var line = new WrapPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(_badge);
        line.Children.Add(_value);
        Children.Add(line);
        Children.Add(_hint);
        SizeChanged += (_, e) => { if (e.NewSize.Width > 0) _value.MaxWidth = e.NewSize.Width; };
        BindTheme(_hint, TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
    }

    public void Refresh(PluginSettings settings)
    {
        var locked = settings.ManagedLockedSettings.Contains(_id, StringComparer.Ordinal);
        var managed = settings.ManagedLocalSettings.ContainsKey(_id);
        _source.Text = locked ? "学校锁定" : managed ? "学校已下发" : "本机设置";
        BindTheme(_source, TextBlock.ForegroundProperty, locked ? "SystemFillColorCautionBrush"
            : managed ? "AccentFillColorDefaultBrush" : "TextFillColorSecondaryBrush");
        var value = Format(ManagedSettingsSchema.Property(_id).GetValue(settings));
        _value.Text = "当前值：" + value;
        _value.MaxLines = 2;
        _value.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(_value, value);
        _hint.IsVisible = managed || locked;
        _hint.Text = locked ? "由学校管理端统一设置，本机不可修改。"
            : managed ? "学校允许本机调整；再次下发配置时会更新此项。" : "由本机保存和管理。";
    }

    private string Format(object? value)
    {
        if (value is bool enabled) return enabled ? "开启" : "关闭";
        if (value is string text) return string.IsNullOrWhiteSpace(text) ? "空文本" : text;
        if (value is IEnumerable items)
        {
            var values = items.Cast<object>().ToArray();
            if (_id == "suppressedProviders") return $"已选择 {values.Length} 个提醒来源";
            return values.Length == 0 ? "空列表" : string.Join("、", values);
        }
        return Convert.ToString(value, CultureInfo.CurrentCulture) ?? "未设置";
    }

    internal static TextBlock Label(string text, double size = 13, bool bold = false)
    {
        var label = new TextBlock { Text = text, FontSize = size,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, TextWrapping = TextWrapping.Wrap };
        BindTheme(label, TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        return label;
    }

    internal static void BindTheme(AvaloniaObject target, AvaloniaProperty property, string key) =>
        target.Bind(property, new DynamicResourceExtension(key));
}

internal sealed class SettingsManagementBanner : Border
{
    private readonly TextBlock _title = SettingStatusView.Label("", 14, true);
    private readonly TextBlock _detail = SettingStatusView.Label("", 12);
    private readonly TextBlock _error = SettingStatusView.Label("", 12);

    public SettingsManagementBanner()
    {
        Padding = new Thickness(14, 12);
        CornerRadius = new CornerRadius(10);
        BorderThickness = new Thickness(1);
        Child = new StackPanel { Spacing = 5, Children = { _title, _detail, _error } };
        SettingStatusView.BindTheme(this, BackgroundProperty, "ControlFillColorSecondaryBrush");
        SettingStatusView.BindTheme(this, BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        SettingStatusView.BindTheme(_detail, TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        SettingStatusView.BindTheme(_error, TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
    }

    public void Refresh(PluginSettingsStore store)
    {
        var s = store.Settings;
        var managed = s.ManagedLocalSettings.Count;
        var locked = s.ManagedLockedSettings.Count;
        _title.Text = managed > 0 ? $"学校管理 {managed} 项 · 锁定 {locked} 项" : "当前使用本机设置";
        _detail.Text = s.ManagedSettingsRevision > 0
            ? $"学校配置修订 {s.ManagedSettingsRevision} 已应用并保存在本机；断网时继续使用。"
            : s.ServiceMode == "online" ? "在线版使用本机设置，不接收学校管理策略。"
            : "尚未收到学校配置。学校下发后，设置项会显示管理状态。";
        _error.IsVisible = !string.IsNullOrEmpty(store.SaveError);
        _error.Text = store.SaveError is { } error ? $"{error}；仍使用上一次有效设置。" : "";
    }
}
