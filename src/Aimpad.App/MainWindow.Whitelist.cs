using System;
using System.Linq;
using Aimpad.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Forms = System.Windows.Forms;

namespace Aimpad.App;

public sealed partial class MainWindow
{
    private void RefreshWhitelistUi()
    {
        DisabledAppsList.Children.Clear();
        if (settings.DisabledApps.Count == 0)
        {
            DisabledAppsList.Children.Add(new TextBlock
            {
                Text = L.Get("NoCustomApps"),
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
            ? L.Get("DetectedFoldersDisabled")
            : detectedGameFolders.Length == 0
                ? L.Get("DetectedFoldersEmpty")
                : L.Format("DetectedFoldersFound", detectedGameFolders.Length, string.Join(L.Get("ListSeparator"), detectedGameFolders));
    }

    private static Grid CreateRemovableRow(string text, Action remove)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var button = new Button { Content = L.Get("RemoveButton"), MinWidth = 104 };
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
            Title = L.Get("BrowseAppTitle"),
            Filter = L.Get("BrowseAppFilter"),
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
            Description = L.Get("BrowseFolderDesc"),
            UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath)) return;
        settings.GameFolders.Add(dialog.SelectedPath);
        settings.Clamp();
        model.NotifyWhitelistChanged();
    }
}
