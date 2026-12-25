using System.Globalization;
using System.Text;
using System.Text.Json;
using FellowOakDicom;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;
using Microsoft.Extensions.DependencyInjection;

namespace ImagingFlow.Gateway.InteropPeer;

/// <summary>
/// Standalone fo-dicom based SCU/SCP peer used as an independent interoperability implementation.
/// It intentionally does not reference any ImagingFlow gateway assembly.
/// </summary>
internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return args.Length == 0 ? 2 : 0;
        }

        try
        {
            var command = args[0];
            var options = ParseOptions(args.Skip(1).ToArray());
            return command switch
            {
                "generate" => Generate(options),
                "echo" => await EchoAsync(options).ConfigureAwait(false),
                "store" => await StoreAsync(options).ConfigureAwait(false),
                "scp" => await RunScpAsync(options).ConfigureAwait(false),
                _ => UnknownCommand(command),
            };
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 1;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            """
            ImagingFlow.Gateway.InteropPeer - independent fo-dicom SCU/SCP verification peer

            Commands:
              generate --output <file.dcm> [--fixture-key <key>] [--transfer-syntax <name|uid>] [--unsupported-sop]
              echo     --host <host> --port <port> --called-ae <ae> --calling-ae <ae> [--timeout-seconds <n>]
              store    --host <host> --port <port> --called-ae <ae> --calling-ae <ae> --input <file.dcm> [--timeout-seconds <n>] [--force-transfer-syntax <name|uid>]
              scp      --port <port> --output <directory> [--ready-file <path>] [--max-stores <n>] [--timeout-seconds <n>]

            Transfer syntax names: ExplicitVRLittleEndian, DeflatedExplicitVRLittleEndian,
              ExplicitVRBigEndian, ImplicitVRLittleEndian, or a raw transfer syntax UID.
            """);
    }

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"error: unknown command '{command}'.");
        return 2;
    }

    private static int Generate(Dictionary<string, string?> options)
    {
        EnsureInitialized();
        var output = Require(options, "output");
        var fixtureKey = Get(options, "fixture-key") ?? "synthetic-interop";
        var transferSyntax = Get(options, "transfer-syntax") ?? "ExplicitVRLittleEndian";
        var unsupportedSop = options.ContainsKey("unsupported-sop");
        var file = SyntheticFixture.Create(fixtureKey, transferSyntax, unsupportedSop);
        var directory = Path.GetDirectoryName(Path.GetFullPath(output));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        file.Save(output);
        WriteJson(new
        {
            command = "generate",
            success = true,
            output = Path.GetFullPath(output),
            fixtureKey,
            transferSyntaxUid = file.FileMetaInfo.TransferSyntax.UID.UID,
            sopClassUid = file.FileMetaInfo.MediaStorageSOPClassUID.UID,
            sopInstanceUid = file.FileMetaInfo.MediaStorageSOPInstanceUID.UID,
        });
        return 0;
    }

    private static async Task<int> EchoAsync(Dictionary<string, string?> options)
    {
        EnsureInitialized();
        var host = Require(options, "host");
        var port = ParsePort(Require(options, "port"));
        var calledAe = Require(options, "called-ae");
        var callingAe = Require(options, "calling-ae");
        var timeout = GetTimeout(options, 15);

        var client = DicomClientFactory.Create(host, port, false, callingAe, calledAe);
        ConfigureTimeouts(client, timeout);
        DicomStatus? responseStatus = null;
        var request = new DicomCEchoRequest
        {
            OnResponseReceived = (_, response) => responseStatus = response.Status,
        };

        using var timeoutCts = new CancellationTokenSource(timeout);
        await client.AddRequestAsync(request).ConfigureAwait(false);
        await client.SendAsync(timeoutCts.Token, DicomClientCancellationMode.ImmediatelyReleaseAssociation).ConfigureAwait(false);

        var success = responseStatus?.State == DicomState.Success;
        WriteJson(new
        {
            command = "echo",
            success,
            calledAe,
            callingAe,
            responseStatus = responseStatus?.ToString(),
        });
        return success ? 0 : 1;
    }

    private static async Task<int> StoreAsync(Dictionary<string, string?> options)
    {
        EnsureInitialized();
        var host = Require(options, "host");
        var port = ParsePort(Require(options, "port"));
        var calledAe = Require(options, "called-ae");
        var callingAe = Require(options, "calling-ae");
        var input = Require(options, "input");
        var timeout = GetTimeout(options, 30);
        if (!File.Exists(input))
        {
            throw new FileNotFoundException($"Input file '{input}' was not found.", input);
        }

        var inputFile = DicomFile.Open(input);
        var client = DicomClientFactory.Create(host, port, false, callingAe, calledAe);
        ConfigureTimeouts(client, timeout);
        DicomStatus? responseStatus = null;
        var request = new DicomCStoreRequest(inputFile)
        {
            OnResponseReceived = (_, response) => responseStatus = response.Status,
        };
        var forcedTransferSyntax = Get(options, "force-transfer-syntax");
        if (!string.IsNullOrWhiteSpace(forcedTransferSyntax))
        {
            var expected = SyntheticFixture.ParseTransferSyntax(forcedTransferSyntax);
            if (request.TransferSyntax.UID.UID != expected.UID.UID)
            {
                throw new InvalidOperationException(
                    $"Request transfer syntax '{request.TransferSyntax.UID.UID}' does not match forced '{expected.UID.UID}'.");
            }

            request.AdditionalTransferSyntaxes = [];
            request.OmitImplicitVrTransferSyntaxInAssociationRequest = true;
        }

        using var timeoutCts = new CancellationTokenSource(timeout);
        await client.AddRequestAsync(request).ConfigureAwait(false);
        await client.SendAsync(timeoutCts.Token, DicomClientCancellationMode.ImmediatelyReleaseAssociation).ConfigureAwait(false);

        var success = responseStatus?.State == DicomState.Success;
        WriteJson(new
        {
            command = "store",
            success,
            calledAe,
            callingAe,
            sopInstanceUid = inputFile.Dataset.GetSingleValueOrDefault(DicomTag.SOPInstanceUID, string.Empty),
            transferSyntaxUid = request.TransferSyntax.UID.UID,
            forceTransferSyntax = forcedTransferSyntax,
            responseStatus = responseStatus?.ToString(),
        });
        return success ? 0 : 1;
    }

    private static async Task<int> RunScpAsync(Dictionary<string, string?> options)
    {
        EnsureInitialized();
        var port = ParsePort(Require(options, "port"));
        var output = Require(options, "output");
        var readyFile = Get(options, "ready-file");
        var maxStores = ParseNonNegativeInt(Get(options, "max-stores") ?? "0", "max-stores");
        var timeoutSeconds = ParseNonNegativeInt(Get(options, "timeout-seconds") ?? "0", "timeout-seconds");

        Directory.CreateDirectory(output);
        var services = new ServiceCollection();
        services.AddFellowOakDicom();
        await using var provider = services.BuildServiceProvider();
        var scope = provider.CreateScope();
        var dependencies = scope.ServiceProvider.GetRequiredService<DicomServerDependencies>();
        var storedCount = 0;
        var reachedTarget = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new PeerStoreScpServer(
            dependencies,
            output,
            path =>
            {
                Console.WriteLine($"stored {path}");
                if (maxStores > 0 && Interlocked.Increment(ref storedCount) >= maxStores)
                {
                    reachedTarget.TrySetResult();
                }
            })
        {
            ServiceScope = scope,
        };

        var listenTask = server.StartAsync(
            "127.0.0.1",
            port,
            null,
            Encoding.ASCII,
            new DicomServiceOptions(),
            null,
            new DicomServerOptions { MaxClientsAllowed = 16 });
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!server.IsListening && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20).ConfigureAwait(false);
        }

        if (!server.IsListening)
        {
            server.Dispose();
            throw new InvalidOperationException($"Peer SCP failed to start listening on port {port}.");
        }

        if (!string.IsNullOrWhiteSpace(readyFile))
        {
            await File.WriteAllTextAsync(readyFile, port.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        }

        WriteJson(new { command = "scp", success = true, listening = true, port });
        using var timeoutCts = new CancellationTokenSource();
        if (timeoutSeconds > 0)
        {
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        }

        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            timeoutCts.Cancel();
        };

        try
        {
            if (maxStores > 0)
            {
                await reachedTarget.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
                await Task.Delay(250).ConfigureAwait(false);
            }
            else
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, timeoutCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown path.
        }
        finally
        {
            server.Dispose();
            try
            {
                await listenTask.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Listener shutdown exceptions are expected during teardown.
            }
        }

        WriteJson(new { command = "scp", success = true, stopped = true, storedCount = maxStores > 0 ? maxStores : Volatile.Read(ref storedCount) });
        return maxStores > 0 && !reachedTarget.Task.IsCompletedSuccessfully ? 1 : 0;
    }

    private static void ConfigureTimeouts(IDicomClient client, TimeSpan timeout)
    {
        var timeoutMs = checked((int)Math.Min(int.MaxValue, timeout.TotalMilliseconds));
        client.ClientOptions.ConnectionTimeoutInMs = timeoutMs;
        client.ClientOptions.AssociationRequestTimeoutInMs = timeoutMs;
        client.ClientOptions.AssociationReleaseTimeoutInMs = timeoutMs;
        client.ServiceOptions.RequestTimeout = timeout;
    }

    private static void EnsureInitialized()
    {
        var services = new ServiceCollection();
        services.AddFellowOakDicom();
        var provider = services.BuildServiceProvider();
        DicomSetupBuilder.UseServiceProvider(provider);
    }

    private static Dictionary<string, string?> ParseOptions(string[] arguments)
    {
        var options = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (var index = 0; index < arguments.Length; index++)
        {
            var argument = arguments[index];
            if (!argument.StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Unexpected positional argument '{argument}'.");
            }

            var key = argument[2..];
            if (index + 1 < arguments.Length && !arguments[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                options[key] = arguments[++index];
            }
            else
            {
                options[key] = null;
            }
        }

        return options;
    }

    private static string Require(Dictionary<string, string?> options, string key)
    {
        var value = Get(options, key);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"Missing required option --{key}.");
        }

        return value;
    }

    private static string? Get(Dictionary<string, string?> options, string key)
        => options.TryGetValue(key, out var value) ? value : null;

    private static int ParsePort(string value)
    {
        var port = int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(value), $"Port '{value}' is outside the valid range.");
        }

        return port;
    }

    private static int ParseNonNegativeInt(string value, string name)
    {
        var parsed = int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
        if (parsed < 0)
        {
            throw new ArgumentOutOfRangeException(name, $"Option --{name} must not be negative.");
        }

        return parsed;
    }

    private static TimeSpan GetTimeout(Dictionary<string, string?> options, int defaultSeconds)
    {
        var seconds = ParseNonNegativeInt(Get(options, "timeout-seconds") ?? defaultSeconds.ToString(CultureInfo.InvariantCulture), "timeout-seconds");
        return TimeSpan.FromSeconds(seconds == 0 ? defaultSeconds : seconds);
    }

    private static void WriteJson(object payload)
        => Console.WriteLine(JsonSerializer.Serialize(payload));
}
