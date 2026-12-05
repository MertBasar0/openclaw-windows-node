using OpenClaw.Shared;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Updatum;

namespace OpenClawTray.Services;

internal sealed class UpdatumUpdateBackend : IUpdateBackend
{
    // Updatum reads a single page of 30 releases. 100 is GitHub's per-page maximum.
    private const int AlphaChannelReleasePageSize = 100;

    private readonly UpdatumManager _updater = new("openclaw", "openclaw-windows-node")
    {
        FetchOnlyLatestRelease = true,
        InstallUpdateSingleFileExecutableName = "OpenClaw.Tray.WinUI",
    };

    // Maps each candidate this backend handed out, by instance rather than record
    // equality, back to its GitHub release. Entries go away with the candidate.
    private readonly ConditionalWeakTable<UpdateReleaseCandidate, Octokit.Release> _releases = new();

    public Task<bool> CheckForUpdatesAsync()
    {
        var allowAlpha = UpdateCheckPipeline.IsAlphaChannelEnabled;
        _updater.FetchOnlyLatestRelease = !allowAlpha;
        _updater.AllowPreReleases = allowAlpha;
        if (allowAlpha)
            UpdatumManager.GitHubApiOptions.PageSize = AlphaChannelReleasePageSize;
        return _updater.CheckForUpdatesAsync();
    }

    public string? GetChangelog() => _updater.GetChangelog(true);

    public async Task<bool> DownloadAndInstallAsync(
        UpdateReleaseCandidate release,
        Action downloadCompleted)
    {
        if (!_releases.TryGetValue(release, out var approved))
            throw new ArgumentException("The release was not returned by this updater.", nameof(release));

        // Pass the release: Updatum would otherwise read its current selection,
        // which a check run after the prompt opened may have replaced.
        var downloadedAsset = await _updater.DownloadUpdateAsync(approved);
        downloadCompleted();
        if (downloadedAsset == null || !File.Exists(downloadedAsset.FilePath))
        {
            Logger.Error("Update download failed or file missing");
            return false;
        }

        Logger.Info("Installing update and restarting...");
        await _updater.InstallUpdateAsync(downloadedAsset);
        return true;
    }

    public UpdateReleaseCandidate? GetSelectedRelease() =>
        _updater.LatestRelease is { } release
            ? CreateCandidate(release)
            : null;

    public IEnumerable<UpdateReleaseCandidate> GetReleaseCandidates()
    {
        foreach (var release in _updater.Releases)
            yield return CreateCandidate(release);
    }

    private UpdateReleaseCandidate CreateCandidate(Octokit.Release release)
    {
        var candidate = new UpdateReleaseCandidate(
            release.TagName,
            release.Body,
            HasTrustedMetadata: true,
            release.Draft,
            release.Prerelease,
            release.PublishedAt is not null,
            () => _updater.GetCompatibleReleaseAsset(release) is not null,
            () => _updater.ForceTriggerUpdateFromRelease(release));
        _releases.AddOrUpdate(candidate, release);
        return candidate;
    }
}
