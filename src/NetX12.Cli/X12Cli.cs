using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using System.Xml.Linq;
using NetX12.Acknowledgments;
using NetX12.Diagnostics;
using NetX12.Healthcare.Dental;
using NetX12.Metadata;
using NetX12.Normalization;
using NetX12.Parsing;
using NetX12.Reporting;
using NetX12.Schemas;
using NetX12.Validation;
using NetX12.Writing;
using NetX12.Xml;

namespace NetX12.Cli;

public static class X12Cli
{
    private const int Success = 0;
    private const int ValidationFailed = 1;
    private const int UsageError = 2;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        TextWriter? output = null,
        TextWriter? error = null,
        CancellationToken cancellationToken = default)
    {
        output ??= Console.Out;
        error ??= Console.Error;
        try
        {
            if (args.Count == 0 || args[0] is "--help" or "-h" or "help")
            {
                await output.WriteLineAsync(Usage).ConfigureAwait(false);
                return Success;
            }

            if (args[0] == "run")
            {
                if (args.Count != 2)
                {
                    throw new CliUsageException("run requires one workflow configuration path.");
                }

                return await RunWorkflowAsync(args[1], output, cancellationToken).ConfigureAwait(false);
            }

            var job = ParseJob(args);
            return await ExecuteAsync(job, output, cancellationToken).ConfigureAwait(false);
        }
        catch (CliUsageException exception)
        {
            await error.WriteLineAsync($"netx12: {exception.Message}").ConfigureAwait(false);
            await error.WriteLineAsync(Usage).ConfigureAwait(false);
            return UsageError;
        }
        catch (OperationCanceledException)
        {
            return 130;
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException or
            JsonException or
            XmlException or
            FormatException or
            ArgumentException)
        {
            await error.WriteLineAsync($"netx12: {exception.Message}").ConfigureAwait(false);
            return UsageError;
        }
    }

    private static async Task<int> RunWorkflowAsync(
        string configurationPath,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(configurationPath);
        await using var stream = File.OpenRead(fullPath);
        var workflow = await JsonSerializer.DeserializeAsync<X12CliWorkflow>(
                stream,
                JsonOptions,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new JsonException("Workflow configuration was empty.");
        if (workflow.Jobs is not { Count: > 0 })
        {
            throw new CliUsageException("Workflow configuration must contain at least one job.");
        }

        var baseDirectory = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();
        var exitCode = Success;
        for (var index = 0; index < workflow.Jobs.Count; index++)
        {
            var job = workflow.Jobs[index].ResolvePaths(baseDirectory);
            var result = await ExecuteAsync(job, output, cancellationToken).ConfigureAwait(false);
            exitCode = Math.Max(exitCode, result);
            await output.WriteLineAsync(
                    $"[{index + 1}/{workflow.Jobs.Count}] {job.Command}: exit code {result}")
                .ConfigureAwait(false);
            if (result != Success && !workflow.ContinueOnError)
            {
                break;
            }
        }

        return exitCode;
    }

    private static async Task<int> ExecuteAsync(
        X12CliJob job,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        var command = job.Command.Trim().ToLowerInvariant();
        if (command is not ("validate" or "normalize" or "info" or "to-xml" or
            "from-xml" or "html" or "ack" or "dental"))
        {
            throw new CliUsageException($"Unknown command '{job.Command}'.");
        }

        if (command == "from-xml")
        {
            var xml = await LoadXmlAsync(job.Input, cancellationToken).ConfigureAwait(false);
            await WriteDocumentAsync(
                    X12XmlConverter.FromXml(xml),
                    job.Output,
                    cancellationToken)
                .ConfigureAwait(false);
            return Success;
        }

        var document = await ParseDocumentAsync(job.Input, cancellationToken).ConfigureAwait(false);
        switch (command)
        {
            case "validate":
                {
                    var diagnostics = await ValidateAsync(document, job, cancellationToken).ConfigureAwait(false);
                    await WriteTextAsync(
                            job.Output,
                            X12DiagnosticJson.Serialize(diagnostics),
                            cancellationToken)
                        .ConfigureAwait(false);
                    return diagnostics.Any(static diagnostic =>
                        diagnostic.Severity == X12DiagnosticSeverity.Error)
                        ? ValidationFailed
                        : Success;
                }
            case "normalize":
                {
                    EnsureParseSucceeded(document, command);
                    var changes = new X12Normalizer().Normalize(
                        document,
                        new X12NormalizationOptions(
                            job.TrimElementWhitespace,
                            job.RemoveTrailingEmptyElements,
                            job.RepairEnvelopeCounts,
                            job.RepairControlNumbers));
                    await WriteDocumentAsync(document, job.Output, cancellationToken).ConfigureAwait(false);
                    if (job.Changes is not null)
                    {
                        await WriteTextAsync(
                                job.Changes,
                                JsonSerializer.Serialize(changes, JsonOptions),
                                cancellationToken)
                            .ConfigureAwait(false);
                    }

                    return Success;
                }
            case "info":
                await WriteTextAsync(
                        job.Output,
                        JsonSerializer.Serialize(X12MetadataExtractor.Extract(document), JsonOptions),
                        cancellationToken)
                    .ConfigureAwait(false);
                return Success;
            case "to-xml":
                EnsureParseSucceeded(document, command);
                await WriteXmlAsync(
                        X12XmlConverter.ToXml(document),
                        job.Output,
                        cancellationToken)
                    .ConfigureAwait(false);
                return Success;
            case "html":
                {
                    var diagnostics = await ValidateAsync(document, job, cancellationToken).ConfigureAwait(false);
                    await WriteTextAsync(
                            job.Output,
                            X12HtmlReport.Create(document, diagnostics),
                            cancellationToken)
                        .ConfigureAwait(false);
                    return diagnostics.Any(static diagnostic =>
                        diagnostic.Severity == X12DiagnosticSeverity.Error)
                        ? ValidationFailed
                        : Success;
                }
            case "ack":
                {
                    var diagnostics = await ValidateAsync(document, job, cancellationToken).ConfigureAwait(false);
                    var acknowledgment = new X12AcknowledgmentService().GenerateDocument(
                        document,
                        diagnostics,
                        ParseAcknowledgmentStandard(job.Standard),
                        ParseTa1Mode(job.Ta1));
                    await WriteDocumentAsync(acknowledgment, job.Output, cancellationToken).ConfigureAwait(false);
                    return Success;
                }
            case "dental":
                await WriteTextAsync(
                        job.Output,
                        JsonSerializer.Serialize(X12DentalProjector.Project(document), JsonOptions),
                        cancellationToken)
                    .ConfigureAwait(false);
                return Success;
            default:
                throw new System.Diagnostics.UnreachableException();
        }
    }

    private static void EnsureParseSucceeded(NetX12.Model.X12Document document, string command)
    {
        var firstError = document.Diagnostics.FirstOrDefault(static diagnostic =>
            diagnostic.Severity == X12DiagnosticSeverity.Error);
        if (firstError is not null)
        {
            throw new FormatException(
                $"Cannot {command} malformed X12 input: {firstError.Code} {firstError.Message}");
        }
    }

    private static async Task<IReadOnlyList<X12Diagnostic>> ValidateAsync(
        NetX12.Model.X12Document document,
        X12CliJob job,
        CancellationToken cancellationToken)
    {
        var (schemas, codeLists) = await LoadValidationSourcesAsync(job, cancellationToken)
            .ConfigureAwait(false);
        return await new X12Validator().ValidateAsync(
                document,
                schemas,
                codeLists,
                new X12ValidationOptions(
                    SuppressedDiagnosticCodes: job.Suppress.ToHashSet(StringComparer.Ordinal)),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<(IX12SchemaProvider? Schemas, IX12CodeListProvider? CodeLists)>
        LoadValidationSourcesAsync(
            X12CliJob job,
            CancellationToken cancellationToken)
    {
        if (job.LegacyMapDirectory is not null && job.Schemas.Count > 0)
        {
            throw new CliUsageException(
                "Use either --legacy-map-dir or --schema, not both.");
        }

        IX12SchemaProvider? schemas = null;
        IX12CodeListProvider? codeLists = null;
        if (job.LegacyMapDirectory is not null)
        {
            schemas = await X12LegacyMapDirectoryProvider.LoadAsync(
                    job.LegacyMapDirectory,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        else if (job.Schemas.Count > 0)
        {
            var loaded = new List<X12TransactionSchema>();
            foreach (var path in job.Schemas)
            {
                await using var stream = File.OpenRead(path);
                loaded.Add(await X12SchemaJson.LoadAsync(stream, cancellationToken).ConfigureAwait(false));
            }

            schemas = new InMemorySchemaProvider(loaded);
        }
        else
        {
            var builtIn = await X12BuiltInCatalog.LoadAsync(
                    job.ExcludeCodeLists,
                    cancellationToken)
                .ConfigureAwait(false);
            schemas = builtIn.Schemas;
            codeLists = builtIn.CodeLists;
        }

        var codePath = job.Codes;
        if (codePath is null && job.LegacyMapDirectory is not null)
        {
            var candidate = Path.Combine(job.LegacyMapDirectory, "codes.xml");
            if (File.Exists(candidate))
            {
                codePath = candidate;
            }
        }

        if (codePath is not null)
        {
            await using var stream = File.OpenRead(codePath);
            if (string.Equals(Path.GetExtension(codePath), ".xml", StringComparison.OrdinalIgnoreCase))
            {
                codeLists = await X12LegacyCodeListProvider.LoadAsync(
                        stream,
                        job.ExcludeCodeLists,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                var values = await JsonSerializer.DeserializeAsync<Dictionary<string, string[]>>(
                        stream,
                        JsonOptions,
                        cancellationToken)
                    .ConfigureAwait(false)
                    ?? throw new JsonException("Code-list document was empty.");
                codeLists = new InMemoryCodeListProvider(
                    values.ToDictionary(
                        static entry => entry.Key,
                        static entry => (IReadOnlySet<string>)entry.Value.ToHashSet(StringComparer.Ordinal),
                        StringComparer.Ordinal));
            }
        }

        return (schemas, codeLists);
    }

    private static X12CliJob ParseJob(IReadOnlyList<string> args)
    {
        if (args.Count < 3)
        {
            throw new CliUsageException($"{args[0]} requires input and output paths.");
        }

        var job = new X12CliJob
        {
            Command = args[0],
            Input = Path.GetFullPath(args[1]),
            Output = Path.GetFullPath(args[2]),
        };
        for (var index = 3; index < args.Count; index++)
        {
            var option = args[index];
            switch (option)
            {
                case "--schema":
                    job.Schemas.Add(Path.GetFullPath(ReadValue(args, ref index, option)));
                    break;
                case "--legacy-map-dir":
                    job.LegacyMapDirectory = Path.GetFullPath(ReadValue(args, ref index, option));
                    break;
                case "--codes":
                    job.Codes = Path.GetFullPath(ReadValue(args, ref index, option));
                    break;
                case "--suppress":
                    job.Suppress.AddRange(SplitValues(ReadValue(args, ref index, option)));
                    break;
                case "--exclude-code-list":
                    job.ExcludeCodeLists.AddRange(SplitValues(ReadValue(args, ref index, option)));
                    break;
                case "--changes":
                    job.Changes = Path.GetFullPath(ReadValue(args, ref index, option));
                    break;
                case "--standard":
                    job.Standard = ReadValue(args, ref index, option);
                    break;
                case "--ta1":
                    job.Ta1 = ReadValue(args, ref index, option);
                    break;
                case "--trim-elements":
                    job.TrimElementWhitespace = true;
                    break;
                case "--keep-trailing-empty":
                    job.RemoveTrailingEmptyElements = false;
                    break;
                case "--no-repair-counts":
                    job.RepairEnvelopeCounts = false;
                    break;
                case "--no-repair-controls":
                    job.RepairControlNumbers = false;
                    break;
                default:
                    throw new CliUsageException($"Unknown option '{option}'.");
            }
        }

        return job;
    }

    private static string ReadValue(IReadOnlyList<string> args, ref int index, string option)
    {
        index++;
        if (index >= args.Count)
        {
            throw new CliUsageException($"{option} requires a value.");
        }

        return args[index];
    }

    private static IEnumerable<string> SplitValues(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static X12AcknowledgmentStandard ParseAcknowledgmentStandard(string? value) =>
        value switch
        {
            "997" => X12AcknowledgmentStandard.Functional997,
            "999" => X12AcknowledgmentStandard.Implementation999,
            _ => throw new CliUsageException("--standard must be 997 or 999."),
        };

    private static X12Ta1GenerationMode ParseTa1Mode(string? value) =>
        value?.ToLowerInvariant() switch
        {
            "none" => X12Ta1GenerationMode.None,
            "requested" => X12Ta1GenerationMode.RequestedOnly,
            "always" => X12Ta1GenerationMode.Always,
            _ => throw new CliUsageException("--ta1 must be none, requested, or always."),
        };

    private static async Task<NetX12.Model.X12Document> ParseDocumentAsync(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return await new X12Parser().ParseAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<XDocument> LoadXmlAsync(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return await XDocument.LoadAsync(
                stream,
                LoadOptions.PreserveWhitespace,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task WriteDocumentAsync(
        NetX12.Model.X12Document document,
        string path,
        CancellationToken cancellationToken)
    {
        EnsureOutputDirectory(path);
        await using var stream = File.Create(path);
        await using var writer = new StreamWriter(stream, Encoding.Latin1);
        await new X12Writer().WriteAsync(
                document,
                writer,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task WriteXmlAsync(
        XDocument document,
        string path,
        CancellationToken cancellationToken)
    {
        EnsureOutputDirectory(path);
        await using var stream = File.Create(path);
        await document.SaveAsync(stream, SaveOptions.None, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteTextAsync(
        string path,
        string content,
        CancellationToken cancellationToken)
    {
        EnsureOutputDirectory(path);
        await File.WriteAllTextAsync(path, content, new UTF8Encoding(false), cancellationToken)
            .ConfigureAwait(false);
    }

    private static void EnsureOutputDirectory(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    private const string Usage =
        """
        Usage:
          netx12 validate <input.x12> <diagnostics.json> [validation options]
          netx12 normalize <input.x12> <output.x12> [normalization options]
          netx12 info <input.x12> <metadata.json>
          netx12 to-xml <input.x12> <output.xml>
          netx12 from-xml <input.xml> <output.x12>
          netx12 html <input.x12> <report.html> [validation options]
          netx12 ack <input.x12> <output.x12> [--standard 997|999] [--ta1 none|requested|always]
          netx12 dental <input.x12> <output.json>
          netx12 run <workflow.json>

        Validation options:
          The bundled transaction catalog and code lists are used by default.
          --schema <schema.json>            Replace the bundled schemas; repeat as needed.
          --legacy-map-dir <directory>      Replace the bundled catalog with a maps.xml directory.
          --codes <codes.json|codes.xml>    Load external code lists.
          --suppress <code[,code...]>       Suppress diagnostic codes.
          --exclude-code-list <id[,id...]>  Skip selected legacy external code lists.

        Normalization options:
          --changes <changes.json>
          --trim-elements
          --keep-trailing-empty
          --no-repair-counts
          --no-repair-controls
        """;
}

public sealed class X12CliWorkflow
{
    public bool ContinueOnError { get; init; } = true;

    public List<X12CliJob> Jobs { get; init; } = [];
}

public sealed class X12CliJob
{
    public string Command { get; set; } = string.Empty;

    public string Input { get; set; } = string.Empty;

    public string Output { get; set; } = string.Empty;

    public List<string> Schemas { get; set; } = [];

    public string? LegacyMapDirectory { get; set; }

    public string? Codes { get; set; }

    public List<string> Suppress { get; set; } = [];

    public List<string> ExcludeCodeLists { get; set; } = [];

    public string? Changes { get; set; }

    public string Standard { get; set; } = "999";

    public string Ta1 { get; set; } = "none";

    public bool TrimElementWhitespace { get; set; }

    public bool RemoveTrailingEmptyElements { get; set; } = true;

    public bool RepairEnvelopeCounts { get; set; } = true;

    public bool RepairControlNumbers { get; set; } = true;

    internal X12CliJob ResolvePaths(string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(Command) ||
            string.IsNullOrWhiteSpace(Input) ||
            string.IsNullOrWhiteSpace(Output))
        {
            throw new CliUsageException("Every workflow job requires command, input, and output.");
        }

        return new X12CliJob
        {
            Command = Command,
            Input = ResolvePath(baseDirectory, Input),
            Output = ResolvePath(baseDirectory, Output),
            Schemas = (Schemas ?? []).Select(path => ResolvePath(baseDirectory, path)).ToList(),
            LegacyMapDirectory = ResolveOptionalPath(baseDirectory, LegacyMapDirectory),
            Codes = ResolveOptionalPath(baseDirectory, Codes),
            Suppress = [.. Suppress ?? []],
            ExcludeCodeLists = [.. ExcludeCodeLists ?? []],
            Changes = ResolveOptionalPath(baseDirectory, Changes),
            Standard = Standard,
            Ta1 = Ta1,
            TrimElementWhitespace = TrimElementWhitespace,
            RemoveTrailingEmptyElements = RemoveTrailingEmptyElements,
            RepairEnvelopeCounts = RepairEnvelopeCounts,
            RepairControlNumbers = RepairControlNumbers,
        };
    }

    private static string ResolvePath(string baseDirectory, string path) =>
        Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(baseDirectory, path));

    private static string? ResolveOptionalPath(string baseDirectory, string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : ResolvePath(baseDirectory, path);
}

internal sealed class CliUsageException(string message) : Exception(message);
