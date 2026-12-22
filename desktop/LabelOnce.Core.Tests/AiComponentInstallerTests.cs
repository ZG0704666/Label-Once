using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using LabelOnce.Core;
using Xunit;

public sealed class AiComponentInstallerTests : IDisposable
{
    readonly string folder = Path.Combine(Path.GetTempPath(), "LabelOnce-components-" + Guid.NewGuid().ToString("N"));
    string Source => Path.Combine(folder, "source");
    string Installed => Path.Combine(folder, "installed");
    public AiComponentInstallerTests() => Directory.CreateDirectory(Source);
    public void Dispose() => Directory.Delete(folder, recursive: true);

    ComponentAsset Zip(string name, params (string Path, string Content)[] files)
    {
        string path = Path.Combine(Source, name);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            foreach (var file in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(file.Path).Open());
                writer.Write(file.Content);
            }
        using var read = File.OpenRead(path);
        using var archive = new ZipArchive(read, ZipArchiveMode.Read);
        return new(name, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), new FileInfo(path).Length, archive.Entries.Sum(e => e.Length));
    }

    string Manifest(ComponentAsset runtime, ComponentAsset? weights = null, string? modelscopeRepo = null)
    {
        var path = Path.Combine(Source, "ai-runtime-manifest.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new ComponentManifest(1, "v1.0.0", runtime, weights, modelscopeRepo, modelscopeRepo is null ? null : "master")));
        return path;
    }

    AiComponentInstaller Installer(Func<string, CancellationToken, Task>? probe = null) =>
        new(Installed, validateBackend: probe ?? ((_, _) => Task.CompletedTask));

    static bool IsManifestRequest(HttpRequestMessage request) =>
        request.RequestUri!.AbsoluteUri.Contains("ai-runtime-manifest.json", StringComparison.Ordinal);

    [Fact]
    public async Task InstallsWeightsAndActivatesOnlyAfterSuccessfulProbe()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake"));
        var weights = Zip("weights.zip", ("sam/sam2_t.pt", "weights"));
        var manifest = Manifest(runtime, weights);
        bool probed = false;
        var installer = Installer((path, _) =>
        {
            Assert.Null(Installer().ActiveBackend());
            Assert.True(File.Exists(path));
            probed = true;
            return Task.CompletedTask;
        });
        var target = await installer.InstallAsync(true, localManifest: manifest);
        Assert.True(probed);
        Assert.Equal(Path.Combine(target, "backend", "backend.exe"), installer.ActiveBackend());
        Assert.True(File.Exists(Path.Combine(target, "sam", "sam2_t.pt")));
        Assert.Empty(Directory.GetDirectories(Installed, ".install-*"));
    }

    [Fact]
    public async Task FailedHashOrProbeKeepsPreviouslyActiveRuntime()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake"));
        var installer = Installer();
        var manifest = Manifest(runtime);
        var previous = await installer.InstallAsync(false, localManifest: manifest);
        var expected = Path.Combine(previous, "backend", "backend.exe");
        Manifest(runtime with { Sha256 = new string('0', 64) });
        await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(false, localManifest: manifest));
        Assert.Equal(expected, installer.ActiveBackend());
        Manifest(runtime);
        await Assert.ThrowsAsync<IOException>(() => Installer((_, _) => throw new IOException("failed probe")).InstallAsync(false, localManifest: manifest));
        Assert.Equal(expected, installer.ActiveBackend());
        Assert.Empty(Directory.GetDirectories(Installed, ".install-*"));
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("/outside.txt")]
    [InlineData("C:/outside.txt")]
    [InlineData("backend/file:stream")]
    public async Task RejectsUnsafeArchivePaths(string name)
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake"), (name, "bad"));
        var installer = Installer();
        await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(false, localManifest: Manifest(runtime)));
        Assert.Null(installer.ActiveBackend());
        Assert.False(File.Exists(Path.Combine(Installed, "outside.txt")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsSizeMismatches(bool compressed)
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake"));
        runtime = compressed ? runtime with { Size = runtime.Size + 1 } : runtime with { UnpackedSize = runtime.UnpackedSize - 1 };
        await Assert.ThrowsAsync<InvalidDataException>(() => Installer().InstallAsync(false, localManifest: Manifest(runtime)));
        Assert.Null(Installer().ActiveBackend());
    }

    [Fact]
    public async Task CancelledProbeDoesNotActivateOrLeaveStagingDirectory()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake"));
        using var cancel = new CancellationTokenSource();
        var installer = Installer((_, token) => { cancel.Cancel(); token.ThrowIfCancellationRequested(); return Task.CompletedTask; });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installer.InstallAsync(false, cancellationToken: cancel.Token, localManifest: Manifest(runtime)));
        Assert.Null(installer.ActiveBackend());
        Assert.Empty(Directory.GetDirectories(Installed, ".install-*"));
    }

    [Fact]
    public async Task RuntimeOnlyDoesNotRequireWeightsAndVersionsAreImmutable()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake"));
        var installer = Installer();
        string manifest = Manifest(runtime);
        var first = await installer.InstallAsync(false, localManifest: manifest);
        var second = await installer.InstallAsync(false, localManifest: manifest);
        Assert.NotEqual(first, second);
        Assert.True(Directory.Exists(first));
        await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(true, localManifest: manifest));
    }

    [Fact]
    public async Task InstallsIntoUserSelectedComponentDirectory()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake"));
        string selectedRoot = Path.Combine(folder, "custom-ai-drive", "components");
        var installer = new AiComponentInstaller(selectedRoot, validateBackend: (_, _) => Task.CompletedTask);
        var installed = await installer.InstallAsync(false, localManifest: Manifest(runtime));
        Assert.StartsWith(selectedRoot, installed, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(installed, "backend", "backend.exe"), installer.ActiveBackend());
    }

    [Fact]
    public async Task DownloadUsesVersionPinnedReleaseAsset()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake"));
        var manifest = Manifest(runtime);
        var requested = new List<string>();
        using var client = new HttpClient(new FakeHandler(request =>
        {
            requested.Add(request.RequestUri!.AbsoluteUri);
            var data = File.ReadAllBytes(IsManifestRequest(request) ? manifest : Path.Combine(Source, runtime.Asset));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
        }));
        var installer = new AiComponentInstaller(Installed, client, (_, _) => Task.CompletedTask);
        var progress = new RecordingProgress();
        await installer.InstallAsync(false, progress);
        Assert.Contains("modelscope.cn/api/v1/models/ZG0704666/label-once-ai-runtime/repo?Revision=master&FilePath=ai-runtime-manifest.json", requested[0]);
        Assert.EndsWith("download/v1.0.0/runtime.zip", requested[1]);
        Assert.Equal(2, requested.Count);
        Assert.NotNull(installer.ActiveBackend());
        Assert.Contains(progress.Items, item => item.Stage.EndsWith("runtime.zip", StringComparison.Ordinal) && item.Fraction > 0);
    }

    [Fact]
    public async Task FallsBackToGitHubWhenModelScopeManifestIsUnavailable()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake"));
        var manifest = Manifest(runtime);
        var requested = new List<string>();
        using var client = new HttpClient(new FakeHandler(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            requested.Add(url);
            if (url.Contains("modelscope.cn", StringComparison.Ordinal)) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (url.Contains("ai-runtime-manifest.json", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(manifest)) };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(Path.Combine(Source, runtime.Asset))) };
        }));
        var installer = new AiComponentInstaller(Installed, client, (_, _) => Task.CompletedTask);
        await installer.InstallAsync(false);
        Assert.Contains(requested, url => url.Contains("modelscope.cn/api/v1/models/ZG0704666/label-once-ai-runtime", StringComparison.Ordinal));
        Assert.Contains(requested, url => url.Contains("github.com/ZG0704666/Label-Once/releases/latest/download/ai-runtime-manifest.json", StringComparison.Ordinal));
        Assert.NotNull(installer.ActiveBackend());
    }

    [Fact]
    public void ModelScopeDefaultsMatchVerifiedRemoteFiles()
    {
        var sam = Assert.Single(AiComponentInstaller.DefaultModelFiles, file => file.Path == "sam/sam2.1_t.pt");
        Assert.Equal(156008466, sam.Size);
        Assert.Equal("7402E0D864FA82708A20FBD15BC84245C2F26DFF0EB43A4B5B93452DEB34BE69", sam.Sha256);
        Assert.Equal("KyanChen/sam2.1-hiera-tiny", sam.ModelScopeRepo);
        Assert.Equal("sam2.1_hiera_tiny.pt", sam.ModelScopePath);

        var yolo = Assert.Single(AiComponentInstaller.DefaultModelFiles, file => file.Path == "models/yolo11n.pt");
        Assert.Equal(5613764, yolo.Size);
        Assert.Equal("0EBBC80D4A7680D14987A577CD21342B65ECFD94632BD9A8DA63AE6417644EE1", yolo.Sha256);
        Assert.Equal("yolo_master/YOLO11", yolo.ModelScopeRepo);
        Assert.Equal("yolo11n.pt", yolo.ModelScopePath);
    }

    [Fact]
    public async Task GitHubManifestAndModelScopeRuntimeWorkWithoutGitHubRuntimeRequest()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake")) with { ModelScopePath = "releases/v1.0.0/runtime.zip" };
        var manifest = Manifest(runtime, modelscopeRepo: "owner/runtime-mirror");
        int githubRuntimeRequests = 0;
        int githubManifestRequests = 0;
        using var client = new HttpClient(new FakeHandler(request =>
        {
            if (IsManifestRequest(request))
            {
                githubManifestRequests++;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(manifest)) };
            }
            if (request.RequestUri!.Host.Contains("modelscope", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(Path.Combine(Source, runtime.Asset))) };
            githubRuntimeRequests++;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        var installer = new AiComponentInstaller(Installed, client, (_, _) => Task.CompletedTask);
        await installer.InstallAsync(false);
        Assert.Equal(1, githubManifestRequests);
        Assert.Equal(0, githubRuntimeRequests);
        Assert.NotNull(installer.ActiveBackend());
    }

    [Fact]
    public async Task DownloadsPinnedModelFilesFromTheirOwnModelScopeRepositories()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake")) with { ModelScopePath = "releases/v1.0.0/runtime.zip" };
        byte[] modelBytes = [1, 3, 3, 7, 9];
        var model = new RemoteModelFile("sam/sam2_t.pt", Convert.ToHexString(SHA256.HashData(modelBytes)), modelBytes.Length,
            "trusted/model-mirror", "abc123", "weights/sam2_t.pt", "https://github.com/example/model.pt");
        var manifestPath = Path.Combine(Source, "ai-runtime-manifest.json");
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(new ComponentManifest(1, "v1.0.0", runtime, null,
            null, null, [model])));
        var requested = new List<string>();
        using var client = new HttpClient(new FakeHandler(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            requested.Add(url);
            byte[] data = url.Contains("ai-runtime-manifest.json", StringComparison.Ordinal)
                ? File.ReadAllBytes(manifestPath)
                : url.Contains("runtime.zip", StringComparison.Ordinal)
                    ? File.ReadAllBytes(Path.Combine(Source, runtime.Asset))
                    : modelBytes;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
        }));
        var installer = new AiComponentInstaller(Installed, client, (_, _) => Task.CompletedTask);
        string installed = await installer.InstallAsync(true);
        Assert.Contains(requested, url => url.Contains("trusted/model-mirror", StringComparison.Ordinal) && url.Contains("weights%2Fsam2_t.pt", StringComparison.Ordinal));
        Assert.Equal(modelBytes, File.ReadAllBytes(Path.Combine(installed, "sam", "sam2_t.pt")));
    }

    [Fact]
    public async Task ModelHashMismatchFallsBackToOfficialFile()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake")) with { ModelScopePath = "releases/v1.0.0/runtime.zip" };
        byte[] modelBytes = [9, 8, 7, 6];
        var model = new RemoteModelFile("models/yolo11n.pt", Convert.ToHexString(SHA256.HashData(modelBytes)), modelBytes.Length,
            "trusted/yolo-mirror", "master", "yolo11n.pt", "https://github.com/ultralytics/assets/releases/download/v1/yolo11n.pt");
        var manifestPath = Path.Combine(Source, "ai-runtime-manifest.json");
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(new ComponentManifest(1, "v1.0.0", runtime, null,
            null, null, [model])));
        var sources = new List<string>();
        using var client = new HttpClient(new FakeHandler(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            sources.Add(url);
            if (url.Contains("ai-runtime-manifest.json", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(manifestPath)) };
            if (url.Contains("runtime.zip", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(Path.Combine(Source, runtime.Asset))) };
            return new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(url.Contains("modelscope.cn", StringComparison.Ordinal) ? [0, 0, 0] : modelBytes) };
        }));
        var installer = new AiComponentInstaller(Installed, client, (_, _) => Task.CompletedTask);
        string installed = await installer.InstallAsync(true);
        Assert.Contains(sources, url => url.Contains("modelscope.cn", StringComparison.Ordinal) && url.Contains("trusted/yolo-mirror", StringComparison.Ordinal));
        Assert.Contains(sources, url => url.StartsWith("https://github.com/ultralytics/assets/", StringComparison.Ordinal));
        Assert.Equal(modelBytes, File.ReadAllBytes(Path.Combine(installed, "models", "yolo11n.pt")));
    }

    [Fact]
    public async Task GitHubManifestStillUsesModelScopeRuntimeAssets()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake")) with { ModelScopePath = "releases/v1.0.0/runtime.zip" };
        var manifest = Manifest(runtime, modelscopeRepo: "owner/runtime-mirror");
        int githubManifestRequests = 0;
        using var client = new HttpClient(new FakeHandler(request =>
        {
            if (IsManifestRequest(request))
            {
                githubManifestRequests++;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(manifest)) };
            }
            Assert.Contains("modelscope.cn", request.RequestUri!.Host);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(Path.Combine(Source, runtime.Asset))) };
        }));
        var installer = new AiComponentInstaller(Installed, client, (_, _) => Task.CompletedTask);
        await installer.InstallAsync(false);
        Assert.Equal(1, githubManifestRequests);
        Assert.NotNull(installer.ActiveBackend());
    }

    [Fact]
    public async Task ReassemblesSha256CheckedReleasePartsBeforeExtracting()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake"));
        var bytes = File.ReadAllBytes(Path.Combine(Source, runtime.Asset));
        int mid = bytes.Length / 2;
        var first = bytes[..mid];
        var second = bytes[mid..];
        File.WriteAllBytes(Path.Combine(Source, "runtime.zip.001"), first);
        File.WriteAllBytes(Path.Combine(Source, "runtime.zip.002"), second);
        runtime = runtime with
        {
            Parts = [
                new("runtime.zip.001", Convert.ToHexString(SHA256.HashData(first)), first.Length),
                new("runtime.zip.002", Convert.ToHexString(SHA256.HashData(second)), second.Length)
            ]
        };
        var installer = Installer();
        var progress = new RecordingProgress();
        var target = await installer.InstallAsync(false, progress, localManifest: Manifest(runtime));
        Assert.True(File.Exists(Path.Combine(target, "backend", "backend.exe")));
        Assert.NotNull(installer.ActiveBackend());
        Assert.Contains(progress.Items, item => item.Stage.EndsWith("runtime.zip", StringComparison.Ordinal) && item.Fraction > 0 && item.Fraction <= .75);
    }

    [Fact]
    public async Task RejectsTamperedReleasePartAndKeepsActiveBackend()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake"));
        var previous = await Installer().InstallAsync(false, localManifest: Manifest(runtime));
        var bytes = File.ReadAllBytes(Path.Combine(Source, runtime.Asset));
        var mid = bytes.Length / 2;
        var part = bytes[..mid];
        var tail = bytes[mid..];
        File.WriteAllBytes(Path.Combine(Source, "tampered.part"), part);
        File.WriteAllBytes(Path.Combine(Source, "tail.part"), tail);
        runtime = runtime with { Parts = [
            new("tampered.part", new string('0', 64), part.Length),
            new("tail.part", Convert.ToHexString(SHA256.HashData(tail)), tail.Length)
        ] };
        var installer = Installer();
        await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(false, localManifest: Manifest(runtime)));
        Assert.Equal(Path.Combine(previous, "backend", "backend.exe"), installer.ActiveBackend());
    }

    [Fact]
    public async Task DownloadFailureLeavesExistingActiveRuntime()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake"));
        var manifest = Manifest(runtime);
        var previous = await Installer().InstallAsync(false, localManifest: manifest);
        using var client = new HttpClient(new FakeHandler(request => IsManifestRequest(request)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(manifest)) }
            : new HttpResponseMessage(HttpStatusCode.NotFound)));
        var installer = new AiComponentInstaller(Installed, client, (_, _) => Task.CompletedTask);
        await Assert.ThrowsAsync<HttpRequestException>(() => installer.InstallAsync(false));
        Assert.Equal(Path.Combine(previous, "backend", "backend.exe"), installer.ActiveBackend());
    }

    [Fact]
    public async Task ModelScopeIsUsedByDefaultAndGitHubRemainsTheFallback()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake")) with { ModelScopePath = "releases/v1.0.0/runtime.zip" };
        var manifest = Manifest(runtime, modelscopeRepo: "owner/labelonce-ai");
        var requests = new List<string>();
        bool modelscopeUserAgentMissing = false;
        using var client = new HttpClient(new FakeHandler(request =>
        {
            if (request.RequestUri!.Host.EndsWith("modelscope.cn", StringComparison.OrdinalIgnoreCase) &&
                !request.Headers.UserAgent.Any(agent => agent.Product?.Name == "LabelOnce"))
            {
                modelscopeUserAgentMissing = true;
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            requests.Add(request.RequestUri!.AbsoluteUri);
            if (requests.Count == 1) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(manifest)) };
            return request.RequestUri.AbsoluteUri.Contains("/api/v1/models/owner/labelonce-ai/repo?", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(Path.Combine(Source, runtime.Asset))) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        await new AiComponentInstaller(Installed, client, (_, _) => Task.CompletedTask).InstallAsync(false);
        Assert.Contains(requests, uri => uri.Contains("FilePath=releases%2Fv1.0.0%2Fruntime.zip", StringComparison.Ordinal));
        Assert.DoesNotContain(requests, uri => uri.Contains("download/v1.0.0/runtime.zip", StringComparison.Ordinal));
        Assert.False(modelscopeUserAgentMissing);
    }

    [Fact]
    public async Task MissingModelScopeAssetFallsBackToVerifiedGitHubAsset()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake")) with { ModelScopePath = "releases/v1.0.0/runtime.zip" };
        var manifest = Manifest(runtime, modelscopeRepo: "owner/labelonce-ai");
        var requests = new List<string>();
        using var client = new HttpClient(new FakeHandler(request =>
        {
            requests.Add(request.RequestUri!.AbsoluteUri);
            if (requests.Count == 1) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(manifest)) };
            if (request.RequestUri.AbsoluteUri.Contains("/api/v1/models/owner/labelonce-ai/repo?", StringComparison.Ordinal)) return new HttpResponseMessage(HttpStatusCode.NotFound);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(Path.Combine(Source, runtime.Asset))) };
        }));
        await new AiComponentInstaller(Installed, client, (_, _) => Task.CompletedTask).InstallAsync(false);
        Assert.Contains(requests, uri => uri.Contains("/api/v1/models/owner/labelonce-ai/repo?", StringComparison.Ordinal));
        Assert.Contains(requests, uri => uri.Contains("download/v1.0.0/runtime.zip", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ClearsPartialFromPrimaryBeforeTryingFallbackSource()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake")) with { ModelScopePath = "releases/v1.0.0/runtime.zip" };
        var manifest = Manifest(runtime, modelscopeRepo: "owner/runtime-mirror");
        string downloadRoot = Path.Combine(Installed, ".downloads", "v1.0.0");
        Directory.CreateDirectory(downloadRoot);
        string partial = Path.Combine(downloadRoot, runtime.Sha256.ToLowerInvariant() + ".blob.partial");
        File.WriteAllBytes(partial, [1, 2, 3, 4]);
        long? githubRangeStart = -1;
        using var client = new HttpClient(new FakeHandler(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url.Contains("ai-runtime-manifest.json", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(manifest)) };
            if (url.Contains("/api/v1/models/owner/runtime-mirror/repo?", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            githubRangeStart = request.Headers.Range?.Ranges.Single().From;
            return new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(File.ReadAllBytes(Path.Combine(Source, runtime.Asset))) };
        }));
        var installer = new AiComponentInstaller(Installed, client, (_, _) => Task.CompletedTask);
        await installer.InstallAsync(false);
        Assert.Null(githubRangeStart);
        Assert.NotNull(installer.ActiveBackend());
    }

    [Fact]
    public async Task GitHubSourcePreferenceUsesGitHubForRuntimeAsset()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake")) with { ModelScopePath = "releases/v1.0.0/runtime.zip" };
        var manifest = Manifest(runtime, modelscopeRepo: "owner/runtime-mirror");
        var requested = new List<string>();
        using var client = new HttpClient(new FakeHandler(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            requested.Add(url);
            if (url.Contains("ai-runtime-manifest.json", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(manifest)) };
            if (url.Contains("/api/v1/models/owner/runtime-mirror/repo?", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(Path.Combine(Source, runtime.Asset))) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        await new AiComponentInstaller(Installed, client, (_, _) => Task.CompletedTask).InstallAsync(false, source: "GitHub");
        Assert.StartsWith("https://www.modelscope.cn/", requested[0]);
        Assert.Contains(requested, url => url.EndsWith("download/v1.0.0/runtime.zip", StringComparison.Ordinal));
        Assert.Contains(requested, url => url.Contains("/api/v1/models/owner/runtime-mirror/repo?", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TamperedRuntimeFromBothSourcesIsRejectedAndNeverActivated()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake")) with { ModelScopePath = "releases/v1.0.0/runtime.zip" };
        var manifest = Manifest(runtime, modelscopeRepo: "owner/runtime-mirror");
        using var client = new HttpClient(new FakeHandler(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url.Contains("ai-runtime-manifest.json", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(manifest)) };
            byte[] tampered = File.ReadAllBytes(Path.Combine(Source, runtime.Asset));
            tampered[0] ^= 0xFF;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(tampered) };
        }));
        var installer = new AiComponentInstaller(Installed, client, (_, _) => Task.CompletedTask);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(false));
        Assert.Contains("SHA-256 校验失败", error.Message, StringComparison.Ordinal);
        Assert.Null(installer.ActiveBackend());
        Assert.Empty(Directory.GetFiles(Path.Combine(Installed, ".downloads", "v1.0.0"), "*.blob"));
        Assert.Empty(Directory.GetFiles(Path.Combine(Installed, ".downloads", "v1.0.0"), "*.partial"));
    }

    [Fact]
    public async Task ResumesPartialReleaseDownloadWithRangeRequest()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake"));
        var manifest = Manifest(runtime);
        var bytes = File.ReadAllBytes(Path.Combine(Source, runtime.Asset));
        var split = bytes.Length / 2;
        int attempts = 0;
        long? resumedFrom = null;
        using var client = new HttpClient(new FakeHandler(request =>
        {
            if (IsManifestRequest(request))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(manifest)) };
            attempts++;
            if (request.Headers.Range is null)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new NonSeekableStream(bytes[..split])) };
            resumedFrom = request.Headers.Range.Ranges.Single().From;
            var start = checked((int)(resumedFrom ?? throw new InvalidOperationException("range start missing")));
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(bytes[start..]) };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, bytes.Length - 1, bytes.Length);
            return response;
        }));
        var installer = new AiComponentInstaller(Installed, client, (_, _) => Task.CompletedTask);
        await installer.InstallAsync(false);
        Assert.Equal(split, resumedFrom);
        Assert.Equal(2, attempts);
        Assert.NotNull(installer.ActiveBackend());
    }

    [Fact]
    public async Task ServerIgnoringRangeRestartsWithoutAppendingDuplicateBytes()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake"));
        var manifest = Manifest(runtime);
        var bytes = File.ReadAllBytes(Path.Combine(Source, runtime.Asset));
        var cache = Path.Combine(Installed, ".downloads", "v1.0.0");
        Directory.CreateDirectory(cache);
        File.WriteAllBytes(Path.Combine(cache, runtime.Sha256.ToLowerInvariant() + ".blob.partial"), bytes[..15]);
        bool rangeRequested = false;
        using var client = new HttpClient(new FakeHandler(request =>
        {
            if (IsManifestRequest(request))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(manifest)) };
            rangeRequested = request.Headers.Range?.Ranges.Single().From == 15;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        }));
        var installer = new AiComponentInstaller(Installed, client, (_, _) => Task.CompletedTask);
        await installer.InstallAsync(false);
        Assert.True(rangeRequested);
        Assert.NotNull(installer.ActiveBackend());
    }

    [Fact]
    public async Task TransientServerFailureRetriesAndInstalls()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake"));
        var manifest = Manifest(runtime);
        int attempts = 0;
        using var client = new HttpClient(new FakeHandler(request =>
        {
            if (IsManifestRequest(request))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(manifest)) };
            return ++attempts < 3 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(Path.Combine(Source, runtime.Asset))) };
        }));
        var installer = new AiComponentInstaller(Installed, client, (_, _) => Task.CompletedTask);
        await installer.InstallAsync(false);
        Assert.Equal(3, attempts);
        Assert.NotNull(installer.ActiveBackend());
    }

    [Fact]
    public async Task RuntimeAndWeightsProgressNeverMovesBackwards()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake"));
        var weights = Zip("weights.zip", ("sam/sam2_t.pt", "weights"));
        var progress = new RecordingProgress();
        await Installer().InstallAsync(true, progress, localManifest: Manifest(runtime, weights));
        var fractions = progress.Items.Select(p => p.Fraction).ToArray();
        Assert.Equal(fractions.OrderBy(x => x).ToArray(), fractions);
        Assert.Equal(1, fractions[^1]);
    }

    sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(respond(request));
    }

    sealed class NonSeekableStream(byte[] bytes) : Stream
    {
        readonly MemoryStream inner = new(bytes);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer[..Math.Min(buffer.Length, 7)], cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }

    sealed class RecordingProgress : IProgress<ComponentProgress>
    {
        public List<ComponentProgress> Items { get; } = [];
        public void Report(ComponentProgress value) => Items.Add(value);
    }
}
