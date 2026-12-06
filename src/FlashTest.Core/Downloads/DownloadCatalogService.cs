using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FlashTest.Core.Localization;

namespace FlashTest.Core.Downloads;

public enum DownloadCategory
{
    WindowsIso,
    OvgorskiyBuilds,
    UbuntuIso,
    FlashUtility,
    Errors
}

public sealed record DownloadCatalogItem(
    string Id,
    string Title,
    string Subtitle,
    DownloadCategory Category,
    bool IsDirectDownload,
    string FallbackUrl,
    string DefaultFileName,
    bool IsIsoImage,
    bool IsForumMirrorLookup = false);

public sealed record OvgorskiyBuildEntry(
    string Title,
    string ForumTopicUrl);

public sealed record CloudMirrorLink(
    string Provider,
    string Url);

/// <summary>
/// Provides official OS ISO and USB boot tool entries, resolves latest Ubuntu/Rufus/Ventoy URLs,
/// and parses OVGorskiy Windows builds and their Yandex.Disk / Mail.ru Cloud mirror links.
/// </summary>
public sealed partial class DownloadCatalogService
{
    private static readonly HttpClient Http = CreateClient();

    static DownloadCatalogService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static IReadOnlyList<DownloadCatalogItem> GetCatalog() =>
    [
        // Official Microsoft Direct Downloaders & Pages + @WinISO_bot
        new("mct-win11",
            CoreLocalization.T(
                "Windows 11 — официальный загрузчик Microsoft (Media Creation Tool)",
                "Windows 11 — Official Microsoft Media Creation Tool"),
            CoreLocalization.T(
                "Прямое скачивание официального загрузчика .exe Microsoft: сам скачает ISO Windows 11 или запишет флешку",
                "Direct download of Microsoft's official .exe tool to download a Windows 11 ISO or create bootable media"),
            DownloadCategory.WindowsIso, IsDirectDownload: true,
            "https://go.microsoft.com/fwlink/?linkid=2156295", "MediaCreationTool_Win11.exe", IsIsoImage: false),

        new("win11-iso",
            CoreLocalization.T(
                "Windows 11 (страница ISO на сайте Microsoft)",
                "Windows 11 (Official Microsoft ISO Page)"),
            CoreLocalization.T(
                "Microsoft выдаёт одноразовую ссылку на 24 ч после выбора языка/редакции на странице",
                "Microsoft provides a 24-hour direct ISO link after selecting language and edition on the page"),
            DownloadCategory.WindowsIso, IsDirectDownload: false,
            "https://www.microsoft.com/software-download/windows11", "Win11.iso", IsIsoImage: true),

        new("winiso-bot",
            CoreLocalization.T(
                "WinLinker (@WinISO_bot в Telegram) — прямые ISO Windows 10 и 11",
                "WinLinker (@WinISO_bot on Telegram) — Direct Windows 10 & 11 ISOs"),
            CoreLocalization.T(
                "Бот в Telegram, генерирующий прямые ссылки с серверов Microsoft на актуальные оригинальные ISO Windows 10/11 (x64 и x86, Home / Pro и др.)",
                "Telegram bot generating direct links from Microsoft servers for original Windows 10/11 ISOs (x64/x86, Home / Pro, etc.)"),
            DownloadCategory.WindowsIso, IsDirectDownload: false,
            "https://t.me/WinISO_bot", "WinISO.iso", IsIsoImage: true),

        // OVGorskiy builds (fallback links + live parser from ovgorskiy.ru)
        new("ovg-home",
            CoreLocalization.T(
                "Сборки Windows 10/11 by OVGorskiy (главный сайт ovgorskiy.ru)",
                "Windows 10/11 Builds by OVGorskiy (ovgorskiy.ru)"),
            CoreLocalization.T(
                "Открыть официальный сайт автора с полным описанием сборок и контрольными суммами",
                "Open the author's official site with full build descriptions and checksums"),
            DownloadCategory.OvgorskiyBuilds, IsDirectDownload: false,
            "https://ovgorskiy.ru/", "ovgorskiy.html", IsIsoImage: false),

        new("ovg-forum",
            CoreLocalization.T(
                "Форум OVGorskiy (темы со ссылками на Яндекс.Диск и Облако Mail.ru)",
                "OVGorskiy Forum (Yandex Disk & Mail.ru Cloud Mirrors)"),
            CoreLocalization.T(
                "Все актуальные раздачи сборок Windows 10 / 11 на форуме",
                "All current Windows 10 / 11 custom build releases on the forum"),
            DownloadCategory.OvgorskiyBuilds, IsDirectDownload: false,
            "https://forum.ovgorskiy.ru/index.php", "ovgorskiy-forum.html", IsIsoImage: false),

        // Ubuntu 26.04 / 24.04 / 22.04 Desktop & Server
        new("ubuntu-2604-desktop", "Ubuntu 26.04 LTS Desktop (64-bit)",
            CoreLocalization.T(
                "Новейшая версия с рабочим столом — прямое скачивание с releases.ubuntu.com",
                "Latest LTS Desktop edition — direct download from releases.ubuntu.com"),
            DownloadCategory.UbuntuIso, IsDirectDownload: true,
            "https://releases.ubuntu.com/26.04/ubuntu-26.04.1-desktop-amd64.iso", "ubuntu-26.04.1-desktop-amd64.iso", IsIsoImage: true),

        new("ubuntu-2604-server", "Ubuntu 26.04 LTS Server (64-bit)",
            CoreLocalization.T(
                "Серверная версия 26.04 без графической оболочки — прямой ISO",
                "Ubuntu 26.04 Server edition without GUI — direct ISO download"),
            DownloadCategory.UbuntuIso, IsDirectDownload: true,
            "https://releases.ubuntu.com/26.04/ubuntu-26.04.1-live-server-amd64.iso", "ubuntu-26.04.1-live-server-amd64.iso", IsIsoImage: true),

        new("ubuntu-2404-desktop", "Ubuntu 24.04 LTS Desktop (64-bit)",
            CoreLocalization.T(
                "Проверенная стабильная версия с рабочим столом — прямой ISO",
                "Proven LTS Desktop edition — direct ISO download"),
            DownloadCategory.UbuntuIso, IsDirectDownload: true,
            "https://releases.ubuntu.com/24.04/ubuntu-24.04.5.1-desktop-amd64.iso", "ubuntu-24.04.5.1-desktop-amd64.iso", IsIsoImage: true),

        new("ubuntu-2404-server", "Ubuntu 24.04 LTS Server (64-bit)",
            CoreLocalization.T(
                "Серверная версия 24.04 LTS — прямой ISO",
                "Ubuntu 24.04 LTS Server edition — direct ISO download"),
            DownloadCategory.UbuntuIso, IsDirectDownload: true,
            "https://releases.ubuntu.com/24.04/ubuntu-24.04.5-live-server-amd64.iso", "ubuntu-24.04.5-live-server-amd64.iso", IsIsoImage: true),

        new("ubuntu-2204-desktop", "Ubuntu 22.04 LTS Desktop (64-bit)",
            CoreLocalization.T(
                "Классическая LTS-версия для старых и новых ПК — прямой ISO",
                "Classic LTS edition for older and modern PCs — direct ISO download"),
            DownloadCategory.UbuntuIso, IsDirectDownload: true,
            "https://releases.ubuntu.com/22.04/ubuntu-22.04.5-desktop-amd64.iso", "ubuntu-22.04.5-desktop-amd64.iso", IsIsoImage: true),

        new("ubuntu-2204-server", "Ubuntu 22.04 LTS Server (64-bit)",
            CoreLocalization.T(
                "Серверная версия 22.04 LTS — прямой ISO",
                "Ubuntu 22.04 LTS Server edition — direct ISO download"),
            DownloadCategory.UbuntuIso, IsDirectDownload: true,
            "https://releases.ubuntu.com/22.04/ubuntu-22.04.5-live-server-amd64.iso", "ubuntu-22.04.5-live-server-amd64.iso", IsIsoImage: true),

        // Official USB Tools
        new("rufus",
            CoreLocalization.T("Rufus (последняя версия для Windows)", "Rufus (Latest Windows Release)"),
            CoreLocalization.T(
                "Популярная утилита для записи загрузочных флешек (официальный GitHub)",
                "Popular utility for creating bootable USB drives (official GitHub)"),
            DownloadCategory.FlashUtility, IsDirectDownload: true,
            "https://github.com/pbatard/rufus/releases/download/v4.16/rufus-4.16.exe", "rufus-latest.exe", IsIsoImage: false),

        new("ventoy",
            CoreLocalization.T("Ventoy (мультизагрузочная флешка, ZIP)", "Ventoy (Multiboot USB Tool, ZIP)"),
            CoreLocalization.T(
                "Позволяет просто копировать несколько ISO на одну флешку (официальный GitHub)",
                "Boot multiple ISO images directly from one USB drive (official GitHub)"),
            DownloadCategory.FlashUtility, IsDirectDownload: true,
            "https://github.com/ventoy/Ventoy/releases/download/v1.1.18/ventoy-1.1.18-windows.zip", "ventoy-windows.zip", IsIsoImage: false),

        // Errors & Troubleshooting Guides
        new("err-mct-0xc1900500",
            CoreLocalization.T(
                "Ошибка 0xC1900500 - 0x20000 в Media Creation Tool (решение на remontka.pro)",
                "Error 0xC1900500 - 0x20000 in Media Creation Tool (Guide on remontka.pro)"),
            CoreLocalization.T(
                "Подробная инструкция, почему Media Creation Tool выдаёт ошибку при создании загрузочной флешки или загрузке образа и как это исправить",
                "Step-by-step guide explaining why Media Creation Tool fails with 0xC1900500 - 0x20000 and how to fix it"),
            DownloadCategory.Errors, IsDirectDownload: false,
            "https://remontka.pro/0xc1900500-0x20000-media-creation-tool/", "guide.html", IsIsoImage: false)
    ];

    public static async Task<IReadOnlyList<OvgorskiyBuildEntry>> FetchOvgorskiyBuildsAsync(CancellationToken cancellationToken = default)
    {
        byte[] bytes = await Http.GetByteArrayAsync("https://ovgorskiy.ru/", cancellationToken);
        string html = Encoding.GetEncoding(1251).GetString(bytes);
        return ParseOvgorskiyHomepage(html);
    }

    public static async Task<IReadOnlyList<CloudMirrorLink>> FetchOvgorskiyMirrorsAsync(string forumTopicUrl, CancellationToken cancellationToken = default)
    {
        byte[] bytes = await Http.GetByteArrayAsync(forumTopicUrl, cancellationToken);
        string html = Encoding.UTF8.GetString(bytes);
        return ExtractCloudMirrors(html);
    }

    public static IReadOnlyList<OvgorskiyBuildEntry> ParseOvgorskiyHomepage(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return [];

        string clean = Regex.Replace(html, "<!--.*?-->", string.Empty, RegexOptions.Singleline);
        var headings = Regex.Matches(clean, @"<h[1-4][^>]*>(.*?)</h[1-4]>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        var topicLinks = Regex.Matches(clean, @"(?:https?:)?//forum\.ovgorskiy\.ru/viewtopic\.php\?f=(?:34|35)&(?:amp;)?t=\d+", RegexOptions.IgnoreCase);

        var results = new List<OvgorskiyBuildEntry>();
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match link in topicLinks)
        {
            string url = link.Value.Replace("&amp;", "&");
            if (url.StartsWith("//", StringComparison.Ordinal))
            {
                url = "https:" + url;
            }

            if (!seenUrls.Add(url)) continue;

            // Find the closest preceding heading mentioning Windows
            string? title = null;
            for (int i = headings.Count - 1; i >= 0; i--)
            {
                if (headings[i].Index < link.Index)
                {
                    string rawText = Regex.Replace(headings[i].Groups[1].Value, "<[^>]+>", " ");
                    string decoded = WebUtility.HtmlDecode(rawText)
                        .Replace("®", "")
                        .Replace("\u00A0", " ");
                    decoded = Regex.Replace(decoded, @"\s+", " ").Trim();
                    if (decoded.Contains("Windows", StringComparison.OrdinalIgnoreCase))
                    {
                        title = decoded;
                        break;
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(title))
            {
                results.Add(new OvgorskiyBuildEntry(title, url));
            }
        }

        return results;
    }

    public static IReadOnlyList<CloudMirrorLink> ExtractCloudMirrors(string forumHtml)
    {
        if (string.IsNullOrWhiteSpace(forumHtml)) return [];

        var matches = Regex.Matches(forumHtml, @"https?://(?:disk\.yandex\.[a-z]+|yadi\.sk|cloud\.mail\.ru|drive\.google\.com)/[^""'<\s]+", RegexOptions.IgnoreCase);
        var results = new List<CloudMirrorLink>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in matches)
        {
            string url = WebUtility.HtmlDecode(m.Value).TrimEnd('.', ',', ')', ']');
            if (!seen.Add(url)) continue;

            string provider = url switch
            {
                var u when u.Contains("yandex", StringComparison.OrdinalIgnoreCase) || u.Contains("yadi.sk", StringComparison.OrdinalIgnoreCase) => "Яндекс.Диск",
                var u when u.Contains("cloud.mail.ru", StringComparison.OrdinalIgnoreCase) => "Облако Mail.ru",
                var u when u.Contains("drive.google.com", StringComparison.OrdinalIgnoreCase) => "Google Drive",
                _ => "Зеркало"
            };

            results.Add(new CloudMirrorLink(provider, url));
        }

        return results;
    }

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
            // Fall back cleanly to verified fallback URL if API / directory listing is unreachable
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
