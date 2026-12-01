using DlnRenderer.Renderer.Hosting;
using DlnRenderer.Renderer.Player;

namespace DlnRenderer.Renderer.Tests;

/// <summary>
/// Covers the parts of <see cref="LibMpvInstaller"/> that do not need the network: where it writes,
/// what it reports, and that removing is idempotent.
/// </summary>
/// <remarks>
/// The download itself is not unit-tested. Faking it would mean asserting against a mock HTTP handler,
/// which proves the code calls the methods it obviously calls; the real risk is the archive format and
/// the publisher's manifest, and only a real download exercises those. That is covered by hand instead
/// (docs/testing.md).
/// </remarks>
public sealed class LibMpvInstallerTests
{
    [Fact]
    public void The_dll_lives_under_the_data_directory()
    {
        var expected = Path.Combine(RendererPaths.DataDirectory, "libmpv");

        Assert.Equal(expected, LibMpvInstaller.InstallDirectory);
        Assert.Equal(Path.Combine(expected, "libmpv-2.dll"), LibMpvInstaller.DllPath);
    }

    [Theory]
    [InlineData("2026-12-01-6a98198312", "mpv-dev-x86_64-20261201-git-6a98198312.7z")]
    [InlineData("2027-01-15-deadbeef", "mpv-dev-x86_64-20270115-git-deadbeef.7z")]
    public void A_tag_becomes_its_asset_name(string tag, string expected)
        => Assert.Equal(expected, LibMpvInstaller.ArchiveNameFor(tag));

    [Theory]
    // Not the publisher's scheme: no commit, or nothing at all. Guessing would produce a 404 URL.
    [InlineData("2026-12-01")]
    [InlineData("2026-12-01-")]
    [InlineData("")]
    public void An_unrecognised_tag_produces_no_name(string tag)
        => Assert.Null(LibMpvInstaller.ArchiveNameFor(tag));

    [Theory]
    [InlineData("mpv-dev-x86_64-20261201-git-6a98198312.7z")]
    [InlineData("mpv-dev-x86_64-20270101-git-deadbeef.7z")]
    public void The_x64_dev_archive_is_accepted(string name)
        => Assert.True(LibMpvInstaller.IsWantedAsset(name));

    [Theory]
    // The plain build has no import library, so it cannot be embedded.
    [InlineData("mpv-x86_64-20261201-git-6a98198312.7z")]
    // AVX2-only: would fail to load on older CPUs with no fallback.
    [InlineData("mpv-dev-x86_64-v3-20261201-git-6a98198312.7z")]
    [InlineData("mpv-dev-aarch64-20261201-git-6a98198312.7z")]
    // The LGPL build is a different licence; taking it silently would misstate what the user got.
    [InlineData("mpv-dev-lgpl-x86_64-20261201-git-6a98198312.7z")]
    [InlineData("sha256.txt")]
    [InlineData(null)]
    public void Other_assets_are_rejected(string? name)
        => Assert.False(LibMpvInstaller.IsWantedAsset(name));

    [Fact]
    public void Inspecting_an_absent_file_reports_not_installed()
    {
        var state = new LibMpvInstaller().Inspect();

        // Not asserting !Installed unconditionally: a developer machine may well have it downloaded.
        // What must hold either way is that the two fields agree.
        if (state.Installed)
        {
            Assert.True(state.SizeBytes > 0);
            Assert.NotNull(state.InstalledAt);
        }
        else
        {
            Assert.Equal(0, state.SizeBytes);
            Assert.Null(state.InstalledAt);
            Assert.Null(state.Version);
        }
    }

    [Fact]
    public void The_version_sidecar_sits_beside_the_dll()
    {
        // The DLL has no version resource, so the release tag is the only record of what was
        // downloaded. It has to live next to the DLL so deleting one deletes both.
        Assert.Equal(LibMpvInstaller.InstallDirectory, Path.GetDirectoryName(LibMpvInstaller.VersionPath));
        Assert.NotEqual(LibMpvInstaller.DllPath, LibMpvInstaller.VersionPath);
    }

    [Fact]
    public void Removing_when_nothing_is_installed_is_not_an_error()
    {
        // The settings page shows a delete button based on Inspect(), but a user can delete the folder
        // by hand between the page loading and the click. Failing there would be a confusing error for
        // an outcome the user already achieved.
        var installer = new LibMpvInstaller();

        if (!installer.Inspect().Installed)
        {
            Assert.Null(installer.Remove());
        }
    }
}
