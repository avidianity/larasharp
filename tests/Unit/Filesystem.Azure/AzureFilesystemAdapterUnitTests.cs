using System.Globalization;
using System.Text;
using Azure.Storage.Blobs;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Filesystem.Drivers;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace Larasharp.Tests.Unit.Filesystem.Azure;

public sealed class AzureFilesystemAdapterUnitTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("", "AZURE_STORAGE_CONNECTION")]
    [InlineData("UseDevelopmentStorage=true", "AZURE_STORAGE_CONTAINER")]
    public void NamedDiskChecksItsSettingsOnDemand(string connection, string setting)
    {
        using var fixture = new Fixture();
        var services = new ServiceCollection().AddSingleton(fixture.Config).AddSingleton(fixture.Clock);
        fixture.Config.Settings.Change<AzureStorageOptions>((_, _) => new(new(connection), null));
        new FilesystemServiceProvider().Register(services);
        new AzureFilesystemServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();
        var manager = provider.GetRequiredService<FilesystemManager>();
        Assert.Equal(setting + " is required.", Assert.Throws<InvalidDataException>(() => manager.Disk("azure")).Message);
    }

    [Fact]
    public async Task ServiceProviderValidatesConfigurationAndPreservesPreRegisteredDriver()
    {
        var module = new AzureFilesystemServiceProvider();
        Assert.Throws<ArgumentNullException>(() => module.Register(null!));

        var preRegistered = new ServiceCollection()
            .AddKeyedSingleton<IFilesystemDriver>("azure", new StubFilesystemDriver());
        module.Register(preRegistered);
        await using (var existing = preRegistered.BuildServiceProvider())
            Assert.IsType<StubFilesystemDriver>(existing.GetRequiredKeyedService<IFilesystemDriver>("azure"));

        var withoutOptions = new ServiceCollection();
        module.Register(withoutOptions);
        await using (var missing = withoutOptions.BuildServiceProvider())
            Assert.Throws<InvalidOperationException>(() => missing.GetRequiredKeyedService<IFilesystemDriver>("azure"));

        using var fixture = new Fixture();
        var noConnection = new ServiceCollection().AddSingleton(fixture.Config);
        module.Register(noConnection);
        await using var unconfigured = noConnection.BuildServiceProvider();
        var error = Assert.Throws<InvalidDataException>(() => unconfigured.GetRequiredKeyedService<IFilesystemDriver>("azure"));
        Assert.Equal("AZURE_STORAGE_CONNECTION is required.", error.Message);

        await File.AppendAllTextAsync(fixture.PathName, "\nFILESYSTEM_DISK=azure\n", Token);
        var settings = ApplicationOptions.Load(fixture.PathName).Settings;
        using var selected = new ServiceCollection().AddSingleton(settings.Get<StorageOptions>()).BuildServiceProvider();
        Assert.Equal("AZURE_STORAGE_CONNECTION is required.", Assert.Throws<InvalidDataException>(() =>
            settings.Get<AzureStorageOptions>().Check(selected)).Message);
    }

    [Theory]
    [InlineData(200, null, HealthStatus.Healthy, false)]
    [InlineData(404, "ContainerNotFound", HealthStatus.Unhealthy, false)]
    [InlineData(403, "AuthorizationFailure", HealthStatus.Unhealthy, true)]
    [InlineData(500, "InternalError", HealthStatus.Unhealthy, true)]
    public async Task HealthCheckMapsHttpResponsesThroughRealBlobPipeline(
        int statusCode,
        string? errorCode,
        HealthStatus expectedStatus,
        bool expectException)
    {
        var transport = new StubTransport(_ => CreateResponse(statusCode, errorCode));
        var storage = CreateStorage(transport);

        var result = await storage.CheckHealthAsync(new HealthCheckContext(), Token);

        Assert.Equal(expectedStatus, result.Status);
        if (expectException)
        {
            var failure = Assert.IsType<global::Azure.RequestFailedException>(result.Exception);
            Assert.Equal(statusCode, failure.Status);
            Assert.Equal($"Azure Storage refused with status {statusCode}. Check AZURE_STORAGE_CONNECTION.", result.Description);
        }
        else
        {
            Assert.Null(result.Exception);
            Assert.Equal(statusCode == 200 ? null : "The container does not exist. Create it, or check AZURE_STORAGE_CONTAINER.", result.Description);
        }
    }

    [Fact]
    public async Task HealthCheckPropagatesCancellationOnlyWhenCallerTokenCancelledAndCatchesOtherFailures()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var cancelledTransport = new StubTransport(_ => throw new OperationCanceledException(cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateStorage(cancelledTransport).CheckHealthAsync(new HealthCheckContext(), cancelled.Token));

        var timeoutTransport = new StubTransport(_ => throw new TaskCanceledException("Internal SDK timeout"));
        var timeoutHealth = await CreateStorage(timeoutTransport).CheckHealthAsync(new HealthCheckContext(), Token);
        Assert.Equal(HealthStatus.Unhealthy, timeoutHealth.Status);
        Assert.IsType<TaskCanceledException>(timeoutHealth.Exception);

        var unexpectedTransport = new StubTransport(_ => throw new InvalidOperationException("Broken pipeline"));
        var unexpectedHealth = await CreateStorage(unexpectedTransport).CheckHealthAsync(new HealthCheckContext(), Token);
        Assert.Equal(HealthStatus.Unhealthy, unexpectedHealth.Status);
        Assert.IsType<InvalidOperationException>(unexpectedHealth.Exception);
        Assert.Equal("Azure Storage does not answer. Check AZURE_STORAGE_CONNECTION.", unexpectedHealth.Description);
    }

    [Fact]
    public async Task BlobOperationsMapPathsVisibilityMetadataIfMatchAndErrorBranches()
    {
        var captured = new List<CapturedRequest>();
        var transport = new StubTransport(request => RouteBlobRequest(request, captured));
        var storage = CreateStorage(transport);

        await Assert.ThrowsAsync<ArgumentNullException>(() => storage.PutAsync("a.txt", null!, Visibility.Private, Token));

        using (var pubStream = new MemoryStream(Encoding.UTF8.GetBytes("hello")))
            await storage.PutAsync("reports/2026/summary.csv", pubStream, Visibility.Public, Token);
        using (var privStream = new MemoryStream(Encoding.UTF8.GetBytes("secret")))
            await storage.PutAsync("vault/key.txt", privStream, Visibility.Private, Token);

        Assert.Equal("account/uploads/reports/2026/summary.csv", captured[0].Path);
        Assert.Equal("public", captured[0].Headers["x-ms-meta-visibility"]);
        Assert.Equal("account/uploads/vault/key.txt", captured[1].Path);
        Assert.Equal("private", captured[1].Headers["x-ms-meta-visibility"]);

        Assert.Null(await storage.GetAsync("missing.txt", publicOnly: true, Token));
        Assert.Null(await storage.GetAsync("nometa.txt", publicOnly: true, Token));

        var withVis = await storage.GetWithVisibilityAsync("nometa.txt", Token);
        Assert.NotNull(withVis);
        await using (withVis.Value.Content.ConfigureAwait(true))
        {
            Assert.Equal(Visibility.Private, withVis.Value.Visibility);
            using var reader = new StreamReader(withVis.Value.Content);
            Assert.Equal("data", await reader.ReadToEndAsync(Token));
        }

        var getCall = captured.Last(static c => c.Method == "GET");
        Assert.Equal("\"etag-nometa\"", getCall.Headers["If-Match"]);

        await Assert.ThrowsAsync<global::Azure.RequestFailedException>(() =>
            storage.GetAsync("forbidden.txt", publicOnly: false, Token));
    }

    private static StubResponse RouteBlobRequest(global::Azure.Core.Request request, List<CapturedRequest> captured)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in request.Headers)
            headers[header.Name] = header.Value;
        captured.Add(new CapturedRequest(request.Method.Method, request.Uri.Path, headers));

        var file = Path.GetFileName(request.Uri.Path);
        return (request.Method.Method, file) switch
        {
            ("PUT", _) => CreateResponse(201, headers: new Dictionary<string, string> { ["ETag"] = "\"v1\"" }),
            ("HEAD", "nometa.txt") => CreateResponse(200, headers: new Dictionary<string, string> { ["ETag"] = "\"etag-nometa\"", ["Content-Length"] = "4" }),
            ("GET", "nometa.txt") => CreateResponse(206, body: "data", headers: new Dictionary<string, string> { ["ETag"] = "\"etag-nometa\"", ["Content-Range"] = "bytes 0-3/4" }),
            ("HEAD", "forbidden.txt") => CreateResponse(403, "AuthorizationFailure"),
            ("GET", "forbidden.txt") => CreateResponse(403, "AuthorizationFailure"),
            _ => CreateResponse(404, "BlobNotFound"),
        };
    }

    private static AzureStorage CreateStorage(global::Azure.Core.Pipeline.HttpPipelineTransport transport)
    {
        var options = new BlobClientOptions
        {
            Transport = transport,
            Retry = { MaxRetries = 0 },
        };
        var service = new BlobServiceClient(new Uri("https://127.0.0.1/account"), options);
        return new AzureStorage(service.GetBlobContainerClient("uploads"));
    }

    private static StubResponse CreateResponse(
        int status,
        string? errorCode = null,
        string? body = null,
        Dictionary<string, string>? headers = null)
    {
        var response = new StubResponse(status);
        if (errorCode is not null)
            response.HeadersBag.Add("x-ms-error-code", errorCode);
        if (headers is not null)
        {
            foreach (var (name, value) in headers)
                response.HeadersBag.Add(name, value);
        }
        if (body is not null)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            response.HeadersBag.Add("Content-Length", bytes.Length.ToString(CultureInfo.InvariantCulture));
            response.ContentStream = new MemoryStream(bytes);
        }
        return response;
    }

    private sealed record CapturedRequest(string Method, string Path, Dictionary<string, string> Headers);

    private sealed class HeaderBag
    {
        private readonly Dictionary<string, List<string>> map = new(StringComparer.OrdinalIgnoreCase);

        public void Add(string name, string value)
        {
            if (!map.TryGetValue(name, out var list))
            {
                list = [];
                map[name] = list;
            }
            list.Add(value);
        }

        public bool Contains(string name) => map.ContainsKey(name);

        public bool Remove(string name) => map.Remove(name);

        public IEnumerable<global::Azure.Core.HttpHeader> Enumerate() =>
            map.SelectMany(static pair => pair.Value.Select(v => new global::Azure.Core.HttpHeader(pair.Key, v)));

        public bool TryGet(string name, out string value)
        {
            if (map.TryGetValue(name, out var list) && list.Count > 0)
            {
                value = string.Join(",", list);
                return true;
            }
            value = string.Empty;
            return false;
        }

        public bool TryGetValues(string name, out IEnumerable<string> values)
        {
            if (map.TryGetValue(name, out var list))
            {
                values = list;
                return true;
            }
            values = [];
            return false;
        }
    }

    private sealed class StubTransport(Func<global::Azure.Core.Request, global::Azure.Response> handler)
        : global::Azure.Core.Pipeline.HttpPipelineTransport
    {
        public override global::Azure.Core.Request CreateRequest() => new StubRequest();

        public override void Process(global::Azure.Core.HttpMessage message) => message.Response = handler(message.Request);

        public override ValueTask ProcessAsync(global::Azure.Core.HttpMessage message)
        {
            message.Response = handler(message.Request);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class StubRequest : global::Azure.Core.Request
    {
        private readonly HeaderBag bag = new();

        public override string ClientRequestId { get; set; } = Guid.NewGuid().ToString("N");
        protected override void AddHeader(string name, string value) => bag.Add(name, value);
        protected override bool ContainsHeader(string name) => bag.Contains(name);
        protected override IEnumerable<global::Azure.Core.HttpHeader> EnumerateHeaders() => bag.Enumerate();
        protected override bool RemoveHeader(string name) => bag.Remove(name);
        protected override bool TryGetHeader(string name, out string value) => bag.TryGet(name, out value);
        protected override bool TryGetHeaderValues(string name, out IEnumerable<string> values) => bag.TryGetValues(name, out values);
        public override void Dispose() { }
    }

    private sealed class StubResponse(int status) : global::Azure.Response
    {
        public HeaderBag HeadersBag { get; } = new();
        public override int Status => status;
        public override string ReasonPhrase => status.ToString(CultureInfo.InvariantCulture);
        public override Stream? ContentStream { get; set; }
        public override string ClientRequestId { get; set; } = string.Empty;
        protected override bool ContainsHeader(string name) => HeadersBag.Contains(name);
        protected override IEnumerable<global::Azure.Core.HttpHeader> EnumerateHeaders() => HeadersBag.Enumerate();
        protected override bool TryGetHeader(string name, out string value) => HeadersBag.TryGet(name, out value);
        protected override bool TryGetHeaderValues(string name, out IEnumerable<string> values) => HeadersBag.TryGetValues(name, out values);
        public override void Dispose() => ContentStream?.Dispose();
    }

    private sealed class StubFilesystemDriver : IFilesystemDriver
    {
        public Task PutAsync(string path, Stream content, Visibility visibility, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken) => Task.FromResult<Stream?>(null);
        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string path, CancellationToken cancellationToken) => Task.FromResult(false);
    }
}
