using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.ExamReminder.Services;

namespace ClassIsland.ExamReminder.Views;

public sealed class ExamReminderProviderControlSettings
{
    public bool EnableBeforeStartReminder { get; set; } = true;
    public bool EnableStartReminder { get; set; } = true;
    public bool EnableBeforeEndReminder { get; set; } = true;
    public bool EnableExamEndReminder { get; set; } = true;
    public bool EnableExamChangeReminder { get; set; } = true;
    public bool EnableDayBeforeReminder { get; set; }
}

public sealed class ExamReminderProviderSettingsControl : NotificationProviderControlBase<ExamReminderProviderControlSettings>
{
    private readonly PluginSettingsStore _store;
    private readonly Dictionary<ReminderType, CheckBox> _checks = [];
    private readonly Dictionary<ReminderType, SettingStatusView> _statuses = [];
    private readonly SettingsManagementBanner _managementBanner = new();
    private readonly TextBlock _selection = SettingStatusView.Label("", 12);

    public ExamReminderProviderSettingsControl(PluginSettingsStore store)
    {
        _store = store;
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = "提醒类型",
            FontSize = 18,
            FontWeight = Avalonia.Media.FontWeight.SemiBold
        });
        panel.Children.Add(new TextBlock
        {
            Text = "选择本插件要显示的提醒。具体时间节点和文案请在插件设置页配置。",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.72
        });

        panel.Children.Add(_managementBanner);
        panel.Children.Add(_selection);

        foreach (var item in ExamSchedule.ReminderTypes)
        {
            var check = new CheckBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = item.Title, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                        new TextBlock
                        {
                            Text = item.Description,
                            FontSize = 12,
                            Opacity = 0.64,
                            TextWrapping = Avalonia.Media.TextWrapping.Wrap
                        }
                    }
                }
            };
            check.Click += (_, _) =>
            {
                var enabled = check.IsChecked == true;
                _store.Update(settings => ExamSchedule.SetReminderTypeEnabled(settings, item.Type, enabled));
                SetProviderSetting(item.Type, ExamSchedule.IsReminderTypeEnabled(_store.Settings, item.Type));
            };
            var status = new SettingStatusView(SettingId(item.Type)) { Margin = new Thickness(28, 6, 0, 0) };
            var row = new Border
            {
                Padding = new Thickness(14), CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Child = new StackPanel { Spacing = 4, Children = { check, status } }
            };
            SettingStatusView.BindTheme(row, Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
            SettingStatusView.BindTheme(row, Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
            _checks[item.Type] = check;
            _statuses[item.Type] = status;
            panel.Children.Add(row);
        }

        panel.Children.Add(new TextBlock
        {
            Text = "自动考试模式按绑定班级的完整适用日程运行，不受提醒类型选择影响。",
            FontSize = 12,
            Opacity = 0.64,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        });
        Content = new ScrollViewer
        {
            MinHeight = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 4, 4, 18),
                Child = panel
            }
        };
        AttachedToVisualTree += (_, _) =>
        {
            _store.Changed -= OnStoreChanged;
            _store.Changed += OnStoreChanged;
            Refresh();
        };
        DetachedFromVisualTree += (_, _) => _store.Changed -= OnStoreChanged;
        Refresh();
    }

    private void OnStoreChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) Refresh();
        else Dispatcher.UIThread.Post(Refresh);
    }

    private void Refresh()
    {
        _managementBanner.Refresh(_store);
        var enabledCount = ExamSchedule.ReminderTypes.Count(item => ExamSchedule.IsReminderTypeEnabled(_store.Settings, item.Type));
        _selection.Text = $"已开启 {enabledCount} / {_checks.Count} 类提醒 · 学校锁定项仅可查看";
        foreach (var (type, check) in _checks)
        {
            check.IsChecked = ExamSchedule.IsReminderTypeEnabled(_store.Settings, type);
            var id = SettingId(type);
            _statuses[type].Refresh(_store.Settings);
            check.IsEnabled = !_store.IsManagedLocked(id);
            ToolTip.SetTip(check, check.IsEnabled ? null : "由学校管理端统一设置");
        }
    }

    private static string SettingId(ReminderType type) => type switch
    {
        ReminderType.Upcoming => "enableBeforeStartReminder",
        ReminderType.Start => "enableStartReminder",
        ReminderType.BeforeEnd => "enableBeforeEndReminder",
        ReminderType.Ended => "enableExamEndReminder",
        ReminderType.ScheduleChange => "enableExamChangeReminder",
        _ => "enableDayBeforeReminder"
    };

    private void SetProviderSetting(ReminderType type, bool enabled)
    {
        switch (type)
        {
            case ReminderType.Upcoming: Settings.EnableBeforeStartReminder = enabled; break;
            case ReminderType.Start: Settings.EnableStartReminder = enabled; break;
            case ReminderType.BeforeEnd: Settings.EnableBeforeEndReminder = enabled; break;
            case ReminderType.Ended: Settings.EnableExamEndReminder = enabled; break;
            case ReminderType.ScheduleChange: Settings.EnableExamChangeReminder = enabled; break;
            case ReminderType.DayBefore: Settings.EnableDayBeforeReminder = enabled; break;
        }
    }
}
