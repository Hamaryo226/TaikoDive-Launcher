using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using TaikoDiveLauncher.Models;

namespace TaikoDiveLauncher.Services;

public sealed partial class LauncherUpdateService
{
    private const string ExecutableName = "TaikoDive.Launcher.exe";
    private const long MaximumDownloadSize = 512L * 1024 * 1024;
    private const int MaximumReleaseNotesLength = 4000;
    private static readonly Uri DefaultManifestUri = new(
        $"https://{GameUpdateService.DownloadHost}/launcher/update-manifest.json");
    private static readonly Uri DefaultExecutableUri = new(
        $"https://{GameUpdateService.DownloadHost}/launcher/{ExecutableName}");

    private readonly HttpClient _httpClient;
    private readonly string _currentRevision;
    private readonly Uri _manifestUri;
    private readonly Uri _executableUri;
    private readonly string _publisherPublicKey;
    private readonly Func<string?> _processPathProvider;
    private readonly Func<bool> _isGameRunning;
    private readonly SemaphoreSlim _operationLock = new(1, 1);
    private readonly object _stateLock = new();
    private LauncherUpdateState _state;
    private string _statusMessage = "起動時にmainブランチの最新版を確認します。";
    private LauncherUpdateManifest? _availableUpdate;
    private LauncherUpdateManifest? _latestUpdate;
    private double? _progressPercentage;

    private readonly UpdateDeadline _deadline;

    public LauncherUpdateService()
        : this(
            CreateHttpClient(),
            LauncherBuildInfo.CurrentRevision,
            DefaultManifestUri,
            DefaultExecutableUri,
            () => Environment.ProcessPath,
            GameProcessService.IsRunning)
    {
    }

    internal LauncherUpdateService(
        HttpClient httpClient,
        string currentRevision,
        Uri manifestUri,
        Uri executableUri,
        Func<string?> processPathProvider,
        Func<bool>? isGameRunning = null,
        string? publisherPublicKey = null,
        UpdateDeadline? deadline = null)
    {
        _deadline = deadline ?? UpdateDeadline.Default;
        _httpClient = httpClient;
        _currentRevision = currentRevision;
        _manifestUri = manifestUri;
        _executableUri = executableUri;
        _publisherPublicKey = publisherPublicKey ?? typeof(LauncherUpdateService).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "LauncherUpdatePublicKey")?.Value ?? string.Empty;
        _processPathProvider = processPathProvider;
        _isGameRunning = isGameRunning ?? (() => false);
    }

    public event EventHandler? StateChanged;

    public LauncherUpdateState State
    {
        get
        {
            lock (_stateLock)
            {
                return _deadline.HasEnded ? LauncherUpdateState.Idle : _state;
            }
        }
    }

    public string StatusMessage
    {
        get
        {
            lock (_stateLock)
            {
                return _deadline.HasEnded ? UpdateDeadline.EndedMessage : _statusMessage;
            }
        }
    }

    public LauncherUpdateManifest? AvailableUpdate
    {
        get
        {
            lock (_stateLock)
            {
                return _deadline.HasEnded ? null : CopyManifest(_availableUpdate);
            }
        }
    }

    public LauncherUpdateManifest? LatestUpdate
    {
        get
        {
            lock (_stateLock)
            {
                return CopyManifest(_latestUpdate);
            }
        }
    }

    public double? ProgressPercentage
    {
        get
        {
            lock (_stateLock)
            {
                return _progressPercentage;
            }
        }
    }

    public string CurrentVersionText => LauncherBuildInfo.DisplayVersion;

    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        if (_deadline.HasEnded) return;
        using var limit = _deadline.Limit(cancellationToken);
        cancellationToken = limit?.Token ?? cancellationToken;
        if (!await _operationLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            SetState(LauncherUpdateState.Checking, "アップデートを確認しています…", null);
            using CancellationTokenSource manifestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            manifestTimeout.CancelAfter(_httpClient.Timeout);
            using HttpRequestMessage request = new(HttpMethod.Get, AddCacheBuster(_manifestUri));
            request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
            using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, manifestTimeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            byte[] manifestBytes = await ReadBoundedAsync(response, 64 * 1024, manifestTimeout.Token).ConfigureAwait(false);
            UriBuilder signatureUri = new(_manifestUri) { Path = _manifestUri.AbsolutePath + ".sig" };
            using CancellationTokenSource signatureTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            signatureTimeout.CancelAfter(_httpClient.Timeout);
            using HttpRequestMessage signatureRequest = new(HttpMethod.Get, AddCacheBuster(signatureUri.Uri));
            signatureRequest.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
            using HttpResponseMessage signatureResponse = await _httpClient.SendAsync(
                signatureRequest, HttpCompletionOption.ResponseHeadersRead, signatureTimeout.Token).ConfigureAwait(false);
            signatureResponse.EnsureSuccessStatusCode();
            byte[] signature = await ReadBoundedAsync(signatureResponse, 1024, signatureTimeout.Token).ConfigureAwait(false);
            VerifyManifestSignature(manifestBytes, signature, _publisherPublicKey);
            LauncherUpdateManifest? manifest = JsonSerializer.Deserialize(
                manifestBytes, LauncherJsonContext.Default.LauncherUpdateManifest);
            ValidateManifest(manifest);
            SetLatestUpdate(manifest!);

            if (string.Equals(manifest!.Revision, _currentRevision, StringComparison.OrdinalIgnoreCase))
            {
                SetState(LauncherUpdateState.UpToDate, "最新版です。", null);
                return;
            }

            SetState(
                LauncherUpdateState.Available,
                $"mainの更新があります（{ShortRevision(manifest.Revision)}）。",
                manifest);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetState(LauncherUpdateState.Idle, "アップデート確認を中止しました。", null);
        }
        catch (Exception ex)
        {
            SetState(LauncherUpdateState.Failed, $"アップデートを確認できませんでした: {ex.Message}", null);
        }
        finally
        {
            _operationLock.Release();
        }
    }

    public async Task<OperationResult> DownloadAndStartInstallerAsync(CancellationToken cancellationToken = default)
    {
        if (_deadline.HasEnded) return OperationResult.Failure(UpdateDeadline.EndedMessage);
        using var limit = _deadline.Limit(cancellationToken);
        cancellationToken = limit?.Token ?? cancellationToken;
        if (!await _operationLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return OperationResult.Failure("別のアップデート処理が進行中です。");
        }

        try
        {
            LauncherUpdateManifest? manifest = AvailableUpdate;
            if (manifest is null)
            {
                return OperationResult.Failure("利用できるアップデートがありません。");
            }
            if (_isGameRunning())
            {
                return OperationResult.Failure("TaikoDiveを終了してからランチャーをアップデートしてください。");
            }

            string? targetPath = _processPathProvider();
            if (string.IsNullOrWhiteSpace(targetPath)
                || !string.Equals(Path.GetFileName(targetPath), ExecutableName, StringComparison.OrdinalIgnoreCase))
            {
                return OperationResult.Failure("実行中のTaikoDive.Launcher.exeを特定できません。");
            }

            EnsureTargetDirectoryIsWritable(targetPath);
            string stagedPath = GetStagedExecutablePath(manifest.Revision);
            string stagedDirectory = Path.GetDirectoryName(stagedPath)!;
            Directory.CreateDirectory(stagedDirectory);
            SetState(LauncherUpdateState.Downloading, "アップデートをダウンロードしています…", manifest, 0);
            await DownloadAndVerifyAsync(stagedPath, manifest, cancellationToken).ConfigureAwait(false);
            string settingsPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(targetPath))!, "Setting.json");
            TaikoDiveSettingsSnapshot? settingsSnapshot = await TaikoDiveSettingsPreserver.CaptureAsync(
                settingsPath,
                stagedDirectory,
                cancellationToken).ConfigureAwait(false);

            await SaveRollbackBackupAsync(targetPath, manifest, cancellationToken).ConfigureAwait(false);
            ProcessStartInfo installer = new()
            {
                FileName = stagedPath,
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(stagedPath)!,
            };
            installer.ArgumentList.Add("--apply-update");
            installer.ArgumentList.Add("--target");
            installer.ArgumentList.Add(Path.GetFullPath(targetPath));
            installer.ArgumentList.Add("--parent");
            installer.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            installer.ArgumentList.Add("--working-directory");
            installer.ArgumentList.Add(Path.GetDirectoryName(Path.GetFullPath(targetPath))!);
            installer.ArgumentList.Add("--sha256");
            installer.ArgumentList.Add(manifest.Sha256);
            if (settingsSnapshot is not null)
            {
                installer.ArgumentList.Add("--settings-path");
                installer.ArgumentList.Add(settingsSnapshot.SettingsPath);
                installer.ArgumentList.Add("--settings-backup");
                installer.ArgumentList.Add(settingsSnapshot.BackupPath);
            }

            _deadline.EnsureActive();
            if (Process.Start(installer) is null)
            {
                throw new InvalidOperationException("アップデーターを起動できませんでした。");
            }

            SetState(LauncherUpdateState.StartingInstaller, "更新を適用するため再起動します…", manifest, 100);
            return OperationResult.Success("アップデーターを起動しました。");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetState(LauncherUpdateState.Available, "アップデートを中止しました。", AvailableUpdate);
            return OperationResult.Failure("アップデートを中止しました。");
        }
        catch (Exception ex)
        {
            SetState(LauncherUpdateState.Failed, $"アップデートに失敗しました: {ex.Message}", AvailableUpdate);
            return OperationResult.Failure(ex.Message);
        }
        finally
        {
            _operationLock.Release();
        }
    }

    internal static bool TryParseApplyCommand(string[] args, out PendingUpdateCommand? command)
    {
        command = null;
        if (!args.Contains("--apply-update", StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        string? target = GetArgumentValue(args, "--target");
        string? parentText = GetArgumentValue(args, "--parent");
        string? workingDirectory = GetArgumentValue(args, "--working-directory");
        string? sha256 = GetArgumentValue(args, "--sha256");
        string? settingsPath = GetArgumentValue(args, "--settings-path");
        string? settingsBackupPath = GetArgumentValue(args, "--settings-backup");
        if (string.IsNullOrWhiteSpace(target)
            || !string.Equals(Path.GetFileName(target), ExecutableName, StringComparison.OrdinalIgnoreCase)
            || !int.TryParse(parentText, out int parentProcessId)
            || parentProcessId <= 0
            || string.IsNullOrWhiteSpace(workingDirectory)
            || !IsHex(sha256, 64)
            || string.IsNullOrWhiteSpace(settingsPath) != string.IsNullOrWhiteSpace(settingsBackupPath))
        {
            return false;
        }

        string fullWorkingDirectory = Path.GetFullPath(workingDirectory);
        string? fullSettingsPath = string.IsNullOrWhiteSpace(settingsPath) ? null : Path.GetFullPath(settingsPath);
        string? fullSettingsBackupPath = string.IsNullOrWhiteSpace(settingsBackupPath)
            ? null
            : Path.GetFullPath(settingsBackupPath);
        if (fullSettingsPath is not null
            && !string.Equals(
                fullSettingsPath,
                Path.Combine(fullWorkingDirectory, "Setting.json"),
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        command = new PendingUpdateCommand(
            Path.GetFullPath(target),
            parentProcessId,
            fullWorkingDirectory,
            sha256!.ToUpperInvariant(),
            fullSettingsPath,
            fullSettingsBackupPath);
        return true;
    }

    internal static async Task<bool> ApplyPendingUpdateAsync(
        PendingUpdateCommand command,
        CancellationToken cancellationToken = default)
    {
        string? sourcePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return false;
        }

        try
        {
            // 復帰用バックアップも同じコマンドで起動する。配信された更新のみ停止する。
            bool rollback = IsRollbackExecutable(sourcePath);
            if (!rollback && UpdateDeadline.Default.HasEnded) return false;
            string sourceHash = await ComputeSha256Async(sourcePath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(sourceHash, command.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("更新ファイルのSHA-256が一致しません。");
            }

            await WaitForProcessExitAsync(command.ParentProcessId, cancellationToken).ConfigureAwait(false);
            try
            {
                if (!rollback) UpdateDeadline.Default.EnsureActive();
                string replacementPath = command.TargetPath + ".update.pending";
                File.Copy(sourcePath, replacementPath, overwrite: true);
                try
                {
                    if (!rollback) UpdateDeadline.Default.EnsureActive();
                    File.Move(replacementPath, command.TargetPath, overwrite: true);
                }
                finally
                {
                    TryDelete(replacementPath);
                }
            }
            finally
            {
                if (command.SettingsPath is not null && command.SettingsBackupPath is not null)
                {
                    await TaikoDiveSettingsPreserver.RestoreAsync(
                        command.SettingsPath,
                        command.SettingsBackupPath,
                        CancellationToken.None).ConfigureAwait(false);
                }
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = command.TargetPath,
                UseShellExecute = true,
                WorkingDirectory = command.WorkingDirectory,
            });
            return true;
        }
        catch (Exception ex)
        {
            WriteUpdateError(ex);
            TryRestartExistingLauncher(command);
            return false;
        }
    }

    internal static async Task CleanupStagedUpdatesAsync()
    {
        string root = GetUpdateRootDirectory();
        try
        {
            if (Directory.Exists(root))
            {
                // 中断した更新を次回起動時にも再開できるよう、直近の部分ファイルは残す。
                foreach (string file in LauncherToolkitStore.SafeFiles(root))
                    if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-7)) TryDelete(file);
                await Task.CompletedTask;
            }
        }
        catch
        {
            // A running updater can keep its own file locked. The next launch retries cleanup.
        }
    }

    private async Task DownloadAndVerifyAsync(
        string stagedPath,
        LauncherUpdateManifest manifest,
        CancellationToken cancellationToken)
    {
        await ResumableDownload.FetchAsync(_httpClient, AddCacheBuster(_executableUri), stagedPath,
            manifest.Size, manifest.Sha256, ReportProgress, cancellationToken).ConfigureAwait(false);
    }

    private static void ValidateManifest(LauncherUpdateManifest? manifest)
    {
        if (manifest is null
            || !IsHex(manifest.Revision, 40)
            || !IsHex(manifest.Sha256, 64)
            || manifest.ReleaseNotes is null
            || manifest.ReleaseNotes.Length > MaximumReleaseNotesLength
            || manifest.Size is <= 0 or > MaximumDownloadSize)
        {
            throw new InvalidDataException("更新マニフェストが不正です。");
        }

        manifest.Revision = manifest.Revision.ToLowerInvariant();
        manifest.ReleaseNotes = manifest.ReleaseNotes.Trim();
        manifest.Sha256 = manifest.Sha256.ToUpperInvariant();
    }

    internal static void VerifyManifestSignature(byte[] manifest, byte[] signature, string publicKey)
    {
        // This key is pinned at build time, never read from the distribution server.
        if (string.IsNullOrWhiteSpace(publicKey))
            throw new InvalidDataException("更新の発行者公開鍵が設定されていません。");
        try
        {
            using RSA rsa = RSA.Create();
            byte[] key = Convert.FromBase64String(publicKey);
            rsa.ImportSubjectPublicKeyInfo(key, out int bytesRead);
            if (bytesRead != key.Length || rsa.KeySize < 3072
                || !rsa.VerifyData(manifest, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                throw new InvalidDataException("更新マニフェストの発行者署名が不正です。");
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            throw new InvalidDataException("更新マニフェストの発行者署名が不正です。", ex);
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, int maximumBytes, CancellationToken token)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        byte[] buffer = new byte[maximumBytes + 1];
        int count = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken: token).ConfigureAwait(false);
        if (count > maximumBytes)
            throw new InvalidDataException("更新メタデータが大きすぎます。");
        return buffer[..count];
    }

    // Do not let UI consumers change the authenticated revision, hash or size.
    private static LauncherUpdateManifest? CopyManifest(LauncherUpdateManifest? manifest) => manifest is null ? null : new()
    {
        Revision = manifest.Revision,
        ReleaseNotes = manifest.ReleaseNotes,
        Sha256 = manifest.Sha256,
        Size = manifest.Size,
        PublishedAt = manifest.PublishedAt,
    };

    private void SetLatestUpdate(LauncherUpdateManifest latestUpdate)
    {
        lock (_stateLock)
        {
            _latestUpdate = latestUpdate;
        }
    }

    private void SetState(
        LauncherUpdateState state,
        string message,
        LauncherUpdateManifest? availableUpdate,
        double? progressPercentage = null)
    {
        lock (_stateLock)
        {
            _state = state;
            _statusMessage = message;
            _availableUpdate = availableUpdate;
            _progressPercentage = progressPercentage;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ReportProgress(long completedBytes, long totalBytes)
    {
        if (totalBytes <= 0)
        {
            return;
        }

        double percentage = Math.Floor(Math.Clamp(completedBytes * 100d / totalBytes, 0, 100));
        bool changed;
        lock (_stateLock)
        {
            changed = _progressPercentage != percentage;
            _progressPercentage = percentage;
        }

        if (changed)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static HttpClient CreateHttpClient()
    {
        HttpClient client = new()
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("TaikoDive.Launcher/1.0");
        return client;
    }

    private static Uri AddCacheBuster(Uri uri)
    {
        UriBuilder builder = new(uri)
        {
            Query = $"v={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}",
        };
        return builder.Uri;
    }

    private static string GetStagedExecutablePath(string revision)
    {
        return Path.Combine(GetUpdateRootDirectory(), revision, ExecutableName);
    }

    private static string GetUpdateRootDirectory()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TaikoDiveLauncher",
            "updates");
    }

    private static void EnsureTargetDirectoryIsWritable(string targetPath)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(targetPath))
            ?? throw new InvalidOperationException("ランチャーの配置先を特定できません。");
        string probePath = Path.Combine(directory, $".launcher-update-{Guid.NewGuid():N}.tmp");
        try
        {
            using FileStream probe = new(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        catch (UnauthorizedAccessException)
        {
            throw new UnauthorizedAccessException("ランチャーの配置先へ書き込めません。書き込み可能なTaikoDiveフォルダーへ移動してください。");
        }
        finally
        {
            TryDelete(probePath);
        }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using FileStream stream = new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    private static async Task WaitForProcessExitAsync(int processId, CancellationToken cancellationToken)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            // The previous launcher already exited.
        }
    }

    private static string? GetArgumentValue(string[] args, string name)
    {
        for (int index = 0; index < args.Length - 1; index++)
        {
            if (string.Equals(args[index], name, StringComparison.OrdinalIgnoreCase))
            {
                return args[index + 1];
            }
        }

        return null;
    }

    private static bool IsHex(string? value, int expectedLength)
    {
        return value?.Length == expectedLength && value.All(Uri.IsHexDigit);
    }

    private static string ShortRevision(string revision)
    {
        return revision.Length <= 7 ? revision : revision[..7];
    }

    private static void TryRestartExistingLauncher(PendingUpdateCommand command)
    {
        try
        {
            if (File.Exists(command.TargetPath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = command.TargetPath,
                    UseShellExecute = true,
                    WorkingDirectory = command.WorkingDirectory,
                });
            }
        }
        catch
        {
        }
    }

    private static void WriteUpdateError(Exception exception)
    {
        try
        {
            string path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TaikoDiveLauncher",
                "update-error.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, $"{DateTimeOffset.Now:O}{Environment.NewLine}{exception}");
        }
        catch
        {
        }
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
        }
    }
}

internal sealed record PendingUpdateCommand(
    string TargetPath,
    int ParentProcessId,
    string WorkingDirectory,
    string Sha256,
    string? SettingsPath,
    string? SettingsBackupPath);

internal static class LauncherBuildInfo
{
    internal static readonly string InformationalVersion =
        Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "1.0.0";

    public static string CurrentRevision { get; } = GetRevision(InformationalVersion);

    public static string DisplayVersion => string.IsNullOrWhiteSpace(CurrentRevision)
        ? InformationalVersion
        : $"{InformationalVersion.Split('+')[0]} ({CurrentRevision[..Math.Min(7, CurrentRevision.Length)]})";

    private static string GetRevision(string informationalVersion)
    {
        int separatorIndex = informationalVersion.LastIndexOf('+');
        if (separatorIndex < 0 || separatorIndex == informationalVersion.Length - 1)
        {
            return string.Empty;
        }

        string revision = informationalVersion[(separatorIndex + 1)..];
        return revision.Length == 40 && revision.All(Uri.IsHexDigit)
            ? revision.ToLowerInvariant()
            : string.Empty;
    }
}
