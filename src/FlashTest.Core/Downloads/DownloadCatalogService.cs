using System.Text.Json;
using System.Text.RegularExpressions;

namespace FlashTest.Core.Downloads;

public enum DownloadCategory
{
    WindowsIso,
    UbuntuIso,
    FlashUtility
}

public sealed record DownloadCatalogItem(
    string Id,
    string Title,
    string Subtitle,
    DownloadCategory Category,
    bool IsDirectDownload,
    string FallbackUrl,
    string DefaultFileName,
    bool IsIsoImage);

/// <summary>
/// Provides official OS ISO and USB boot tool entries, resolving latest direct URLs
/// for Ubuntu releases, Rufus, and Ventoy when online.
/// </summary>
public sealed partial class DownloadCatalogService
{
    private static readonly HttpClient Http = CreateClient();

    public static IReadOnlyList<DownloadCatalogItem> GetCatalog() =>
    [
        // Windows ISOs & Evaluation Center
        new("win11-iso", "Windows 11 (официальный ISO)",
            "Официальный сайт Microsoft (выберите язык на странице — скачается ISO)",
            DownloadCategory.WindowsIso, IsDirectDownload: false,
            "https://www.microsoft.com/software-download/windows11", "Win11.iso", IsIsoImage: true),

        new("win10-iso", "Windows 10 (официальный ISO / MCT)",
            "Официальная страница загрузки Microsoft Windows 10",
            DownloadCategory.WindowsIso, IsDirectDownload: false,
            "https://www.microsoft.com/software-download/windows10", "Win10.iso", IsIsoImage: true),

        new("win-server-iso", "Windows Server 2025 / 2022 (официальный ISO)",
            "Центр ознакомительных версий Microsoft (официальные серверные ISO)",
            DownloadCategory.WindowsIso, IsDirectDownload: false,
            "https://www.microsoft.com/evalcenter/", "WinServer.iso", IsIsoImage: true),

        // Ubuntu 26.04 / 24.04 / 22.04 Desktop & Server
        new("ubuntu-2604-desktop", "Ubuntu 26.04 LTS Desktop (64-bit)",
            "Новейшая версия с рабочим столом — прямое скачивание с releases.ubuntu.com",
            DownloadCategory.UbuntuIso, IsDirectDownload: true,
            "https://releases.ubuntu.com/26.04/ubuntu-26.04.1-desktop-amd64.iso", "ubuntu-26.04.1-desktop-amd64.iso", IsIsoImage: true),

        new("ubuntu-2604-server", "Ubuntu 26.04 LTS Server (64-bit)",
            "Серверная версия 26.04 без графической оболочки — прямой ISO",
            DownloadCategory.UbuntuIso, IsDirectDownload: true,
            "https://releases.ubuntu.com/26.04/ubuntu-26.04.1-live-server-amd64.iso", "ubuntu-26.04.1-live-server-amd64.iso", IsIsoImage: true),

        new("ubuntu-2404-desktop", "Ubuntu 24.04 LTS Desktop (64-bit)",
            "Проверенная стабильная версия с рабочим столом — прямой ISO",
            DownloadCategory.UbuntuIso, IsDirectDownload: true,
            "https://releases.ubuntu.com/24.04/ubuntu-24.04.5.1-desktop-amd64.iso", "ubuntu-24.04.5.1-desktop-amd64.iso", IsIsoImage: true),

        new("ubuntu-2404-server", "Ubuntu 24.04 LTS Server (64-bit)",
            "Серверная версия 24.04 LTS — прямой ISO",
            DownloadCategory.UbuntuIso, IsDirectDownload: true,
            "https://releases.ubuntu.com/24.04/ubuntu-24.04.5-live-server-amd64.iso", "ubuntu-24.04.5-live-server-amd64.iso", IsIsoImage: true),

        new("ubuntu-2204-desktop", "Ubuntu 22.04 LTS Desktop (64-bit)",
            "Классическая LTS-версия для старых и новых ПК — прямой ISO",
            DownloadCategory.UbuntuIso, IsDirectDownload: true,
            "https://releases.ubuntu.com/22.04/ubuntu-22.04.5-desktop-amd64.iso", "ubuntu-22.04.5-desktop-amd64.iso", IsIsoImage: true),

        new("ubuntu-2204-server", "Ubuntu 22.04 LTS Server (64-bit)",
            "Серверная версия 22.04 LTS — прямой ISO",
            DownloadCategory.UbuntuIso, IsDirectDownload: true,
            "https://releases.ubuntu.com/22.04/ubuntu-22.04.5-live-server-amd64.iso", "ubuntu-22.04.5-live-server-amd64.iso", IsIsoImage: true),

        // Official USB Tools
        new("rufus", "Rufus (последняя версия для Windows)",
            "Популярная утилита для записи загрузочных флешек (официальный GitHub)",
            DownloadCategory.FlashUtility, IsDirectDownload: true,
            "https://github.com/pbatard/rufus/releases/download/v4.16/rufus-4.16.exe", "rufus-latest.exe", IsIsoImage: false),

        new("ventoy", "Ventoy (мультизагрузочная флешка, ZIP)",
            "Позволяет просто копировать несколько ISO на одну флешку (официальный GitHub)",
            DownloadCategory.FlashUtility, IsDirectDownload: true,
            "https://github.com/ventoy/Ventoy/releases/download/v1.1.18/ventoy-1.1.18-windows.zip", "ventoy-windows.zip", IsIsoImage: false),

        new("mct-win11", "Media Creation Tool (Windows 11)",
            "Официальная утилита Microsoft для создания флешки или скачивания ISO Windows 11",
            DownloadCategory.FlashUtility, IsDirectDownload: true,
            "https://go.microsoft.com/fwlink/?linkid=2156295", "MediaCreationTool_Win11.exe", IsIsoImage: false),

        new("mct-win10", "Media Creation Tool (Windows 10)",
            "Официальная утилита Microsoft для создания флешки или скачивания ISO Windows 10",
            DownloadCategory.FlashUtility, IsDirectDownload: true,
            "https://go.microsoft.com/fwlink/?LinkId=2265055", "MediaCreationTool_Win10.exe", IsIsoImage: false)
    ];

    public static async Task<(string Url, string FileName)> ResolveLatestDirectUrlAsync(
        DownloadCatalogItem item,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        try
        {
            if (item.Id.StartsWith("ubuntu-", StringComparison.Ordinal))
            {
                string series = item.Id.Contains("2604") ? "26.04" : item.Id.Contains("2404") ? "24.04" : "22.04";
                bool isServer = item.Id.EndsWith("-server", StringComparison.Ordinal);
                string html = await Http.GetStringAsync($"https://releases.ubuntu.com/{series}/", cancellationToken);
                string? name = ExtractLatestUbuntuIsoName(html, series, isServer);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    return ($"https://releases.ubuntu.com/{series}/{name}", name);
                }
            }
            else if (item.Id == "rufus")
            {
                using var doc = JsonDocument.Parse(await Http.GetStringAsync("https://api.github.com/repos/pbatard/rufus/releases/latest", cancellationToken));
                foreach (var asset in doc.RootElement.GetProperty("assets").EnumerateArray())
                {
                    string name = asset.GetProperty("name").GetString() ?? "";
                    if (Regex.IsMatch(name, @"^rufus-[0-9\.]+\.exe$"))
                    {
                        return (asset.GetProperty("browser_download_url").GetString() ?? item.FallbackUrl, name);
                    }
                }
            }
            else if (item.Id == "ventoy")
            {
                using var doc = JsonDocument.Parse(await Http.GetStringAsync("https://api.github.com/repos/ventoy/Ventoy/releases/latest", cancellationToken));
                foreach (var asset in doc.RootElement.GetProperty("assets").EnumerateArray())
                {
                    string name = asset.GetProperty("name").GetString() ?? "";
                    if (name.EndsWith("windows.zip", StringComparison.OrdinalIgnoreCase))
                    {
                        return (asset.GetProperty("browser_download_url").GetString() ?? item.FallbackUrl, name);
                    }
                }
            }
        }
        catch
        {
            // Fall back cleanly to verified fallback URL if GitHub API / directory listing is unreachable
        }

        return (item.FallbackUrl, item.DefaultFileName);
    }

    public static async Task DownloadFileAsync(
        string url,
        string destinationPath,
        IProgress<(long BytesReceived, long? TotalBytes)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);

        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        long? totalBytes = response.Content.Headers.ContentLength;
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var file = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);

        byte[] buffer = new byte[65536];
        long totalRead = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            totalRead += read;
            progress?.Report((totalRead, totalBytes));
        }
    }

    public static string? ExtractLatestUbuntuIsoName(string html, string series, bool isServer)
    {
        string suffix = isServer ? "live-server-amd64.iso" : "desktop-amd64.iso";
        string pattern = $@"ubuntu-({Regex.Escape(series)}(?:\.\d+)*)-{Regex.Escape(suffix)}";
        var matches = Regex.Matches(html, pattern);
        if (matches.Count == 0) return null;

        return matches
            .Select(m => new
            {
                FileName = m.Value,
                Parts = m.Groups[1].Value.Split('.').Select(p => int.TryParse(p, out int n) ? n : 0).ToArray()
            })
            .OrderByDescending(x => x.Parts.ElementAtOrDefault(0))
            .ThenByDescending(x => x.Parts.ElementAtOrDefault(1))
            .ThenByDescending(x => x.Parts.ElementAtOrDefault(2))
            .ThenByDescending(x => x.Parts.ElementAtOrDefault(3))
            .Select(x => x.FileName)
            .FirstOrDefault();
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromHours(4) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FlashTest/1.0 (+https://github.com/Cr0ssbow/USB-flash-drive-tester)");
        return client;
    }
}
