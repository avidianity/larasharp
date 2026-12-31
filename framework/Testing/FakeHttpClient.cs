using Larasharp.Framework.Http.Bootstrap;
using Larasharp.Framework.Http.Client;
using Larasharp.Framework.Http.ContentNegotiation;
using Larasharp.Framework.Http.Contracts;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Testing;

/// <summary>Records and stubs outbound HTTP requests, like Laravel's <c>Http::fake()</c>.</summary>
[SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "Fluent HTTP fake intentionally accepts string URLs and URL patterns.")]
public sealed class FakeHttpClient : HttpClientBase, IDisposable
{
    private readonly Lock gate = new();
    private readonly List<RecordedHttpRequest> recorded = [];
    private readonly List<(string Pattern, Func<HttpResponseMessage> Factory)> patterns = [];
    private readonly List<string> allowedStrayPatterns = [];
    private readonly Queue<Func<RecordedHttpRequest, HttpResponseMessage>> sequence = new();
    private readonly JsonSerializerOptions jsonOptions;
    private readonly TimeProvider time;
    private readonly Handler handler;
    private readonly HttpClient client;
    private bool sequenceConfigured;
    private bool preventStrayRequests;
    private Func<RecordedHttpRequest, CancellationToken, Task<HttpResponseMessage>>? fallback;

    /// <summary>Initializes a new instance of the <see cref="FakeHttpClient"/> class.</summary>
    public FakeHttpClient(TimeProvider? time = null)
    {
        this.time = time ?? TimeProvider.System;
        jsonOptions = new JsonSerializerOptions();
        HttpKernel.Json(jsonOptions);
        handler = new Handler(this);
        client = new HttpClient(handler, disposeHandler: false);
    }

    /// <summary>Gets all recorded outbound HTTP requests in send order.</summary>
    public IReadOnlyList<RecordedHttpRequest> Recorded
    {
        get
        {
            lock (gate)
                return [.. recorded];
        }
    }

    /// <summary>Replaces <see cref="IHttpClient"/> in DI with a shared <see cref="FakeHttpClient"/>.</summary>
    public static FakeHttpClient Register(IServiceCollection services, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var fake = new FakeHttpClient(time);
        try
        {
            FakeRegistration.RegisterShared<IHttpClient, FakeHttpClient>(services, fake);
            return fake;
        }
        catch
        {
            fake.Dispose();
            throw;
        }
    }

    /// <summary>Stubs all unmatched requests with the supplied synchronous handler.</summary>
    public FakeHttpClient Respond(Func<RecordedHttpRequest, HttpResponseMessage> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Respond((request, _) => Task.FromResult(handler(request)));
    }

    /// <summary>Stubs all unmatched requests with the supplied asynchronous handler.</summary>
    public FakeHttpClient Respond(Func<RecordedHttpRequest, CancellationToken, Task<HttpResponseMessage>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (gate)
            fallback = handler;
        return this;
    }

    /// <summary>Stubs requests matching <paramref name="urlPattern"/> (supporting <c>*</c> wildcards) with a snapshot of <paramref name="response"/>.</summary>
    public FakeHttpClient Respond(string urlPattern, HttpResponseMessage response)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(urlPattern);
        ArgumentNullException.ThrowIfNull(response);
        var factory = FakeHttpStub.Snapshot(response);
        lock (gate)
            patterns.Add((urlPattern, factory));
        return this;
    }

    /// <summary>Stubs requests with a JSON response serialized with <see cref="HttpKernel.Json"/> rules.</summary>
    public FakeHttpClient RespondJson(object? payload, HttpStatusCode status = HttpStatusCode.OK)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, payload?.GetType() ?? typeof(object), jsonOptions);
        return Respond(_ =>
        {
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return new HttpResponseMessage(status) { Content = content };
        });
    }

    /// <summary>Stubs requests with a TOON response encoded with <see cref="HttpKernel.Json"/> rules.</summary>
    public FakeHttpClient RespondToon(object? payload, HttpStatusCode status = HttpStatusCode.OK)
    {
        var bytes = Encoding.UTF8.GetBytes(ToonCodec.Encode(payload, jsonOptions));
        return Respond(_ =>
        {
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue(MediaTypes.Toon) { CharSet = "utf-8" };
            return new HttpResponseMessage(status) { Content = content };
        });
    }

    /// <summary>Stubs requests with a text response.</summary>
    public FakeHttpClient RespondText(string body, HttpStatusCode status = HttpStatusCode.OK, string mediaType = "text/plain")
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaType);
        return Respond(_ => new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, MediaTypeHeaderValue.Parse(mediaType)),
        });
    }

    /// <summary>Queues an ordered sequence of response handlers for consecutive requests.</summary>
    public FakeHttpClient RespondSequence(params Func<RecordedHttpRequest, HttpResponseMessage>[] sequence)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        if (sequence.Any(item => item is null))
            throw new ArgumentException("Response sequence handlers must not be null.", nameof(sequence));

        lock (gate)
        {
            sequenceConfigured = true;
            foreach (var item in sequence)
                this.sequence.Enqueue(item);
        }

        return this;
    }

    /// <summary>Stubs requests to throw the supplied exception.</summary>
    public FakeHttpClient Throw(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return Respond((_, _) => Task.FromException<HttpResponseMessage>(exception));
    }

    /// <summary>Throws an <see cref="InvalidOperationException"/> when an unmatched outbound HTTP request is sent.</summary>
    public FakeHttpClient PreventStrayRequests(bool prevent = true)
    {
        lock (gate)
            preventStrayRequests = prevent;
        return this;
    }

    /// <summary>Allows unmatched outbound HTTP requests matching <paramref name="urlPatterns"/>, or all requests when empty.</summary>
    public FakeHttpClient AllowStrayRequests(params string[] urlPatterns)
    {
        ArgumentNullException.ThrowIfNull(urlPatterns);
        foreach (var pattern in urlPatterns)
            ArgumentException.ThrowIfNullOrWhiteSpace(pattern);

        lock (gate)
        {
            if (urlPatterns.Length == 0)
            {
                preventStrayRequests = false;
                allowedStrayPatterns.Clear();
            }
            else
            {
                preventStrayRequests = true;
                allowedStrayPatterns.AddRange(urlPatterns);
            }
        }

        return this;
    }

    /// <summary>Throws unless a recorded request satisfies <paramref name="predicate"/>.</summary>
    public void AssertSent(Func<RecordedHttpRequest, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        FakeCheck.That(Recorded.Any(predicate), "Expected matching HTTP request to be sent.");
    }

    /// <summary>Throws unless the exact recorded requests satisfy <paramref name="predicates"/> in send order.</summary>
    public void AssertSentInOrder(params Func<RecordedHttpRequest, bool>[] predicates)
    {
        ArgumentNullException.ThrowIfNull(predicates);
        if (predicates.Any(predicate => predicate is null))
            throw new ArgumentException("Order predicates must not be null.", nameof(predicates));

        var actual = Recorded;
        FakeCheck.That(
            actual.Count == predicates.Length,
            $"Expected {predicates.Length} HTTP request(s) in order, found {actual.Count}.");

        for (var i = 0; i < predicates.Length; i++)
        {
            FakeCheck.That(
                predicates[i](actual[i]),
                $"HTTP request at index {i} ({actual[i].Method} {actual[i].Uri}) did not match expected predicate.");
        }
    }

    /// <summary>Throws unless the exact number of requests was sent.</summary>
    public void AssertSentCount(int expected)
    {
        var actual = Recorded.Count;
        FakeCheck.That(actual == expected, $"Expected {expected} HTTP request(s), found {actual}.");
    }

    /// <summary>Throws if any recorded request satisfies <paramref name="predicate"/>.</summary>
    public void AssertNotSent(Func<RecordedHttpRequest, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        FakeCheck.That(!Recorded.Any(predicate), "Unexpected matching HTTP request was sent.");
    }

    /// <summary>Throws if any HTTP request was sent.</summary>
    public void AssertNothingSent()
    {
        var actual = Recorded.Count;
        FakeCheck.That(actual == 0, $"Expected no HTTP requests, found {actual}.");
    }

    public override PendingHttpRequest Request(string? clientName = null) =>
        new(_ => client, jsonOptions, time, clientName);

    public void Dispose()
    {
        client.Dispose();
        handler.Dispose();
    }

    private async Task<HttpResponseMessage> DispatchAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = await FakeHttpStub.RecordAsync(request, cancellationToken).ConfigureAwait(false);
        Func<RecordedHttpRequest, CancellationToken, Task<HttpResponseMessage>> handler;
        lock (gate)
        {
            handler = ResolveHandler(snapshot);
            recorded.Add(snapshot);
        }

        var response = await handler(snapshot, cancellationToken).ConfigureAwait(false);
        response.RequestMessage ??= request;
        return response;
    }

    private Func<RecordedHttpRequest, CancellationToken, Task<HttpResponseMessage>> ResolveHandler(RecordedHttpRequest request)
    {
        foreach (var (pattern, factory) in patterns)
        {
            if (FakeHttpStub.Matches(pattern, request.Uri))
                return (_, _) => Task.FromResult(factory());
        }

        if (sequence.Count > 0)
        {
            var next = sequence.Dequeue();
            return (recordedRequest, _) => Task.FromResult(next(recordedRequest));
        }

        if (fallback is not null)
            return fallback;

        if (sequenceConfigured)
            throw new InvalidOperationException("No more stubbed HTTP responses in sequence.");

        if (preventStrayRequests && !allowedStrayPatterns.Any(pattern => FakeHttpStub.Matches(pattern, request.Uri)))
            throw new InvalidOperationException($"Attempted to send unexpected HTTP request '{request.Method} {request.Uri}'.");

        return static (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }

    private sealed class Handler(FakeHttpClient fake) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            fake.DispatchAsync(request, cancellationToken);
    }
}
