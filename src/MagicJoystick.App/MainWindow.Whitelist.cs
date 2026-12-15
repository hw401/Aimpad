using System;
using System.Linq;
using MagicJoystick.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Forms = System.Windows.Forms;

namespace MagicJoystick.App;

public sealed partial class MainWindow
{
    private void RefreshWhitelistUi()
    {
        DisabledAppsList.Children.Clear();
        if (settings.DisabledApps.Count == 0)
        {
            DisabledAppsList.Children.Add(new TextBlock
            {
                Text = "暂无自定义程序",
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            });
        }
        else
        {
            foreach (var app in settings.DisabledApps.ToArray())
                DisabledAppsList.Children.Add(CreateRemovableRow(app, () =>
                {
                    settings.DisabledApps.Remove(app);
                    model.NotifyWhitelistChanged();
                }));
        }

        GameFoldersList.Children.Clear();
        foreach (var folder in settings.GameFolders.ToArray())
            GameFoldersList.Children.Add(CreateRemovableRow(folder, () =>
            {
                settings.GameFolders.Remove(folder);
                model.NotifyWhitelistChanged();
            }));

        DetectedFoldersText.Text = !settings.AutoDetectGameFolders
            ? "已关闭自动识别游戏目录"
            : detectedGameFolders.Length == 0
                ? "未在本机检测到常见游戏库目录，可手动添加。"
                : $"已自动识别 {detectedGameFolders.Length} 个游戏目录：" + string.Join("；", detectedGameFolders);
    }

    private static Grid CreateRemovableRow(string text, Action remove)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var button = new Button { Content = "移除", MinWidth = 104 };
        button.Click += (_, _) => remove();
        Grid.SetColumn(button, 1);
        row.Children.Add(label);
        row.Children.Add(button);
        return row;
    }

    // Publish immutable copies of the two editable lists to the scanner thread.
    private volatile Settings filterSnapshot;
    private Settings CopyFilter() => new()
    {
        DisabledApps = [.. settings.DisabledApps],
        GameFolders = [.. settings.GameFolders],
        FilterSteam = settings.FilterSteam,
        AutoDetectGameFolders = settings.AutoDetectGameFolders
    };

    private void AddAppClick(object sender, RoutedEventArgs e)
    {
        var entry = AppInput.Text?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(entry)) return;
        settings.DisabledApps.Add(entry);
        settings.Clamp();
        AppInput.Text = "";
        model.NotifyWhitelistChanged();
    }

    private void BrowseAppClick(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.OpenFileDialog
        {
            Title = "选择要禁用吸附的程序",
            Filter = "可执行程序 (*.exe)|*.exe|所有文件 (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dialog.FileName)) return;
        settings.DisabledApps.Add(dialog.FileName);
        settings.Clamp();
        model.NotifyWhitelistChanged();
    }

    private void BrowseFolderClick(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = "选择游戏安装目录（该目录下所有程序将自动禁用吸附）",
            UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath)) return;
        settings.GameFolders.Add(dialog.SelectedPath);
        settings.Clamp();
        model.NotifyWhitelistChanged();
    }
}
