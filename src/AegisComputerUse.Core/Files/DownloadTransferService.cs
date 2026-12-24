using System.IO;
using System.Text;
using System.Text.Json;
using AegisComputerUse.Core.Native;

namespace AegisComputerUse.Core.Files;

public sealed record MovedDownloadItem(string FileName, string SourcePath, string DestinationPath, long SizeBytes);

public sealed record MoveDownloadsOutcome(
    IReadOnlyList<MovedDownloadItem> MovedFiles,
    string SummaryMessage);

/// <summary>
/// Universal, security-hardened file &amp; download transfer helper for Computer Use across ANY browser or desktop app.
/// Lets the agent verify user-specified folders and move newly downloaded files directly to the user's target folder
/// without opening File Explorer (Проводник) or clicking around desktop folders.
/// </summary>
public static class DownloadTransferService
{
    private static readonly HashSet<string> BlockedExecutableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msp", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe",
        ".js", ".jse", ".wsf", ".wsh", ".scr", ".pif", ".com", ".dll", ".sys",
        ".drv", ".hta", ".cpl", ".msc", ".jar", ".reg", ".lnk", ".url"
    };

    private static readonly HashSet<string> PartialDownloadExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".crdownload", ".part", ".opdownload", ".tmp", ".download"
    };

    public static IReadOnlyList<string> DiscoverDownloadDirectories()
    {
        var dirs = new List<string>(8);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                string full = Path.GetFullPath(dir.Trim().Trim('"'));
                if (Directory.Exists(full) && seen.Add(full))
                {
                    dirs.Add(full);
                }
            }
            catch { }
        }

        TryAdd(Win32Interop.TryGetSystemDownloadsFolder());

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            TryAdd(Path.Combine(userProfile, "Downloads"));
            TryAdd(Path.Combine(userProfile, "Загрузки"));
        }

        TryAdd(@"D:\Загрузки");
        TryAdd(@"D:\Downloads");

        // Discover custom download.default_directory across Chromium-family browsers (Chrome, Edge, Yandex, Brave, Vivaldi, Opera)
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string[] prefsCandidates =
        [
            Path.Combine(localAppData, "Google", "Chrome", "User Data", "Default", "Preferences"),
            Path.Combine(localAppData, "Microsoft", "Edge", "User Data", "Default", "Preferences"),
            Path.Combine(localAppData, "Yandex", "YandexBrowser", "User Data", "Default", "Preferences"),
            Path.Combine(localAppData, "BraveSoftware", "Brave-Browser", "User Data", "Default", "Preferences"),
            Path.Combine(localAppData, "Vivaldi", "User Data", "Default", "Preferences"),
            Path.Combine(roamingAppData, "Opera Software", "Opera Stable", "Preferences")
        ];

        foreach (string prefFile in prefsCandidates)
        {
            try
            {
                if (!File.Exists(prefFile)) continue;
                using var fs = new FileStream(prefFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (fs.Length > 8 * 1024 * 1024) continue;
                using var doc = JsonDocument.Parse(fs);
                if (doc.RootElement.TryGetProperty("download", out var dlEl) &&
                    dlEl.ValueKind == JsonValueKind.Object &&
                    dlEl.TryGetProperty("default_directory", out var ddEl) &&
                    ddEl.GetString() is string customDir)
                {
                    TryAdd(customDir);
                }
            }
            catch { }
        }

        // Include common desktop messenger download subfolders inside discovered download roots
        foreach (string baseDir in dirs.ToArray())
        {
            TryAdd(Path.Combine(baseDir, "Telegram Desktop"));
        }

        return dirs;
    }

    public static HashSet<string> CaptureBaselineDownloadSnapshot()
    {
        var snapshot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string dir in DiscoverDownloadDirectories())
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(dir))
                {
                    snapshot.Add(file);
                }
            }
            catch { }
        }
        return snapshot;
    }

    public static bool IsForbiddenSystemPath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return true;
        string normalized = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // Never allow drive root directly (e.g. C:\ or D:\) as an unmanaged dump target
        string? root = Path.GetPathRoot(fullPath)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.IsNullOrEmpty(root) &&
            string.Equals(normalized, root, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Allow explicit subdirectories inside the OS Temp folder while blocking all other AppData directories
        string tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
        if (normalized.StartsWith(tempRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string[] forbiddenRoots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.SystemX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup)
        ];

        foreach (string fb in forbiddenRoots)
        {
            if (string.IsNullOrWhiteSpace(fb)) continue;
            string fbNorm = Path.GetFullPath(fb).TrimEnd(Path.DirectorySeparatorChar);
            if (normalized.Equals(fbNorm, StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith(fbNorm + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (normalized.Contains(@"\.gemini", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains(@"\.ssh", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains(@"\.aws", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains(@"\.gnupg", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    public static bool IsPathExplicitlyAuthorizedByUserPrompt(string fullPath, string? userPrompt, string? sandboxRoot)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || IsForbiddenSystemPath(fullPath))
            return false;

        string norm = Path.GetFullPath(fullPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!string.IsNullOrWhiteSpace(sandboxRoot))
        {
            try
            {
                string sbNorm = Path.GetFullPath(sandboxRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (norm.Equals(sbNorm, StringComparison.OrdinalIgnoreCase) ||
                    norm.StartsWith(sbNorm + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch { }
        }

        if (string.IsNullOrWhiteSpace(userPrompt))
            return false;

        string promptNorm = userPrompt.Replace('/', '\\');
        return promptNorm.Contains(norm, StringComparison.OrdinalIgnoreCase);
    }

    public static string ListFolderFilesSummary(string folderPath)
    {
        string full = Path.GetFullPath(folderPath.Trim().Trim('"'));
        if (IsForbiddenSystemPath(full))
            throw new UnauthorizedAccessException($"Access to system path '{full}' is blocked by security policy.");

        if (!Directory.Exists(full))
            return $"Folder '{full}' does not exist yet (move_recent_downloads will create it automatically when moving downloaded files).";

        var files = new DirectoryInfo(full)
            .EnumerateFiles()
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Take(30)
            .ToList();

        if (files.Count == 0)
            return $"Folder '{full}' exists and is currently empty (0 files).";

        var sb = new StringBuilder(1024);
        sb.AppendLine($"Folder '{full}' contains {files.Count} recent file(s):");
        foreach (FileInfo fi in files)
        {
            sb.AppendLine($"  • {fi.Name} ({fi.Length:N0} bytes, modified {fi.LastWriteTime:HH:mm:ss})");
        }
        return sb.ToString().TrimEnd();
    }

    public static async Task<MoveDownloadsOutcome> MoveRecentDownloadsAsync(
        string destinationFolder,
        IReadOnlySet<string> baselineFiles,
        DateTime turnStartUtc,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(destinationFolder))
            throw new ArgumentException("destination_folder is required.");

        string destFull = Path.GetFullPath(destinationFolder.Trim().Trim('"'));
        if (IsForbiddenSystemPath(destFull))
            throw new UnauthorizedAccessException($"Destination path '{destFull}' is restricted by security policy.");

        IReadOnlyList<string> downloadDirs = DiscoverDownloadDirectories();
        if (downloadDirs.Count == 0)
            return new MoveDownloadsOutcome([], "Could not locate a system Downloads folder on this machine.");

        // 1. Wait up to 10s if any active partial download (.crdownload / .part / .opdownload) is currently finishing
        DateTime waitDeadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < waitDeadline)
        {
            ct.ThrowIfCancellationRequested();
            bool hasActivePartial = false;
            foreach (string dir in downloadDirs)
            {
                try
                {
                    foreach (string f in Directory.EnumerateFiles(dir))
                    {
                        string ext = Path.GetExtension(f);
                        if (PartialDownloadExtensions.Contains(ext) &&
                            File.GetLastWriteTimeUtc(f) >= turnStartUtc.AddSeconds(-10))
                        {
                            hasActivePartial = true;
                            break;
                        }
                    }
                }
                catch { }
                if (hasActivePartial) break;
            }

            if (!hasActivePartial) break;
            await Task.Delay(250, ct).ConfigureAwait(false);
        }

        // Brief settle if a file literally just landed within the last 150ms
        await Task.Delay(120, ct).ConfigureAwait(false);

        // 2. Collect newly arrived safe non-executable files downloaded during this turn
        var candidates = new List<FileInfo>();
        DateTime cutoffUtc = turnStartUtc.AddSeconds(-3);

        foreach (string dir in downloadDirs)
        {
            if (string.Equals(dir.TrimEnd(Path.DirectorySeparatorChar), destFull.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                foreach (string filePath in Directory.EnumerateFiles(dir))
                {
                    string ext = Path.GetExtension(filePath);
                    if (PartialDownloadExtensions.Contains(ext) || BlockedExecutableExtensions.Contains(ext))
                        continue;

                    var fi = new FileInfo(filePath);
                    if (!fi.Exists || fi.Length <= 0)
                        continue;

                    bool isNewPath = !baselineFiles.Contains(filePath);
                    bool isFreshTimestamp = fi.CreationTimeUtc >= cutoffUtc || fi.LastWriteTimeUtc >= cutoffUtc;
                    if (isNewPath || isFreshTimestamp)
                    {
                        candidates.Add(fi);
                    }
                }
            }
            catch { }
        }

        if (candidates.Count == 0)
        {
            return new MoveDownloadsOutcome(
                [],
                $"No newly downloaded files found in Downloads ({string.Join(", ", downloadDirs)}) since this task started. First trigger the download inside the target app/browser (e.g. open the photo/file and click 'Download' / 'Скачать'), then call move_recent_downloads again.");
        }

        Directory.CreateDirectory(destFull);
        var moved = new List<MovedDownloadItem>(candidates.Count);

        foreach (FileInfo src in candidates.OrderBy(c => c.CreationTimeUtc))
        {
            ct.ThrowIfCancellationRequested();
            string targetPath = GetNonCollidingDestinationPath(destFull, src.Name);
            try
            {
                File.Move(src.FullName, targetPath);
                moved.Add(new MovedDownloadItem(Path.GetFileName(targetPath), src.FullName, targetPath, src.Length));
            }
            catch (IOException)
            {
                // Retry once after 300ms if browser virus-scan still holds a brief read handle
                await Task.Delay(300, ct).ConfigureAwait(false);
                targetPath = GetNonCollidingDestinationPath(destFull, src.Name);
                File.Move(src.FullName, targetPath);
                moved.Add(new MovedDownloadItem(Path.GetFileName(targetPath), src.FullName, targetPath, src.Length));
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Successfully moved {moved.Count} newly downloaded file(s) into '{destFull}':");
        foreach (var m in moved)
        {
            sb.AppendLine($"  • {m.FileName} ({m.SizeBytes:N0} bytes) -> {m.DestinationPath}");
        }
        return new MoveDownloadsOutcome(moved, sb.ToString().TrimEnd());
    }

    private static string GetNonCollidingDestinationPath(string destFolder, string fileName)
    {
        string safeName = Path.GetFileName(fileName);
        string candidate = Path.Combine(destFolder, safeName);
        if (!File.Exists(candidate))
            return candidate;

        string stem = Path.GetFileNameWithoutExtension(safeName);
        string ext = Path.GetExtension(safeName);
        for (int i = 2; i < 10_000; i++)
        {
            candidate = Path.Combine(destFolder, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate))
                return candidate;
        }
        return Path.Combine(destFolder, $"{stem}_{Guid.NewGuid():N}{ext}");
    }
}
