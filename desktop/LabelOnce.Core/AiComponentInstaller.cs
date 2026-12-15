using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace LabelOnce.Core;

public sealed record ComponentAsset(string Asset, string Sha256, long Size, long UnpackedSize, ComponentPart[]? Parts = null);
public sealed record ComponentPart(string Asset, string Sha256, long Size);
public sealed record ComponentManifest(int Schema, string Version, ComponentAsset Runtime, ComponentAsset? Weights);
public sealed record ComponentProgress(string Stage, double Fraction);

/// <summary>Installs a release in isolation; a failed download never changes the active runtime.</summary>
public sealed class AiComponentInstaller
{
    public const string ReleaseRoot = "https://github.com/ZG0704666/Label-Once/releases/";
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
        CancellationToken cancellationToken = default, string? localManifest = null)
    {
        Directory.CreateDirectory(root);
        string staging = Path.Combine(root, ".install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            progress?.Report(new("读取组件清单", 0));
            byte[] data = localManifest is null
                ? await http.GetByteArrayAsync(ReleaseRoot + "latest/download/ai-runtime-manifest.json", cancellationToken)
                : await File.ReadAllBytesAsync(localManifest, cancellationToken);
            if (data.Length > 1024 * 1024) throw new InvalidDataException("AI 组件清单过大");
            var manifest = JsonSerializer.Deserialize<ComponentManifest>(data, JsonOptions) ?? throw new InvalidDataException("AI 组件清单为空");
            if (manifest.Schema != 1) throw new InvalidDataException("AI 组件清单版本不支持，请更新桌面端");
            SafeSegment(manifest.Version);
            if (manifest.Runtime is null) throw new InvalidDataException("清单缺少运行时");
            var assets = new List<ComponentAsset> { manifest.Runtime };
            if (includeWeights) assets.Add(manifest.Weights ?? throw new InvalidDataException("此发布没有模型权重组件；可仅安装运行时并选择本地权重"));
            foreach (var asset in assets) ValidateAsset(asset);
            var totalBytes = assets.Sum(a => a.Size);
            var partAssemblyBytes = assets.Where(a => a.Parts is { Length: > 0 }).Sum(a => a.Size);
            var requiredSpace = checked(totalBytes + partAssemblyBytes + assets.Sum(a => a.UnpackedSize) + 512L * 1024 * 1024);
            var drive = new DriveInfo(Path.GetPathRoot(root)!);
            if (drive.AvailableFreeSpace < requiredSpace)
                throw new IOException($"磁盘空间不足：需要约 {requiredSpace / 1024d / 1024 / 1024:F1} GiB 可用空间（含临时下载与解压空间）");
            long completed = 0;
            var payload = Path.Combine(staging, "payload");
            Directory.CreateDirectory(payload);
            foreach (var asset in assets)
            {
                var archive = Path.Combine(staging, asset.Asset);
                await FetchAssetAsync(asset, manifest.Version, localManifest, archive,
                    received => progress?.Report(new("下载 " + asset.Asset, .75 * (completed + received) / totalBytes)), cancellationToken);
                progress?.Report(new("校验 " + asset.Asset, .76));
                await VerifyAsync(archive, asset, cancellationToken);
                progress?.Report(new("解压 " + asset.Asset, .8));
                await Task.Run(() => Extract(archive, payload, asset.UnpackedSize, cancellationToken), cancellationToken);
                completed += asset.Size;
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
            return target;
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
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
                if (part.Size <= 0 || part.Size > 1900000000 || part.Sha256 is null || part.Sha256.Length != 64 || !part.Sha256.All(Uri.IsHexDigit))
                    throw new InvalidDataException("AI 组件分片清单无效");
            }
        }
    }

    async Task FetchAssetAsync(ComponentAsset asset, string version, string? localManifest, string destination,
        Action<long> report, CancellationToken token)
    {
        var parts = asset.Parts;
        if (parts is not { Length: > 0 })
        {
            if (localManifest is null)
            {
                var uri = ReleaseAsset(version, asset.Asset);
                await DownloadAsync(uri, destination, asset.Size, report, token);
            }
            else
            {
                var source = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(localManifest))!, asset.Asset);
                await CopyAndVerifySizeAsync(source, destination, asset.Size, report, token);
            }
            return;
        }

        long total = 0;
        foreach (var part in parts)
        {
            token.ThrowIfCancellationRequested();
            var path = destination + ".part-" + Guid.NewGuid().ToString("N");
            try
            {
                if (localManifest is null) await DownloadAsync(ReleaseAsset(version, part.Asset), path, part.Size, received => report(total + received), token);
                else await CopyAndVerifySizeAsync(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(localManifest))!, part.Asset), path, part.Size, received => report(total + received), token);
                await using (var input = File.OpenRead(path))
                {
                    var hash = Convert.ToHexString(await SHA256.HashDataAsync(input, token));
                    if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(hash), Convert.FromHexString(part.Sha256)))
                        throw new InvalidDataException("AI 组件分片 SHA-256 校验失败");
                }
                await using var source = File.OpenRead(path);
                await using var output = new FileStream(destination, total == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write, FileShare.None, 1024 * 1024, true);
                var buffer = new byte[1024 * 1024];
                int count;
                long inPart = 0;
                while ((count = await source.ReadAsync(buffer, token)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, count), token);
                    inPart += count;
                }
                total += inPart;
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }
        if (total != asset.Size) throw new InvalidDataException("AI 组件分片拼接大小不完整");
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
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length != size) throw new InvalidDataException("AI 组件下载大小与清单不一致");
        await using var source = await response.Content.ReadAsStreamAsync(token);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, true);
        var buffer = new byte[1024 * 1024];
        long received = 0;
        int count;
        while ((count = await source.ReadAsync(buffer, token)) > 0)
        {
            received += count;
            if (received > size) throw new InvalidDataException("AI 下载超过清单大小");
            await output.WriteAsync(buffer.AsMemory(0, count), token);
            report(received);
        }
        if (received != size) throw new InvalidDataException("AI 组件下载不完整，请重试");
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
