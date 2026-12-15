using System.IO.Compression;
using System.Net;
using System.Net.Http;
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

    string Manifest(ComponentAsset runtime, ComponentAsset? weights = null)
    {
        var path = Path.Combine(Source, "ai-runtime-manifest.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new ComponentManifest(1, "v1.0.0", runtime, weights)));
        return path;
    }

    AiComponentInstaller Installer(Func<string, CancellationToken, Task>? probe = null) =>
        new(Installed, validateBackend: probe ?? ((_, _) => Task.CompletedTask));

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
    public async Task DownloadUsesVersionPinnedReleaseAsset()
    {
        var runtime = Zip("runtime.zip", ("backend/backend.exe", "fake"));
        var manifest = Manifest(runtime);
        var requested = new List<string>();
        using var client = new HttpClient(new FakeHandler(request =>
        {
            requested.Add(request.RequestUri!.AbsoluteUri);
            var data = File.ReadAllBytes(requested.Count == 1 ? manifest : Path.Combine(Source, runtime.Asset));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
        }));
        var installer = new AiComponentInstaller(Installed, client, (_, _) => Task.CompletedTask);
        var progress = new RecordingProgress();
        await installer.InstallAsync(false, progress);
        Assert.EndsWith("latest/download/ai-runtime-manifest.json", requested[0]);
        Assert.EndsWith("download/v1.0.0/runtime.zip", requested[1]);
        Assert.NotNull(installer.ActiveBackend());
        Assert.Contains(progress.Items, item => item.Stage == "下载 runtime.zip" && item.Fraction > 0);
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
        Assert.Contains(progress.Items, item => item.Stage == "下载 runtime.zip" && item.Fraction > 0 && item.Fraction <= .75);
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
        using var client = new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var installer = new AiComponentInstaller(Installed, client, (_, _) => Task.CompletedTask);
        await Assert.ThrowsAsync<HttpRequestException>(() => installer.InstallAsync(false));
        Assert.Equal(Path.Combine(previous, "backend", "backend.exe"), installer.ActiveBackend());
    }

    sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(respond(request));
    }

    sealed class RecordingProgress : IProgress<ComponentProgress>
    {
        public List<ComponentProgress> Items { get; } = [];
        public void Report(ComponentProgress value) => Items.Add(value);
    }
}
