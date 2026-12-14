using System;
using System.Collections.Generic;
using System.Linq;
using MagicJoystick.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace MagicJoystick.App;

public sealed partial class MainWindow
{
    private readonly Dictionary<(BindingAction Action, int Slot), ComboBox> bindingChoices = new();
    private bool refreshingChoices;
    private ContentDialog? bindingConflict;

    private static string ActionLabel(BindingAction action) => action switch
    {
        BindingAction.LeftClick => "鼠标左键",
        BindingAction.RightClick => "独立右键",
        BindingAction.TaskView => "任务视图",
        BindingAction.ToggleSnap => "控件吸附开关",
        BindingAction.ShowWindow => "打开控制台",
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    private void PopulateButtonChoices()
    {
        foreach (var action in Enum.GetValues<BindingAction>())
        {
            var group = new StackPanel { Spacing = 6 };
            var title = ActionLabel(action);
            group.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
            if (action == BindingAction.LeftClick)
                group.Children.Add(new TextBlock
                {
                    Text = "短按单击，长按触发右键。要拖动，请按住并在右键触发前拨动左摇杆。",
                    Style = (Style)Application.Current.Resources["SecondaryTextStyle"]
                });
            var row = new Grid { ColumnSpacing = 8 };
            for (int slot = 0; slot < ButtonBindings.SlotCount; slot++)
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var box = new ComboBox
                {
                    ItemsSource = SettingsViewModel.ButtonLabels,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    MinWidth = 0
                };
                AutomationProperties.SetName(box, $"{title}，按键 {slot + 1}");
                bindingChoices.Add((action, slot), box);
                int index = slot;
                box.SelectionChanged += (_, _) => ChangeBinding(box, action, index);
                Grid.SetColumn(box, slot);
                row.Children.Add(box);
            }
            group.Children.Add(row);
            BindingRows.Children.Add(group);
        }
        RefreshBindingChoices();
    }

    private void RefreshBindingChoices()
    {
        refreshingChoices = true;
        try
        {
            foreach (var (key, box) in bindingChoices)
                box.SelectedIndex = Array.IndexOf(SettingsViewModel.ButtonOptions, settings.Bindings[key.Action][key.Slot]);
        }
        finally { refreshingChoices = false; }
    }

    private async void ChangeBinding(ComboBox box, BindingAction action, int slot)
    {
        if (refreshingChoices || bindingConflict is not null || box.SelectedIndex < 0) return;
        var button = SettingsViewModel.ButtonOptions[box.SelectedIndex];
        if (button == settings.Bindings[action][slot]) return;
        if (model.TryBind(action, slot, button)) return;

        // The saved controls stay active while the dialog is open. Dismissing
        // it, including via Escape, must leave both assignments untouched.
        RefreshBindingChoices();
        if (settings.Bindings.OwnerOf(button) is not { } owner) return;
        if (owner == action)
        {
            int current = Array.IndexOf(settings.Bindings[action].ToArray(), button);
            bindingChoices[(action, current)].Focus(FocusState.Programmatic);
            return;
        }
        bindingConflict = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "按键冲突",
            Content = $"所选按键　{SettingsViewModel.LabelOf(button)}\n原有功能　{ActionLabel(owner)}\n新的功能　{ActionLabel(action)}\n\n使用新设定会解除此按键与「{ActionLabel(owner)}」的绑定。",
            PrimaryButtonText = "使用新设定",
            CloseButtonText = "保留原有设定",
            DefaultButton = ContentDialogButton.Close
        };
        try
        {
            if (await bindingConflict.ShowAsync() == ContentDialogResult.Primary && !closed)
                model.TryBind(action, slot, button, replace: true);
        }
        finally { bindingConflict = null; }
    }

    private void UpdateGuideLabels()
    {
        string Keys(BindingAction action)
        {
            var labels = settings.Bindings[action].ToArray().Where(b => b != GamepadButton.None).Select(SettingsViewModel.LabelOf);
            return string.Join("  ·  ", labels.DefaultIfEmpty("未绑定"));
        }
        GuideConfirmKey.Text = Keys(BindingAction.LeftClick);
        GuideRightClickKey.Text = Keys(BindingAction.RightClick);
        GuideSnapKey.Text = Keys(BindingAction.ToggleSnap);
        GuideShowWindowKey.Text = Keys(BindingAction.ShowWindow);
        GuideTaskViewKey.Text = Keys(BindingAction.TaskView);
    }
}
