using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MagicJoystick.App;

// Discovers common local game library folders once on startup (read-only).
internal static class GameFolderDiscovery
{
    private static readonly string[] RelativeGameFolders =
    [
        @"Program Files (x86)\Steam\steamapps\common",
        @"Program Files\Steam\steamapps\common",
        @"Steam\steamapps\common",
        @"SteamLibrary\steamapps\common",
        @"Games\Steam\steamapps\common",
        @"Games\SteamLibrary\steamapps\common",
        @"Program Files\Epic Games",
        @"Epic Games",
        @"XboxGames",
        @"Riot Games",
        @"GOG Galaxy\Games",
        @"Program Files (x86)\GOG Galaxy\Games",
        @"Program Files (x86)\Ubisoft\Ubisoft Game Launcher\games",
        @"Ubisoft\Ubisoft Game Launcher\games",
        @"Program Files\EA Games",
        @"EA Games",
        @"WeGameApps\rail_apps",
        @"HoYoPlay\games",
        @"Program Files (x86)\Battle.net"
    ];

    internal static string[] Discover()
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var cleaned = path.Trim().Replace('/', '\\').TrimEnd('\\');
            if (cleaned.Length == 0 || !seen.Add(cleaned)) return;
            try { if (Directory.Exists(cleaned)) found.Add(cleaned); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
        }

        // Parse Steam libraryfolders.vdf if Steam is installed.
        foreach (var steamRoot in FindSteamRoots())
        {
            TryAdd(Path.Combine(steamRoot, "steamapps", "common"));
            var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;
            try
            {
                var content = File.ReadAllText(vdf);
                foreach (Match match in Regex.Matches(content, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase))
                {
                    var lib = match.Groups[1].Value.Replace("\\\\", "\\");
                    TryAdd(Path.Combine(lib, "steamapps", "common"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                var root = drive.RootDirectory.FullName;
                foreach (var relative in RelativeGameFolders)
                    TryAdd(Path.Combine(root, relative));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        return found.ToArray();
    }

    private static IEnumerable<string> FindSteamRoots()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void ReadKey(RegistryKey root, string subKey, string valueName)
        {
            try
            {
                using var key = root.OpenSubKey(subKey);
                if (key?.GetValue(valueName) is string value && !string.IsNullOrWhiteSpace(value))
                    roots.Add(value.Replace('/', '\\').TrimEnd('\\'));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
        }
        ReadKey(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
        ReadKey(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
        ReadKey(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");
        return roots;
    }
}
