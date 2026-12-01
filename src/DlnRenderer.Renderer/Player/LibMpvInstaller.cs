using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using DlnRenderer.Renderer.Hosting;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;

namespace DlnRenderer.Renderer.Player;

/// <summary>
/// Downloads a libmpv build into the data directory and keeps it there.
/// </summary>
/// <remarks>
/// Nothing in this version loads the DLL. It is here so a user who wants libmpv later does not have to
/// hunt down a build themselves, and so the download is verified rather than trusted: the archive hash
/// comes from the publisher's own <c>sha256.txt</c>, not from a constant baked into this file that
/// nobody can re-check.
/// <para>
/// The archive is a 7z, which .NET cannot open on its own, hence SharpCompress. It is MIT-licensed and
/// managed-only, so it adds no native component to the package - the same constraint that made the
/// 0.6.0 player swap worth doing.
/// </para>
/// </remarks>
public sealed class LibMpvInstaller
{
    /// <summary>Where the DLL ends up. Created on demand.</summary>
    public static string InstallDirectory => Path.Combine(RendererPaths.DataDirectory, "libmpv");

    public static string DllPath => Path.Combine(InstallDirectory, "libmpv-2.dll");

    /// <summary>
    /// Records which release the DLL came from.
    /// </summary>
    /// <remarks>
    /// A sidecar file because the DLL carries no version resource - mpv's Windows builds ship without
    /// one, so reading FileVersionInfo returns empty strings. Without this the settings page could
    /// only say "installed", never which build.
    /// </remarks>
    public static string VersionPath => Path.Combine(InstallDirectory, "version.txt");

    /// <summary>
    /// The publisher's  URL. GitHub answers it with a 302 to the newest tag.
    /// </summary>
    /// <remarks>
    /// Deliberately not the REST API: anonymous API calls are capped at 60 per hour per IP address,
    /// and that quota is shared by everyone behind the same NAT. A user who hit it would be told the
    /// version could not be checked, for a reason that has nothing to do with them. The redirect
    /// carries no such limit.
    /// </remarks>
    private const string LatestReleaseUrl = "https://github.com/zhongfly/mpv-winbuild/releases/latest";

    /// <summary>
    /// The asset to take from a release: the x64 dev build.
    /// </summary>
    /// <remarks>
    /// Not the plain <c>mpv-x86_64</c> one: that archive carries the executable and a libmpv built
    /// without the import library, while <c>mpv-dev</c> is the distribution meant for embedding. Not
    /// <c>-v3</c> either - that build requires AVX2 and would fail to load on older CPUs with no
    /// fallback.
    /// </remarks>
    private const string AssetPattern = "mpv-dev-x86_64-";

    private const string AssetSuffix = ".7z";

    /// <summary>
    /// Whether a release asset is the one to download. Split out so the rule can be tested without a
    /// network call: picking the wrong asset here fails as a 404 or, worse, as a DLL that loads and
    /// then misbehaves.
    /// </summary>
    internal static bool IsWantedAsset(string? assetName)
    {
        if (assetName is null
            || !assetName.StartsWith(AssetPattern, StringComparison.Ordinal)
            || !assetName.EndsWith(AssetSuffix, StringComparison.Ordinal))
        {
            return false;
        }

        // The prefix alone is not enough: `mpv-dev-x86_64-v3-...` starts with it too. A build
        // stamp always begins with a digit, so requiring one right after the prefix excludes the
        // variants that must not be picked.
        var stamp = assetName[AssetPattern.Length..];
        return stamp.Length > 0 && char.IsAsciiDigit(stamp[0]);
    }

    private readonly HttpClient _http;

    public LibMpvInstaller(HttpClient? http = null)
        => _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };

    /// <summary>Whether a DLL is present, and its size if so.</summary>
    public LibMpvInstallState Inspect()
    {
        var file = new FileInfo(DllPath);
        if (!file.Exists)
        {
            return new LibMpvInstallState(false, 0, null, null);
        }

        string? version = null;
        try
        {
            if (File.Exists(VersionPath))
            {
                version = File.ReadAllText(VersionPath).Trim();
            }
        }
        catch (IOException)
        {
            // A missing or unreadable sidecar only costs the version line, not the install.
        }

        return new LibMpvInstallState(true, file.Length, file.LastWriteTime, string.IsNullOrEmpty(version) ? null : version);
    }

    /// <summary>
    /// Finds the newest release and builds the URL of its x64 dev archive.
    /// </summary>
    /// <returns>The asset name, its URL and the SHA-256 the publisher listed for it.</returns>
    /// <remarks>
    /// Resolved at download time rather than pinned in code, so the user gets the current build
    /// instead of whatever was newest when this file was written. Verification does not weaken: the
    /// hash still comes from the publisher's own manifest in the same release, so a swapped or
    /// truncated download is still caught.
    /// </remarks>
    private async Task<(string Tag, string Name, string Url, string Sha256)?> ResolveLatestAsync(
        CancellationToken cancellationToken)
    {
        var tag = await ResolveLatestTagAsync(cancellationToken).ConfigureAwait(false);
        if (tag is null)
        {
            return null;
        }

        var name = ArchiveNameFor(tag);
        if (name is null)
        {
            return null;
        }

        var releaseBase = $"https://github.com/zhongfly/mpv-winbuild/releases/download/{tag}";
        var url = $"{releaseBase}/{name}";

        // The manifest lives in the same release, so it always describes this exact build.
        var sha256 = await FetchExpectedHashAsync(
            $"{releaseBase}/sha256.txt", name, cancellationToken).ConfigureAwait(false);

        return sha256 is null ? null : (tag, name, url, sha256);
    }

    /// <summary>
    /// Reads the tag that <c>/releases/latest</c> redirects to.
    /// </summary>
    private async Task<string?> ResolveLatestTagAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUrl);
        request.Headers.UserAgent.ParseAdd("DlnRenderer");

        // The redirect itself is the answer, so it must not be followed: following it downloads the
        // whole release page, and the tag is already in the Location header.
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);

        var location = response.Headers.Location?.ToString();
        if (location is null)
        {
            return null;
        }

        const string marker = "/releases/tag/";
        var index = location.LastIndexOf(marker, StringComparison.Ordinal);

        return index < 0 ? null : location[(index + marker.Length)..];
    }

    /// <summary>
    /// Turns a release tag into its asset name.
    /// </summary>
    /// <remarks>
    /// The publisher spells the same build two ways: the tag is <c>2026-12-01-6a98198312</c> while the
    /// asset is <c>mpv-dev-x86_64-20261201-git-6a98198312.7z</c> - date without dashes, plus a
    /// <c>-git-</c> before the commit. Getting this wrong is a 404, so it is derived and tested rather
    /// than hardcoded per release.
    /// </remarks>
    internal static string? ArchiveNameFor(string tag)
    {
        // Expect exactly <yyyy>-<mm>-<dd>-<commit>. Anything else is a tag scheme this code does not
        // know, and guessing would turn it into a URL that 404s.
        var parts = tag.Split('-');
        if (parts.Length != 4 || parts[0].Length != 4 || parts[1].Length != 2 || parts[2].Length != 2)
        {
            return null;
        }

        if (!parts.All(p => p.Length > 0 && p.All(char.IsAsciiLetterOrDigit)))
        {
            return null;
        }

        return $"mpv-dev-x86_64-{parts[0]}{parts[1]}{parts[2]}-git-{parts[3]}.7z";
    }

    /// <summary>
    /// Downloads, verifies and extracts the DLL.
    /// </summary>
    /// <param name="progress">Receives a 0-1 fraction and a short status line.</param>
    /// <returns>Null on success, or a message describing what went wrong.</returns>
    public async Task<string?> InstallAsync(
        IProgress<LibMpvProgress>? progress,
        CancellationToken cancellationToken)
    {
        try
        {
            progress?.Report(new LibMpvProgress(0, "正在查询最新版本…"));
            var release = await ResolveLatestAsync(cancellationToken).ConfigureAwait(false);
            if (release is not { } resolved)
            {
                return "无法查询最新版本（GitHub 可能不可达或被限流），已取消下载。";
            }

            var archive = Path.Combine(Path.GetTempPath(), $"libmpv-{Guid.NewGuid():N}.7z");
            try
            {
                progress?.Report(new LibMpvProgress(0.05, $"正在下载 {resolved.Name}…"));
                await DownloadAsync(resolved.Url, archive, progress, cancellationToken).ConfigureAwait(false);

                progress?.Report(new LibMpvProgress(0.75, "正在校验…"));
                var actual = await HashFileAsync(archive, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(actual, resolved.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return $"下载的文件校验失败（期望 {resolved.Sha256[..12]}…，实际 {actual[..12]}…）。已丢弃。";
                }

                progress?.Report(new LibMpvProgress(0.85, "正在解压…"));
                return await ExtractAsync(archive, resolved.Tag, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                TryDelete(archive);
            }
        }
        catch (OperationCanceledException)
        {
            return "下载已取消。";
        }
        catch (Exception ex)
        {
            return $"下载失败：{ex.Message}";
        }
    }

    /// <summary>Removes the installed DLL and its directory.</summary>
    public string? Remove()
    {
        try
        {
            if (Directory.Exists(InstallDirectory))
            {
                Directory.Delete(InstallDirectory, recursive: true);
            }

            return null;
        }
        catch (Exception ex)
        {
            return $"无法删除：{ex.Message}";
        }
    }

    /// <summary>
    /// Reads the publisher's <c>sha256.txt</c> and picks out one archive's line.
    /// </summary>
    /// <remarks>
    /// Fetched rather than hardcoded so the check stays meaningful: a constant in this file only proves
    /// the file matches what was committed here, not that it matches what the publisher shipped.
    /// </remarks>
    private async Task<string?> FetchExpectedHashAsync(
        string manifestUrl,
        string assetName,
        CancellationToken cancellationToken)
    {
        var text = await _http.GetStringAsync(manifestUrl, cancellationToken).ConfigureAwait(false);

        foreach (var line in text.Split('\n'))
        {
            var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[^1].EndsWith(assetName, StringComparison.OrdinalIgnoreCase))
            {
                return parts[0];
            }
        }

        return null;
    }

    private async Task DownloadAsync(
        string url,
        string destination,
        IProgress<LibMpvProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await _http
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? 0;

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var target = File.Create(destination);

        var buffer = new byte[81920];
        long received = 0;
        int read;

        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            received += read;

            if (total > 0)
            {
                // Downloading is the bulk of the wait, so it owns 5%-75% of the bar.
                var fraction = 0.05 + (0.70 * received / total);
                progress?.Report(new LibMpvProgress(
                    fraction,
                    $"正在下载… {received / 1048576} / {total / 1048576} MB"));
            }
        }
    }

    /// <summary>
    /// Pulls <c>libmpv-2.dll</c> out of the archive, writing to a temporary file first so a failed
    /// extraction cannot leave a half-written DLL that <see cref="Inspect"/> would report as installed.
    /// </summary>
    private async Task<string?> ExtractAsync(string archivePath, string tag, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(InstallDirectory);

        var staging = Path.Combine(InstallDirectory, "libmpv-2.dll.download");

        try
        {
            // The mpv build uses a 64 MiB LZMA2 dictionary, one byte over SharpCompress's default
            // ceiling. Raising the limit is safe here and only here: the archive's SHA-256 has already
            // been checked against the publisher's own manifest, so this is not untrusted input. The
            // limit still caps what a decompression bomb could claim.
            DictionarySizeLimits.Lzma2 = 512L * 1024 * 1024;

            using var archive = SevenZipArchive.OpenArchive(new FileInfo(archivePath));

            var entry = archive.Entries.FirstOrDefault(e =>
                !e.IsDirectory
                && string.Equals(Path.GetFileName(e.Key), "libmpv-2.dll", StringComparison.OrdinalIgnoreCase));

            if (entry is null)
            {
                return "压缩包里没有 libmpv-2.dll。";
            }

            await using (var input = entry.OpenEntryStream())
            await using (var output = File.Create(staging))
            {
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            }

            File.Move(staging, DllPath, overwrite: true);

            // Written after the DLL lands, so a failed extraction never leaves a version claiming an
            // install that is not there.
            await File.WriteAllTextAsync(VersionPath, tag, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception ex)
        {
            return $"解压失败：{ex.Message}";
        }
        finally
        {
            TryDelete(staging);
        }
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // A leftover temp file is not worth failing the install over.
        }
    }
}

/// <summary>What is currently on disk.</summary>
public readonly record struct LibMpvInstallState(
    bool Installed,
    long SizeBytes,
    DateTime? InstalledAt,
    string? Version);

/// <summary>One progress tick: a 0-1 fraction and a line to show.</summary>
public readonly record struct LibMpvProgress(double Fraction, string Message);
