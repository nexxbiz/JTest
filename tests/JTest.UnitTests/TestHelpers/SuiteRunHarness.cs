using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using JTest.Core.Assertions;
using JTest.Core.Execution;
using JTest.Core.Models;
using JTest.Core.Steps;
using JTest.Core.Templates;
using JTest.Core.TypeDescriptors;
using JTest.Core.Utilities;
using JTest.Core.Variables;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

namespace JTest.UnitTests.TestHelpers;

/// <summary>One request the local listener received.</summary>
internal sealed record ReceivedRequest(string Method, string Path, IReadOnlyDictionary<string, string> Headers)
{
    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
}

/// <summary>
/// Runs real suite files end to end: the production executors, step processor, template loader and
/// HTTP step, against an in-process HTTP listener on a free local port that records every request it
/// receives. Nothing is substituted, so what a test asserts here is what a system under test would
/// actually have been sent.
/// </summary>
internal sealed class SuiteRunHarness : IDisposable
{
    private readonly HttpListener _listener;
    private readonly ServiceProvider _services;
    private readonly ConcurrentQueue<ReceivedRequest> _requests = new();

    public SuiteRunHarness()
    {
        (_listener, BaseUrl) = StartListener();
        _ = Task.Run(ServeAsync);

        Directory = System.IO.Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), $"jtest-harness-{Guid.NewGuid():N}")).FullName;

        var services = new ServiceCollection();
        services.AddSingleton(new HttpClient());
        services.AddSingleton(AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(new StringWriter()) }));
        services.AddSingleton<JsonSerializerOptionsAccessor>();
        services.AddSingleton<IGlobalConfigurationAccessor, GlobalConfigurationAccessor>();
        services.AddSingleton<ITemplateContext, TemplateContext>();
        services.AddSingleton<IVariablesContext, VariablesContext>();
        services.AddSingleton<ITypeDescriptorRegistryProvider, TypeDescriptorRegistryProvider>();
        services.AddSingleton<IAssertionProcessor, AssertionProcessor>();
        services.AddSingleton<IStepProcessor, StepProcessor>();
        services.AddSingleton<IJTestCaseExecutor, JTestCaseExecutor>();
        services.AddSingleton<IJTestSuiteExecutor, JTestSuiteExecutor>();
        _services = services.BuildServiceProvider();
    }

    /// <summary>The listener's address without a trailing slash, e.g. <c>http://localhost:51234</c>.</summary>
    public string BaseUrl { get; }

    /// <summary>A scratch folder for suite and template files; deleted on dispose.</summary>
    public string Directory { get; }

    public IServiceProvider Services => _services;

    /// <summary>Every request received so far, in arrival order.</summary>
    public IReadOnlyList<ReceivedRequest> Requests => [.. _requests];

    public string WriteFile(string name, string content)
    {
        var path = Path.Combine(Directory, name);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content.Replace("{{BASE}}", BaseUrl));
        return path;
    }

    /// <summary>Loads a suite file exactly as <c>jtest run</c> does and executes it.</summary>
    public async Task<JTestSuiteExecutionResult> RunSuiteFileAsync(string path)
    {
        var options = _services.GetRequiredService<JsonSerializerOptionsAccessor>().Options;
        var suite = JsonSerializer.Deserialize<JTestSuite>(await File.ReadAllTextAsync(path), options)!;
        suite.FilePath = path;

        var results = await _services.GetRequiredService<IJTestSuiteExecutor>().Execute([suite]);
        return results.Single();
    }

    /// <summary>Writes the suite (with <c>{{BASE}}</c> replaced by the listener address) and runs it.</summary>
    public Task<JTestSuiteExecutionResult> RunSuiteAsync(string suiteJson, string fileName = "suite.json") =>
        RunSuiteFileAsync(WriteFile(fileName, suiteJson));

    private static (HttpListener Listener, string BaseUrl) StartListener()
    {
        for (var attempt = 0; ; attempt++)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            var listener = new HttpListener();
            listener.Prefixes.Add($"http://localhost:{port}/");
            try
            {
                listener.Start();
                return (listener, $"http://localhost:{port}");
            }
            catch (HttpListenerException) when (attempt < 5)
            {
                // The port was taken between the probe and the bind; pick another.
            }
        }
    }

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception) when (!_listener.IsListening)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in context.Request.Headers.AllKeys)
            {
                if (key is not null) headers[key] = context.Request.Headers[key] ?? string.Empty;
            }

            _requests.Enqueue(new ReceivedRequest(context.Request.HttpMethod, context.Request.Url!.AbsolutePath, headers));

            var body = Encoding.UTF8.GetBytes("{\"ok\":true}");
            context.Response.StatusCode = 200;
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = body.Length;
            await context.Response.OutputStream.WriteAsync(body);
            context.Response.Close();
        }
    }

    public void Dispose()
    {
        try { _listener.Stop(); _listener.Close(); } catch { /* best effort */ }
        _services.Dispose();
        try { System.IO.Directory.Delete(Directory, recursive: true); } catch { /* best effort */ }
    }
}
