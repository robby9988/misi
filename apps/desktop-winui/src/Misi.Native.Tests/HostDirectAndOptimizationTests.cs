using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Misi.Native.Core.Host;
using Misi.Native.Core.Interaction;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.SystemIntegration;
using Xunit;

namespace Misi.Native.Tests;

[Collection("Host process globals")]
public sealed class HostDirectAndOptimizationTests
{
    private const long Gib = 1024L * 1024L * 1024L;

    [Theory]
    [InlineData(4L * Gib, null, 1536)]
    [InlineData(8L * Gib, null, 1536)]
    [InlineData(8L * Gib + 1, null, 3072)]
    [InlineData(16L * Gib, null, 3072)]
    [InlineData(16L * Gib + 1, null, 4096)]
    [InlineData(32L * Gib, "", 4096)]
    [InlineData(32L * Gib, "low", 1536)]
    [InlineData(4L * Gib, "balanced", 3072)]
    [InlineData(4L * Gib, "high", 4096)]
    public void ResolveHostHeapMb_MatchesMemoryProfileRules(long totalMemoryBytes, string? tierOverride, int expectedMb)
    {
        Assert.Equal(expectedMb, HostProcessManager.ResolveHostHeapMb(totalMemoryBytes, tierOverride));
    }

    [Fact]
    public void ResolveHostHeapMb_RejectsInvalidTier()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => HostProcessManager.ResolveHostHeapMb(16L * Gib, "ultra"));
    }

    [Fact]
    public void EnsureProfileDir_InitializesAndMigratesLegacyWebAppBundle()
    {
        var temp = Directory.CreateTempSubdirectory("misi-profile-dir-");
        try
        {
            var freshDir = Path.Combine(temp.FullName, "fresh");
            HostProcessManager.EnsureProfileDir(freshDir);

            using var freshManifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(freshDir, "package.json")));
            var bundles = freshManifest.RootElement.GetProperty("dsh").GetProperty("profile").GetProperty("bundles")
                .EnumerateArray().Select(e => e.GetString()!).ToArray();
            Assert.Equal(["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-desktop-app"], bundles);
            Assert.Equal("[]\n", File.ReadAllText(Path.Combine(freshDir, "cordis.patch.yml")));

            // Legacy @deepseek-ai/dsh-web-app migrates to @deepseek-ai/dsh-desktop-app while preserving custom fields.
            var legacyDir = Directory.CreateDirectory(Path.Combine(temp.FullName, "legacy")).FullName;
            File.WriteAllText(Path.Combine(legacyDir, "package.json"), """
                {
                  "name": "@deepseek-ai/dsh-desktop-runtime",
                  "private": true,
                  "version": "0.0.0",
                  "dsh": { "profile": { "bundles": ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-web-app"] } }
                }
                """);
            File.WriteAllText(Path.Combine(legacyDir, "cordis.patch.yml"), "- id: keep-me\n");
            HostProcessManager.EnsureProfileDir(legacyDir);

            using var migrated = JsonDocument.Parse(File.ReadAllText(Path.Combine(legacyDir, "package.json")));
            var migratedBundles = migrated.RootElement.GetProperty("dsh").GetProperty("profile").GetProperty("bundles")
                .EnumerateArray().Select(e => e.GetString()!).ToArray();
            Assert.Equal(["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-desktop-app"], migratedBundles);
            Assert.Equal("- id: keep-me\n", File.ReadAllText(Path.Combine(legacyDir, "cordis.patch.yml")));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task HostProcessManager_DirectStdioIpc_AuthenticatesLazilyHandlesTexturesAndShutsDown()
    {
        var temp = Directory.CreateTempSubdirectory("misi-direct-host-");
        var previousProxy = Environment.GetEnvironmentVariable("HTTP_PROXY");
        var previousTier = Environment.GetEnvironmentVariable("DSH_MEMORY_TIER");
        try
        {
            Environment.SetEnvironmentVariable("HTTP_PROXY", "http://127.0.0.1:9999");
            Environment.SetEnvironmentVariable("DSH_MEMORY_TIER", "balanced");

            var profileDir = Path.Combine(temp.FullName, "profile");
            var homeDir = Path.Combine(temp.FullName, "home");
            var cacheDir = Path.Combine(temp.FullName, "cache");
            var officeDir = Directory.CreateDirectory(Path.Combine(temp.FullName, "OfficeNative")).FullName;
            var recordPath = Path.Combine(temp.FullName, "record.json");
            var shutdownMarker = Path.Combine(temp.FullName, "shutdown.txt");
            var hostScript = Path.Combine(temp.FullName, "fake-host.mjs");

            // Fake direct host speaking the exact --stdio-ipc NDJSON protocol.
            await File.WriteAllTextAsync(hostScript, $$"""
                import { writeFileSync } from 'node:fs'
                import { createInterface } from 'node:readline'

                const send = (msg) => process.stdout.write(JSON.stringify(msg) + '\n')
                const record = {
                  argv: process.argv.slice(2),
                  execArgv: process.execArgv,
                  env: {
                    NODE_COMPILE_CACHE: process.env.NODE_COMPILE_CACHE ?? null,
                    MISI_HOME: process.env.MISI_HOME ?? null,
                    DSH_HOME: process.env.DSH_HOME ?? null,
                    HTTP_PROXY: process.env.HTTP_PROXY ?? null,
                  },
                  secretReceived: null,
                  textureReply: null,
                }
                const rl = createInterface({ input: process.stdin, crlfDelay: Infinity })
                rl.on('line', (line) => {
                  const msg = JSON.parse(line)
                  if (msg.type === 'desktop-auth') {
                    record.secretReceived = msg.secret
                    writeFileSync({{JsonSerializer.Serialize(recordPath)}}, JSON.stringify(record))
                    send({ type: 'ready', url: 'http://127.0.0.1:45678/' })
                    setTimeout(() => {
                      send({ type: 'shared-texture', requestId: 7, request: { op: 'capabilities' } })
                    }, 50)
                  } else if (msg.type === 'shared-texture') {
                    record.textureReply = msg
                    writeFileSync({{JsonSerializer.Serialize(recordPath)}}, JSON.stringify(record))
                  } else if (msg.type === 'shutdown') {
                    writeFileSync({{JsonSerializer.Serialize(shutdownMarker)}}, 'ok')
                    send({ type: 'shutdown-complete' })
                    process.exit(0)
                  }
                })
                send({ type: 'starting', runId: 'fake-run' })
                """);

            await using var host = new HostProcessManager();
            var conn = await host.StartAsync(new HostLaunchOptions
            {
                RepoRoot = temp.FullName,
                HostEntryPath = hostScript,
                RuntimeDir = temp.FullName,
                ProfileDir = profileDir,
                HomeDir = homeDir,
                CompileCacheDir = cacheDir,
                OfficeNativeDir = officeDir,
                ReadyTimeout = TimeSpan.FromSeconds(15),
            });

            Assert.Equal("http://127.0.0.1:45678/", conn.BaseUri.AbsoluteUri);
            Assert.False(conn.IsExternal);
            Assert.True(HostSecret.IsValid(conn.Secret));
            // Lazy D3D11: startup must NOT create TextureIngress before any shared-texture request.
            Assert.False(host.IsTextureIngressCreated);

            // Wait for the fake host's deferred shared-texture capabilities query to receive its lazy reply.
            JsonDocument? finalRecord = null;
            for (var attempt = 0; attempt < 50; attempt++)
            {
                if (File.Exists(recordPath))
                {
                    var doc = JsonDocument.Parse(await File.ReadAllTextAsync(recordPath));
                    if (doc.RootElement.TryGetProperty("textureReply", out var reply) && reply.ValueKind == JsonValueKind.Object)
                    {
                        finalRecord = doc;
                        break;
                    }
                    doc.Dispose();
                }
                await Task.Delay(50);
            }

            Assert.NotNull(finalRecord);
            using (finalRecord!)
            {
                var root = finalRecord.RootElement;
                var argv = root.GetProperty("argv").EnumerateArray().Select(e => e.GetString()).ToArray();
                Assert.Contains("--stdio-ipc", argv);
                if (OperatingSystem.IsWindows())
                {
                    Assert.Contains("--frame-receiver-path", argv);
                    Assert.Contains(Path.Combine(officeDir, "frame-forwarding.node"), argv);
                }
                else
                {
                    Assert.DoesNotContain("--frame-receiver-path", argv);
                    Assert.DoesNotContain(Path.Combine(officeDir, "frame-forwarding.node"), argv);
                }

                var execArgv = root.GetProperty("execArgv").EnumerateArray().Select(e => e.GetString()).ToArray();
                Assert.Contains("--max-old-space-size=3072", execArgv);

                var env = root.GetProperty("env");
                Assert.Equal(cacheDir, env.GetProperty("NODE_COMPILE_CACHE").GetString());
                Assert.Equal(homeDir, env.GetProperty("MISI_HOME").GetString());
                Assert.Equal(JsonValueKind.Null, env.GetProperty("DSH_HOME").ValueKind);
                Assert.Equal(JsonValueKind.Null, env.GetProperty("HTTP_PROXY").ValueKind);

                Assert.Equal(conn.Secret, root.GetProperty("secretReceived").GetString());

                // Empty OfficeNativeDir fails lazy SHA-256 validation and replies gracefully with supported: false.
                var textureReply = root.GetProperty("textureReply");
                Assert.Equal(7, textureReply.GetProperty("requestId").GetInt32());
                Assert.False(textureReply.GetProperty("value").GetProperty("supported").GetBoolean());
                Assert.True(textureReply.GetProperty("value").GetProperty("pid").GetInt32() > 0);
                Assert.False(host.IsTextureIngressCreated);
            }

            await host.DisposeAsync();
            Assert.True(File.Exists(shutdownMarker));
        }
        finally
        {
            Environment.SetEnvironmentVariable("HTTP_PROXY", previousProxy);
            Environment.SetEnvironmentVariable("DSH_MEMORY_TIER", previousTier);
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task HostProcessManager_LegacyBridgeFallback_WorksWhenBridgeScriptPathIsSupplied()
    {
        var temp = Directory.CreateTempSubdirectory("misi-legacy-bridge-");
        try
        {
            var bridgeScript = Path.Combine(temp.FullName, "fake-bridge.mjs");
            var marker = Path.Combine(temp.FullName, "bridge-shutdown.txt");
            await File.WriteAllTextAsync(bridgeScript, $$"""
                import { writeFileSync } from 'node:fs'
                import { createInterface } from 'node:readline'

                const send = (msg) => process.stdout.write(JSON.stringify(msg) + '\n')
                const rl = createInterface({ input: process.stdin, crlfDelay: Infinity })
                rl.on('line', (line) => {
                  const msg = JSON.parse(line)
                  if (msg.type === 'start' && typeof msg.secret === 'string') {
                    send({ type: 'starting', runId: 'bridge-run' })
                    send({ type: 'ready', url: 'http://127.0.0.1:45679/' })
                  } else if (msg.type === 'shutdown') {
                    writeFileSync({{JsonSerializer.Serialize(marker)}}, 'stopped')
                    send({ type: 'shutdown-complete' })
                    process.exit(0)
                  }
                })
                """);

            await using var host = new HostProcessManager();
            var conn = await host.StartAsync(new HostLaunchOptions
            {
                RepoRoot = temp.FullName,
                BridgeScriptPath = bridgeScript,
                OfficeNativeDir = Path.Combine(temp.FullName, "missing-office"),
                ReadyTimeout = TimeSpan.FromSeconds(15),
            });

            Assert.Equal("http://127.0.0.1:45679/", conn.BaseUri.AbsoluteUri);
            Assert.False(conn.IsExternal);
            await host.DisposeAsync();
            Assert.True(File.Exists(marker));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void ProtocolRegistrationSync_SkipsWritesWhenUnchangedAndUpdatesOnlyChangedEntries()
    {
        Assert.False(ProtocolRegistrationSync.ShouldRegisterExecutable(null));
        Assert.False(ProtocolRegistrationSync.ShouldRegisterExecutable(@"C:\Program Files\dotnet\dotnet.exe"));
        Assert.True(ProtocolRegistrationSync.ShouldRegisterExecutable(@"C:\Apps\Misi\Misi.Native.App.exe"));

        var store = new Dictionary<(string SubKey, string Name), string>(EqualityComparer<(string, string)>.Default);
        var writes = new List<(string SubKey, string Name, string Value)>();

        string? Read(string subKey, string name) => store.TryGetValue((subKey, name), out var value) ? value : null;
        void Write(string subKey, string name, string value)
        {
            writes.Add((subKey, name, value));
            store[(subKey, name)] = value;
        }

        // First registration writes all 4 values.
        Assert.True(ProtocolRegistrationSync.EnsureMatches("misi", "URL:Misi Protocol", @"C:\v1\Misi.exe", Read, Write));
        Assert.Equal(4, writes.Count);

        // Repeat with identical exe performs zero writes.
        writes.Clear();
        Assert.False(ProtocolRegistrationSync.EnsureMatches("misi", "URL:Misi Protocol", @"C:\v1\Misi.exe", Read, Write));
        Assert.Empty(writes);

        // Moving the exe updates only DefaultIcon and shell\open\command.
        Assert.True(ProtocolRegistrationSync.EnsureMatches("misi", "URL:Misi Protocol", @"C:\v2\Misi.exe", Read, Write));
        Assert.Equal(2, writes.Count);
        Assert.Contains(writes, w => w.SubKey.EndsWith(@"\DefaultIcon", StringComparison.Ordinal) && w.Value == "\"C:\\v2\\Misi.exe\",0");
        Assert.Contains(writes, w => w.SubKey.EndsWith(@"\shell\open\command", StringComparison.Ordinal) && w.Value == "\"C:\\v2\\Misi.exe\" \"%1\"");
    }

    [Fact]
    public async Task WindowActivationGate_SuspendsWithoutPollingAndWakesOnActivation()
    {
        var gate = new WindowActivationGate(initiallyActive: false);
        Assert.False(gate.IsActive);

        var waiting = gate.WaitUntilActiveAsync(CancellationToken.None);
        Assert.False(waiting.IsCompleted);

        gate.SetActive(true);
        await waiting.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(gate.IsActive);
        Assert.True(gate.WaitUntilActiveAsync(CancellationToken.None).IsCompletedSuccessfully);

        // Deactivating resets to a fresh suspended wait handle.
        gate.SetActive(false);
        using var cts = new CancellationTokenSource();
        var waitingAgain = gate.WaitUntilActiveAsync(cts.Token);
        Assert.False(waitingAgain.IsCompleted);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waitingAgain);
    }

    [Fact]
    public void RemoteMuxClient_Uses60SecondLoopbackKeepAlive()
    {
        Assert.Equal(TimeSpan.FromSeconds(60), RemoteMuxClient.LoopbackKeepAliveInterval);
    }

    [Fact]
    public async Task SessionControlHub_SharesOneMuxStreamForTitlesAndQuestionsAcrossSessionSwitches()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        var origin = new Uri($"http://127.0.0.1:{GetFreePort()}/");
        using var listener = new HttpListener();
        listener.Prefixes.Add(origin.AbsoluteUri);
        listener.Start();

        var controlOpenCount = 0;
        var controlStreamId = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var serverReadyToSend = new TaskCompletionSource<WebSocket>(TaskCreationOptions.RunContinuationsAsynchronously);

        var serverTask = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync().WaitAsync(ct);
            var ws = (await context.AcceptWebSocketAsync(null)).WebSocket;
            serverReadyToSend.TrySetResult(ws);
            var buffer = new byte[4096];
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                WebSocketReceiveResult received;
                try { received = await ws.ReceiveAsync(buffer, ct); }
                catch { break; }
                if (received.MessageType == WebSocketMessageType.Close) break;
                using var doc = JsonDocument.Parse(buffer.AsMemory(0, received.Count));
                if (doc.RootElement.GetProperty("type").GetString() != "open") continue;
                var endpoint = doc.RootElement.GetProperty("endpoint").GetString()!;
                var streamId = doc.RootElement.GetProperty("streamId").GetString()!;
                if (endpoint == "$events")
                {
                    var ready = new { type = "item", streamId, value = new { type = "ready", clientId = "c1", host = new { home = "" } } };
                    await ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(ready), WebSocketMessageType.Text, true, ct);
                }
                else if (endpoint == "session/control")
                {
                    Interlocked.Increment(ref controlOpenCount);
                    controlStreamId.TrySetResult(streamId);
                }
            }
        }, ct);

        await using var mux = new RemoteMuxClient(origin, HostSecret.Generate());
        using var rpc = new DshRpcClient(origin, HostSecret.Generate());
        var api = new DshApiClient(rpc, mux);
        await mux.ConnectAsync(ct);

        var titleChangedCount = 0;
        var titleTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var s1QuestionTcs = new TaskCompletionSource<QuestionProjection>(TaskCreationOptions.RunContinuationsAsynchronously);
        var s2QuestionTcs = new TaskCompletionSource<QuestionProjection>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var hub = new SessionControlHub(api, () =>
        {
            Interlocked.Increment(ref titleChangedCount);
            titleTcs.TrySetResult();
        });

        hub.EnsureStarted(ct);
        hub.EnsureStarted(ct); // Idempotent: must not open a second stream.

        var streamId = await controlStreamId.Task.WaitAsync(ct);
        var ws = await serverReadyToSend.Task.WaitAsync(ct);

        // Subscribe to s1 questions (still zero extra streams).
        using (hub.SubscribeQuestions("s1", (_, proj) => s1QuestionTcs.TrySetResult(proj)))
        {
            var baseline = new
            {
                type = "item",
                streamId,
                value = new
                {
                    type = "baseline",
                    value = new
                    {
                        projections = new
                        {
                            s1 = new
                            {
                                asOfSeq = 5,
                                values = new
                                {
                                    userQuestions = new
                                    {
                                        active = new[]
                                        {
                                            new
                                            {
                                                callId = "call-1",
                                                state = "continued",
                                                questions = new[] { new { id = "q1", question = "Continue?" } },
                                            },
                                        },
                                    },
                                },
                            },
                        },
                    },
                },
            };
            await ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(baseline), WebSocketMessageType.Text, true, ct);
            var s1Proj = await s1QuestionTcs.Task.WaitAsync(ct);
            Assert.Equal(5, s1Proj.Sequence);
            Assert.Equal("call-1", Assert.Single(s1Proj.Active).CallId);
        }

        // Switch active session to s2; send title change + s2 userQuestions update on the same single stream.
        using (hub.SubscribeQuestions("s2", (_, proj) => s2QuestionTcs.TrySetResult(proj)))
        {
            var titleFrame = new
            {
                type = "item",
                streamId,
                value = new
                {
                    type = "projection",
                    seq = 6,
                    sessionId = "s2",
                    changes = new object[]
                    {
                        new { key = "title", val = "Renamed" },
                        new
                        {
                            key = "userQuestions",
                            val = new
                            {
                                active = new[]
                                {
                                    new
                                    {
                                        callId = "call-2",
                                        state = "continued",
                                        questions = new[] { new { id = "q2", question = "Ship?" } },
                                    },
                                },
                            },
                        },
                    },
                },
            };
            await ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(titleFrame), WebSocketMessageType.Text, true, ct);
            await titleTcs.Task.WaitAsync(ct);
            var s2Proj = await s2QuestionTcs.Task.WaitAsync(ct);
            Assert.Equal(6, s2Proj.Sequence);
            Assert.Equal("call-2", Assert.Single(s2Proj.Active).CallId);
        }

        Assert.Equal(1, Volatile.Read(ref controlOpenCount));
        Assert.Equal(1, Volatile.Read(ref titleChangedCount));

        await hub.DisposeAsync();
        await mux.DisposeAsync();
        listener.Stop();
        await serverTask;
    }

    private static int GetFreePort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        return ((IPEndPoint)tcp.LocalEndpoint).Port;
    }
}
