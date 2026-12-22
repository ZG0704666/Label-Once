using System.Diagnostics;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace LabelOnce.Core;

public sealed record ComponentAsset(string Asset, string Sha256, long Size, long UnpackedSize, ComponentPart[]? Parts = null, string? ModelScopePath = null);
public sealed record ComponentPart(string Asset, string Sha256, long Size, string? ModelScopePath = null);
public sealed record RemoteModelFile(string Path, string Sha256, long Size, string ModelScopeRepo, string ModelScopeRevision, string ModelScopePath, string FallbackUrl);
public sealed record ComponentManifest(int Schema, string Version, ComponentAsset Runtime, ComponentAsset? Weights, string? ModelScopeRepo = null, string? ModelScopeRevision = null, RemoteModelFile[]? ModelFiles = null);
public sealed record ComponentProgress(string Stage, double Fraction, long ReceivedBytes = 0, long TotalBytes = 0, double BytesPerSecond = 0, TimeSpan? Remaining = null);

/// <summary>Installs a release in isolation; a failed download never changes the active runtime.</summary>
public sealed class AiComponentInstaller
{
    public const string ReleaseRoot = "https://github.com/ZG0704666/Label-Once/releases/";
    const string RuntimeManifestUrl = "https://www.modelscope.cn/api/v1/models/ZG0704666/label-once-ai-runtime/repo?Revision=master&FilePath=ai-runtime-manifest.json";
    // ModelScope payloads were compared byte-for-byte with the official upstream files before pinning these hashes.
    public static IReadOnlyList<RemoteModelFile> DefaultModelFiles { get; } =
    [
        new("sam/sam2.1_t.pt", "7402E0D864FA82708A20FBD15BC84245C2F26DFF0EB43A4B5B93452DEB34BE69", 156008466,
            "KyanChen/sam2.1-hiera-tiny", "master", "sam2.1_hiera_tiny.pt",
            "https://dl.fbaipublicfiles.com/segment_anything_2/092824/sam2.1_hiera_tiny.pt"),
        new("models/yolo11n.pt", "0EBBC80D4A7680D14987A577CD21342B65ECFD94632BD9A8DA63AE6417644EE1", 5613764,
            "yolo_master/YOLO11", "master", "yolo11n.pt",
            "https://github.com/ultralytics/assets/releases/download/v8.3.0/yolo11n.pt")
    ];
    static readonly HttpClient DefaultHttp = new() { Timeout = TimeSpan.FromMinutes(60) };
    static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    readonly string root;
    readonly HttpClient http;
    readonly Func<string, CancellationToken, Task> validateBackend;
    public static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LabelOnce", "components");
    string Pointer => Path.Combine(root, "active.json");

    public AiComponentInstaller(string? root = null, HttpClient? http = null, Func<string, CancellationToken, Task>? validateBackend = null)
    {
        this.root = Path.GetFullPath(root ?? DefaultRoot);
        this.http = http ?? DefaultHttp;
        this.validateBackend = validateBackend ?? ProbeBackendAsync;
    }

    public string? ActiveBackend()
    {
        try
        {
            var relative = JsonSerializer.Deserialize<string>(File.ReadAllText(Pointer));
            if (relative is null) return null;
            SafeSegment(relative);
            var executable = Path.Combine(root, relative, "backend", "backend.exe");
            return File.Exists(executable) ? executable : null;
        }
        catch (IOException) { return null; }
        catch (JsonException) { return null; }
        catch (InvalidDataException) { return null; }
    }

    public async Task<string> InstallAsync(bool includeWeights, IProgress<ComponentProgress>? progress = null,
        CancellationToken cancellationToken = default, string? localManifest = null, string source = "ModelScope")
    {
        Directory.CreateDirectory(root);
        string staging = Path.Combine(root, ".install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            progress?.Report(new("读取组件清单", 0));
            var manifest = localManifest is null
                ? await ReadRemoteManifestAsync(progress, cancellationToken)
                : await ReadLocalManifestAsync(localManifest, cancellationToken);
            if (manifest.Schema != 1) throw new InvalidDataException("AI 组件清单版本不支持，请更新桌面端");
            SafeSegment(manifest.Version);
            if (manifest.Runtime is null) throw new InvalidDataException("清单缺少运行时");
            var assets = new List<ComponentAsset> { manifest.Runtime };
            IReadOnlyList<RemoteModelFile> modelFiles = [];
            if (includeWeights)
            {
                if (localManifest is null) modelFiles = manifest.ModelFiles ?? DefaultModelFiles;
                else assets.Add(manifest.Weights ?? throw new InvalidDataException("离线清单没有模型权重；可仅安装运行时并选择本地权重"));
            }
            foreach (var file in modelFiles) ValidateModelFile(file);
            foreach (var asset in assets) ValidateAsset(asset);
            var totalBytes = checked(assets.Sum(a => a.Size) + modelFiles.Sum(file => file.Size));
            long missingDownloadBytes = localManifest is null ? checked(MissingDownloadBytes(assets, manifest.Version) + MissingModelDownloadBytes(modelFiles, manifest.Version)) : 0;
            var requiredSpace = checked(totalBytes + missingDownloadBytes + assets.Sum(a => a.UnpackedSize) + 512L * 1024 * 1024);
            var drive = new DriveInfo(Path.GetPathRoot(root)!);
            if (drive.AvailableFreeSpace < requiredSpace)
                throw new IOException($"磁盘空间不足：需要约 {requiredSpace / 1024d / 1024 / 1024:F1} GiB 可用空间（含临时下载与解压空间）");
            long completed = 0;
            long lastReportedBytes = 0;
            double lastFraction = 0;
            long lastReportTicks = Stopwatch.GetTimestamp();
            double lastSpeed = 0;
            var reportLock = new object();
            string downloadRoot = Path.Combine(root, ".downloads", manifest.Version);
            var cachedFiles = new ConcurrentBag<string>();
            void ReportDownload(string stage, long received)
            {
                lock (reportLock)
                {
                    long bytes = Math.Max(lastReportedBytes, Math.Clamp(completed + received, 0, totalBytes));
                    double fraction = Math.Max(lastFraction, .75 * bytes / totalBytes);
                    long now = Stopwatch.GetTimestamp();
                    double elapsed = (now - lastReportTicks) / (double)Stopwatch.Frequency;
                    if (elapsed < .25 && bytes < totalBytes && bytes > 0) return;
                    double speed = elapsed > 0 ? Math.Max(0, (bytes - lastReportedBytes) / elapsed) : 0;
                    if (speed > 0) lastSpeed = lastSpeed == 0 ? speed : .3 * speed + .7 * lastSpeed;
                    speed = lastSpeed;
                    double remainingBytes = Math.Max(0, totalBytes - bytes);
                    TimeSpan? remaining = speed > 0 ? TimeSpan.FromSeconds(remainingBytes / speed) : null;
                    lastReportedBytes = Math.Max(lastReportedBytes, bytes);
                    lastReportTicks = now;
                    lastFraction = fraction;
                    progress?.Report(new(stage, fraction, bytes, totalBytes, speed, remaining));
                }
            }
            var payload = Path.Combine(staging, "payload");
            Directory.CreateDirectory(payload);
            var archives = new List<(ComponentAsset Asset, string Path)>();
            foreach (var asset in assets)
            {
                var archive = Path.Combine(staging, asset.Asset);
                await FetchAssetAsync(asset, manifest, source, localManifest, archive, downloadRoot,
                    cachedFiles, ReportDownload, cancellationToken);
                archives.Add((asset, archive));
                completed += asset.Size;
            }
            foreach (var model in modelFiles)
            {
                string cache = CachePath(downloadRoot, model.Sha256);
                cachedFiles.Add(cache);
                var modelManifest = manifest with { ModelScopeRepo = model.ModelScopeRepo, ModelScopeRevision = model.ModelScopeRevision };
                await DownloadVerifiedAsync(Path.GetFileName(model.Path), model.Size, model.Sha256, model.ModelScopePath, modelManifest,
                    source, new Uri(model.FallbackUrl), cache, ReportDownload, cancellationToken);
                string output = Path.GetFullPath(Path.Combine(payload, model.Path.Replace('/', Path.DirectorySeparatorChar)));
                if (!output.StartsWith(payload + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("模型文件安装路径无效");
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                await using var input = File.OpenRead(cache);
                await using var outputStream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, true);
                await input.CopyToAsync(outputStream, 1024 * 1024, cancellationToken);
                completed += model.Size;
            }
            progress?.Report(new("校验组件", .75));
            for (int i = 0; i < archives.Count; i++)
            {
                var (asset, archive) = archives[i];
                await VerifyAsync(archive, asset, cancellationToken);
                progress?.Report(new("校验 " + asset.Asset, .75 + .05 * (i + 1) / archives.Count));
            }
            for (int i = 0; i < archives.Count; i++)
            {
                var (asset, archive) = archives[i];
                progress?.Report(new("解压 " + asset.Asset, .80 + .14 * i / archives.Count));
                await Task.Run(() => Extract(archive, payload, asset.UnpackedSize, cancellationToken), cancellationToken);
                progress?.Report(new("解压 " + asset.Asset, .80 + .14 * (i + 1) / archives.Count));
            }
            string executable = Path.Combine(payload, "backend", "backend.exe");
            if (!File.Exists(executable)) throw new InvalidDataException("运行时缺少 backend/backend.exe");
            progress?.Report(new("检查 AI 后端是否能够启动", .95));
            await validateBackend(executable, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            string name = manifest.Version + "-" + Guid.NewGuid().ToString("N");
            string target = Path.Combine(root, name);
            Directory.Move(payload, target);
            string pointerTemp = Path.Combine(staging, "active.json");
            await File.WriteAllTextAsync(pointerTemp, JsonSerializer.Serialize(name), cancellationToken);
            File.Move(pointerTemp, Pointer, overwrite: true);
            progress?.Report(new("AI 组件已安装", 1));
            foreach (var file in cachedFiles)
            {
                if (File.Exists(file)) File.Delete(file);
                if (File.Exists(file + ".partial")) File.Delete(file + ".partial");
            }
            return target;
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
    }

    async Task<ComponentManifest> ReadRemoteManifestAsync(IProgress<ComponentProgress>? progress, CancellationToken token)
    {
        Exception? lastError = null;
        var modelscope = (Name: "ModelScope", Uri: new Uri(RuntimeManifestUrl));
        var github = (Name: "GitHub", Uri: new Uri(ReleaseRoot + "latest/download/ai-runtime-manifest.json"));
        foreach (var (name, uri) in new[] { modelscope, github })
        {
            progress?.Report(new("读取 " + name + " 组件清单", 0));
            using var sourceTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            sourceTimeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                using var request = CreateRequest(uri);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, sourceTimeout.Token);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is > 1024 * 1024) throw new InvalidDataException("AI 组件清单过大");
                await using var stream = await response.Content.ReadAsStreamAsync(sourceTimeout.Token);
                using var output = new MemoryStream();
                var buffer = new byte[16 * 1024];
                int count;
                while ((count = await stream.ReadAsync(buffer, sourceTimeout.Token)) > 0)
                {
                    if (output.Length + count > 1024 * 1024) throw new InvalidDataException("AI 组件清单过大");
                    output.Write(buffer, 0, count);
                }
                var manifest = JsonSerializer.Deserialize<ComponentManifest>(output.ToArray(), JsonOptions)
                    ?? throw new InvalidDataException("AI 组件清单为空");
                ValidateRemoteManifest(manifest);
                return manifest;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (OperationCanceledException exc) { lastError = new TimeoutException(name + " 组件清单请求超时", exc); }
            catch (Exception exc) when (exc is HttpRequestException or IOException or JsonException or InvalidDataException)
            { lastError = exc; }
        }
        throw new IOException("无法读取 AI 组件清单，请检查网络或重试", lastError);
    }

    static void ValidateRemoteManifest(ComponentManifest manifest)
    {
        if (manifest.Schema != 1) throw new InvalidDataException("AI 组件清单版本不支持，请更新桌面端");
        SafeSegment(manifest.Version);
        if (manifest.Runtime is null) throw new InvalidDataException("清单缺少运行时");
        ValidateAsset(manifest.Runtime);
        if (manifest.Weights is not null) ValidateAsset(manifest.Weights);
        foreach (var file in manifest.ModelFiles ?? []) ValidateModelFile(file);
    }

    static async Task<ComponentManifest> ReadLocalManifestAsync(string path, CancellationToken token)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > 1024 * 1024) throw new InvalidDataException("AI 组件清单不存在或过大");
        var data = await File.ReadAllBytesAsync(path, token);
        return JsonSerializer.Deserialize<ComponentManifest>(data, JsonOptions) ?? throw new InvalidDataException("AI 组件清单为空");
    }

    long MissingDownloadBytes(IEnumerable<ComponentAsset> assets, string version)
    {
        long missing = 0;
        string folder = Path.Combine(root, ".downloads", version);
        foreach (var asset in assets)
        {
            var files = asset.Parts is { Length: > 0 }
                ? asset.Parts.Select(part => (part.Sha256, part.Size))
                : [(asset.Sha256, asset.Size)];
            foreach (var (sha256, size) in files)
            {
                string cache = CachePath(folder, sha256);
                if (File.Exists(cache) && new FileInfo(cache).Length == size) continue;
                string partial = cache + ".partial";
                long received = File.Exists(partial) ? new FileInfo(partial).Length : 0;
                missing = checked(missing + (received <= size ? size - received : size));
            }
        }
        return missing;
    }

    long MissingModelDownloadBytes(IEnumerable<RemoteModelFile> files, string version)
    {
        long missing = 0;
        string folder = Path.Combine(root, ".downloads", version);
        foreach (var file in files)
        {
            string cache = CachePath(folder, file.Sha256);
            if (File.Exists(cache) && new FileInfo(cache).Length == file.Size) continue;
            string partial = cache + ".partial";
            long received = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            missing = checked(missing + (received <= file.Size ? file.Size - received : file.Size));
        }
        return missing;
    }

    static void ValidateModelFile(RemoteModelFile file)
    {
        string[] pathParts = file.Path?.Split('/') ?? [];
        if (string.IsNullOrWhiteSpace(file.Path) || file.Path.StartsWith('/') || file.Path.Contains('\\') || file.Path.Contains(':') ||
            pathParts.Length < 2 || pathParts.Any(part => part is "" or "." or "..") || !(file.Path.StartsWith("sam/", StringComparison.OrdinalIgnoreCase) || file.Path.StartsWith("models/", StringComparison.OrdinalIgnoreCase)) ||
            !file.Path.EndsWith(".pt", StringComparison.OrdinalIgnoreCase) ||
            file.Size <= 0 || file.Size > 30000000000 || file.Sha256 is null || file.Sha256.Length != 64 || !file.Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("模型文件清单无效");
        foreach (string part in pathParts) SafeSegment(part);
        SafeSegment(file.ModelScopeRevision);
        SafeModelScopePath(file.ModelScopePath);
        _ = ModelScopeAsset(file.ModelScopeRepo, file.ModelScopeRevision, file.ModelScopePath);
        if (!Uri.TryCreate(file.FallbackUrl, UriKind.Absolute, out var fallback) || fallback.Scheme != Uri.UriSchemeHttps ||
            fallback.Host is not ("dl.fbaipublicfiles.com" or "github.com"))
            throw new InvalidDataException("模型备用来源无效");
    }

    static void ValidateAsset(ComponentAsset asset)
    {
        SafeSegment(asset.Asset);
        if (!asset.Asset.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || asset.Size <= 0 || asset.Size > 30000000000 ||
            asset.UnpackedSize <= 0 || asset.UnpackedSize > 60000000000 || asset.Sha256 is null ||
            asset.Sha256.Length != 64 || !asset.Sha256.All(Uri.IsHexDigit)) throw new InvalidDataException("AI 组件大小或 SHA-256 清单无效");
        if (asset.Parts is { Length: > 0 })
        {
            if (asset.Parts.Sum(part => part.Size) != asset.Size) throw new InvalidDataException("AI 组件分片大小与清单不一致");
            foreach (var part in asset.Parts)
            {
                SafeSegment(part.Asset);
                if (part.ModelScopePath is not null) SafeModelScopePath(part.ModelScopePath);
                if (part.Size <= 0 || part.Size > 1900000000 || part.Sha256 is null || part.Sha256.Length != 64 || !part.Sha256.All(Uri.IsHexDigit))
                    throw new InvalidDataException("AI 组件分片清单无效");
            }
        }
        if (asset.ModelScopePath is not null) SafeModelScopePath(asset.ModelScopePath);
    }

    async Task FetchAssetAsync(ComponentAsset asset, ComponentManifest manifest, string source, string? localManifest,
        string destination, string downloadRoot, ConcurrentBag<string> cachedFiles, Action<string, long> report, CancellationToken token)
    {
        if (localManifest is not null)
        {
            var local = Path.GetDirectoryName(Path.GetFullPath(localManifest))!;
            if (asset.Parts is not { Length: > 0 })
            {
                await CopyAndVerifySizeAsync(Path.Combine(local, asset.Asset), destination, asset.Size, received => report("读取本地 " + asset.Asset, received), token);
                return;
            }
            long localTotal = 0;
            await using var localOutput = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, true);
            foreach (var part in asset.Parts)
            {
                token.ThrowIfCancellationRequested();
                string partPath = Path.Combine(local, part.Asset);
                await VerifyPartAsync(partPath, part, token);
                await using var input = File.OpenRead(partPath);
                await input.CopyToAsync(localOutput, 1024 * 1024, token);
                localTotal += part.Size;
                report("读取本地 " + asset.Asset, localTotal);
            }
            if (localTotal != asset.Size) throw new InvalidDataException("AI 组件分片拼接大小不完整");
            return;
        }

        Directory.CreateDirectory(downloadRoot);
        source = source.Equals("GitHub", StringComparison.OrdinalIgnoreCase) ? "GitHub" : "ModelScope";
        var parts = asset.Parts;
        if (parts is not { Length: > 0 })
        {
            var cache = CachePath(downloadRoot, asset.Sha256);
            cachedFiles.Add(cache);
            await DownloadVerifiedAsync(asset.Asset, asset.Size, asset.Sha256, asset.ModelScopePath, manifest,
                source, ReleaseAsset(manifest.Version, asset.Asset), cache, report, token);
            await using (var input = File.OpenRead(cache))
            await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, true))
                await input.CopyToAsync(output, 1024 * 1024, token);
            return;
        }

        var received = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        using var throttle = new SemaphoreSlim(2, 2);
        var downloads = parts.Select(async part =>
        {
            await throttle.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                string cache = CachePath(downloadRoot, part.Sha256);
                cachedFiles.Add(cache);
                await DownloadVerifiedAsync(part.Asset, part.Size, part.Sha256, part.ModelScopePath, manifest,
                    source, ReleaseAsset(manifest.Version, part.Asset), cache, (stage, amount) =>
                    {
                        received[part.Asset] = amount;
                        report(stage, received.Values.Sum());
                    }, token);
                received[part.Asset] = part.Size;
            }
            finally { throttle.Release(); }
        }).ToArray();
        await Task.WhenAll(downloads);

        await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, true))
        {
            foreach (var part in parts)
            {
                token.ThrowIfCancellationRequested();
                var cache = CachePath(downloadRoot, part.Sha256);
                await using var input = File.OpenRead(cache);
                await input.CopyToAsync(output, 1024 * 1024, token);
            }
        }
        if (parts.Sum(part => part.Size) != asset.Size) throw new InvalidDataException("AI 组件分片拼接大小不完整");
    }

    async Task DownloadVerifiedAsync(string name, long size, string sha256, string? modelScopePath,
        ComponentManifest manifest, string preferredSource, Uri releaseUri, string cache, Action<string, long> report,
        CancellationToken token)
    {
        if (await IsValidFileAsync(cache, size, sha256, token)) { report("读取缓存 " + name, size); return; }
        if (File.Exists(cache)) File.Delete(cache);
        var partial = cache + ".partial";
        var sources = new List<(string Name, Uri Uri)>();
        string fallbackName = releaseUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ? "GitHub" : "官方源";
        bool hasModelScope = modelScopePath is not null && manifest.ModelScopeRepo is not null;
        var modelScope = hasModelScope
            ? (Name: "ModelScope", Uri: ModelScopeAsset(manifest.ModelScopeRepo!, manifest.ModelScopeRevision ?? "master", modelScopePath!))
            : default;
        if (preferredSource == "ModelScope")
        {
            if (hasModelScope) sources.Add(modelScope);
            sources.Add((fallbackName, releaseUri));
        }
        else
        {
            sources.Add((fallbackName, releaseUri));
            if (hasModelScope) sources.Add(modelScope);
        }
        if (preferredSource == "ModelScope" && !hasModelScope)
            report("ModelScope 暂不可用，改用" + fallbackName, 0);
        Exception? lastError = null;
        for (int sourceIndex = 0; sourceIndex < sources.Count; sourceIndex++)
        {
            var item = sources[sourceIndex];
            if (sourceIndex > 0 && File.Exists(partial)) File.Delete(partial);
            report(sourceIndex > 0
                ? "切换到" + item.Name + "下载 " + name
                : "从 " + item.Name + " 下载 " + name, File.Exists(partial) ? new FileInfo(partial).Length : 0);
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    await DownloadAsync(item.Uri, partial, size, amount => report("从 " + item.Name + " 下载 " + name, amount), token);
                    await VerifyPartAsync(partial, new ComponentPart(name, sha256, size), token);
                    File.Move(partial, cache, overwrite: true);
                    report("从 " + item.Name + " 下载 " + name, size);
                    return;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception exc) when (exc is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
                {
                    lastError = exc;
                    if (exc is InvalidDataException && File.Exists(partial)) File.Delete(partial);
                    if (!ShouldRetry(exc) || attempt == 3) break;
                    await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), token);
                }
            }
        }
        if (lastError is InvalidDataException integrityError)
            throw new InvalidDataException($"AI 组件 {name} 大小或 SHA-256 校验失败；无效文件已丢弃", integrityError);
        if (lastError is HttpRequestException httpError) throw httpError;
        throw new IOException($"AI 组件 {name} 下载失败；请检查网络或切换下载源", lastError);
    }

    static string CachePath(string folder, string sha256) => Path.Combine(folder, sha256.ToLowerInvariant() + ".blob");

    static bool ShouldRetry(Exception exception) => exception switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized } => false,
        InvalidDataException => false,
        _ => true
    };

    static Uri ModelScopeAsset(string repository, string revision, string path)
    {
        var segments = repository.Split('/');
        if (segments.Length != 2 || segments.Any(segment => string.IsNullOrWhiteSpace(segment) || segment is "." or ".." || segment.Any(ch => !(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.'))))
            throw new InvalidDataException("ModelScope 仓库配置无效");
        SafeModelScopePath(path);
        SafeSegment(revision);
        string route = string.Join('/', segments.Select(Uri.EscapeDataString));
        return new Uri($"https://www.modelscope.cn/api/v1/models/{route}/repo?Revision={Uri.EscapeDataString(revision)}&FilePath={Uri.EscapeDataString(path)}");
    }

    static void SafeModelScopePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith('/') || path.Contains('\\') || path.Contains(':') ||
            path.Split('/').Any(segment => segment is "" or "." or ".."))
            throw new InvalidDataException("ModelScope 组件路径无效");
    }

    static async Task<bool> IsValidFileAsync(string path, long size, string sha256, CancellationToken token)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != size) return false;
        try { await VerifyPartAsync(path, new ComponentPart(Path.GetFileName(path), sha256, size), token); return true; }
        catch (InvalidDataException) { return false; }
    }

    static async Task VerifyPartAsync(string path, ComponentPart part, CancellationToken token)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != part.Size) throw new InvalidDataException("AI 组件分片大小与清单不一致");
        await using var input = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(input, token);
        if (!CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(part.Sha256)))
            throw new InvalidDataException("AI 组件分片 SHA-256 校验失败");
    }

    static Uri ReleaseAsset(string version, string asset) =>
        new(ReleaseRoot + "download/" + Uri.EscapeDataString(version) + "/" + Uri.EscapeDataString(asset));

    static async Task CopyAndVerifySizeAsync(string sourcePath, string destination, long size, Action<long> report, CancellationToken token)
    {
        await using var input = File.OpenRead(sourcePath);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, true);
        var buffer = new byte[1024 * 1024];
        long copied = 0;
        int count;
        while ((count = await input.ReadAsync(buffer, token)) > 0)
        {
            copied += count;
            if (copied > size) throw new InvalidDataException("AI 组件文件超过清单大小");
            await output.WriteAsync(buffer.AsMemory(0, count), token);
            report(copied);
        }
        if (copied != size) throw new InvalidDataException("AI 组件文件与清单大小不一致");
    }

    static async Task VerifyAsync(string archive, ComponentAsset asset, CancellationToken token)
    {
        if (new FileInfo(archive).Length != asset.Size) throw new InvalidDataException("AI 组件大小与清单不一致");
        await using var input = File.OpenRead(archive);
        var hash = await SHA256.HashDataAsync(input, token);
        if (!CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(asset.Sha256)))
            throw new InvalidDataException("AI 组件 SHA-256 校验失败；已保留原运行时，请重新下载");
    }

    static void Extract(string archive, string payload, long maxBytes, CancellationToken token)
    {
        using var zip = ZipFile.OpenRead(archive);
        long extracted = 0;
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            string destination = Path.GetFullPath(Path.Combine(payload, entry.FullName));
            if (!destination.StartsWith(payload + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("组件压缩包包含越界路径");
            // Only regular files/directories; no symlinks or NTFS alternate data streams.
            if ((entry.ExternalAttributes >> 16 & 0xF000) == 0xA000 || entry.FullName.Contains(':'))
                throw new InvalidDataException("组件压缩包包含不支持的链接或路径");
            extracted = checked(extracted + entry.Length);
            if (extracted > maxBytes) throw new InvalidDataException("组件解压大小超过清单限制");
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')) { Directory.CreateDirectory(destination); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            // Components may not overwrite each other's files.
            entry.ExtractToFile(destination, overwrite: false);
        }
        if (extracted != maxBytes) throw new InvalidDataException("组件解压后大小与清单不一致");
    }

    async Task DownloadAsync(Uri uri, string destination, long size, Action<long> report, CancellationToken token)
    {
        long received = File.Exists(destination) ? new FileInfo(destination).Length : 0;
        if (received > size) { File.Delete(destination); received = 0; }
        if (received == size) { report(received); return; }
        using var request = CreateRequest(uri);
        if (received > 0) request.Headers.Range = new RangeHeaderValue(received, null);
        using var inactivity = CancellationTokenSource.CreateLinkedTokenSource(token);
        inactivity.CancelAfter(TimeSpan.FromSeconds(60));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, inactivity.Token);
        if (received > 0 && response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            response.Dispose();
            File.Delete(destination);
            await DownloadAsync(uri, destination, size, report, token);
            return;
        }
        if (received > 0 && response.StatusCode == System.Net.HttpStatusCode.OK)
        {
            File.Delete(destination);
            received = 0;
        }
        else if (received > 0 && response.StatusCode == System.Net.HttpStatusCode.PartialContent)
        {
            if (response.Content.Headers.ContentRange?.From != received)
                throw new InvalidDataException("AI 组件续传位置与服务器响应不一致");
        }
        response.EnsureSuccessStatusCode();
        long expectedResponseBytes = size - received;
        if (response.Content.Headers.ContentLength is long length && length != expectedResponseBytes)
            throw new InvalidDataException("AI 组件下载大小与清单不一致");
        await using var source = await response.Content.ReadAsStreamAsync(token);
        await using var output = new FileStream(destination, received > 0 ? FileMode.Open : FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, true);
        if (received > 0) output.Seek(0, SeekOrigin.End);
        var buffer = new byte[1024 * 1024];
        report(received);
        int count;
        while ((count = await source.ReadAsync(buffer, inactivity.Token)) > 0)
        {
            inactivity.CancelAfter(TimeSpan.FromSeconds(60));
            received += count;
            if (received > size) throw new InvalidDataException("AI 下载超过清单大小");
            await output.WriteAsync(buffer.AsMemory(0, count), token);
            report(received);
        }
        if (received != size) throw new IOException("AI 组件下载不完整，请重试");
    }

    static HttpRequestMessage CreateRequest(Uri uri)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("LabelOnce/1.0");
        return request;
    }

    static void SafeSegment(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 120 || value is "." or ".." ||
            value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || value.Contains('/') || value.Contains('\\'))
            throw new InvalidDataException("AI 清单的组件名称无效");
    }

    static async Task ProbeBackendAsync(string executable, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var info = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add("--bridge");
        info.Environment["PYTHONUTF8"] = "1";
        using var process = Process.Start(info) ?? throw new IOException("AI 后端无法启动");
        try
        {
            // Drain stderr while waiting so native-library diagnostics cannot fill the pipe.
            var errors = Task.Run(async () => { while (await process.StandardError.ReadLineAsync(timeout.Token) is not null) { } }, timeout.Token);
            await process.StandardInput.WriteLineAsync("{\"version\":1,\"id\":1,\"method\":\"hello\",\"params\":{}}");
            process.StandardInput.Close();
            bool valid = false;
            while (await process.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
            {
                try
                {
                    using var document = JsonDocument.Parse(line);
                    var message = document.RootElement;
                    if (message.TryGetProperty("result", out var result) && result.TryGetProperty("protocol", out var protocol) && protocol.GetInt32() == 1) valid = true;
                }
                catch (JsonException) { }
            }
            await process.WaitForExitAsync(timeout.Token);
            await errors;
            if (!valid || process.ExitCode != 0) throw new IOException("AI 后端自检未通过；原运行时保持可用，请查看驱动与运行库");
        }
        finally { if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); } }
    }
}
