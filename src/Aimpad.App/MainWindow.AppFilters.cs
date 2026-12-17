using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Aimpad.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Forms = System.Windows.Forms;

namespace Aimpad.App;

public sealed partial class MainWindow
{
    private volatile Settings filterSnapshot;
    private bool refreshingFolders, foldersRefreshed, folderRefreshFailed;

    private void RefreshFiltersUi()
    {
        void ShowApps(StackPanel list, List<string> apps)
        {
            list.Children.Clear();
            list.Visibility = apps.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            foreach (var app in apps)
                list.Children.Add(CreateRemovableRow(app, () =>
                {
                    var current = list == ScanDisabledAppsList ? settings.ScanDisabledApps : settings.DisabledApps;
                    current.Remove(app);
                    model.NotifyFiltersChanged();
                }));
        }
        ShowApps(ScanDisabledAppsList, settings.ScanDisabledApps);
        ShowApps(DisabledAppsList, settings.DisabledApps);

        GameFoldersList.Children.Clear();
        GameFoldersList.Visibility = settings.GameFolders.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var folder in settings.GameFolders)
            GameFoldersList.Children.Add(CreateRemovableRow(folder, () =>
            {
                settings.GameFolders.Remove(folder);
                model.NotifyFiltersChanged();
            }));

        RefreshFoldersText.Text = L.Get(refreshingFolders ? "RefreshingFolders" : "RefreshFolders");
        RefreshFoldersButton.IsEnabled = !refreshingFolders && settings.AutoDetectGameFolders;
        var detected = settings.DetectedGameFolders;
        var summary = !settings.AutoDetectGameFolders ? L.Get("DetectedFoldersDisabled")
            : detected is not { Count: > 0 } ? L.Get("DetectedFoldersEmpty")
            : L.Format("DetectedFoldersFound", detected.Count) + "\n" + string.Join("\n", detected);
        DetectedFoldersText.Text = folderRefreshFailed ? L.Get("FolderRefreshFailed") + "\n" + summary
            : foldersRefreshed && settings.AutoDetectGameFolders ? L.Get("FoldersRefreshed") + " · " + summary : summary;
    }

    private void RefreshFoldersClick(object sender, RoutedEventArgs e) => RefreshGameFolders();

    private async void RefreshGameFolders()
    {
        if (refreshingFolders) return;
        refreshingFolders = true;
        foldersRefreshed = folderRefreshFailed = false;
        RefreshFiltersUi();
        try
        {
            var found = await Task.Run(GameFolderDiscovery.Discover);
            if (closed) return;
            settings.DetectedGameFolders = [.. found];
            foldersRefreshed = true;
            model.NotifyFiltersChanged();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            folderRefreshFailed = true;
        }
        finally
        {
            refreshingFolders = false;
            if (!closed) RefreshFiltersUi();
        }
    }

    private static Grid CreateRemovableRow(string text, Action remove)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTipService.SetToolTip(label, text);
        var button = new Button { Content = L.Get("RemoveButton"), MinWidth = 104 };
        button.Click += (_, _) => remove();
        Grid.SetColumn(button, 1);
        row.Children.Add(label);
        row.Children.Add(button);
        return row;
    }

    private void AddAppClick(object sender, RoutedEventArgs e)
    {
        var skipScan = (Button)sender == AddSkipScanButton;
        var input = skipScan ? SkipScanInput : AppInput;
        model.SetAppFilter(input.Text, skipScan ? AppFilterMode.SkipAppScan : AppFilterMode.Pause);
        input.Text = "";
    }

    private void BrowseAppClick(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.OpenFileDialog
        {
            Title = L.Get("BrowseAppTitle"),
            Filter = L.Get("BrowseAppFilter"),
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dialog.FileName)) return;
        model.SetAppFilter(dialog.FileName, (Button)sender == BrowseSkipScanButton ? AppFilterMode.SkipAppScan : AppFilterMode.Pause);
    }

    private void BrowseFolderClick(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = L.Get("BrowseFolderDesc"),
            UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath)) return;
        if (settings.GameFolders.Any(folder => AppFilterPolicy.SameEntry(folder, dialog.SelectedPath))) return;
        settings.GameFolders.Add(dialog.SelectedPath);
        model.NotifyFiltersChanged();
    }
}
