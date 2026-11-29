using System.Text.Json;
using NetX12.Cli;
using NetX12.Diagnostics;
using NetX12.Parsing;

namespace NetX12.Tests;

public sealed class CliCapabilityTests
{
    [Fact]
    public async Task ExecutesEveryDirectFileCommand()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var input = Path.Combine(directory, "input.x12");
            await File.WriteAllTextAsync(input, BuiltIn999Interchange);
            var output = new StringWriter();
            var error = new StringWriter();

            Assert.Equal(0, await RunAsync(["validate", input, Path.Combine(directory, "diagnostics.json")]));
            Assert.Equal(0, await RunAsync(["info", input, Path.Combine(directory, "metadata.json")]));
            Assert.Equal(
                0,
                await RunAsync([
                    "normalize",
                    input,
                    Path.Combine(directory, "normalized.x12"),
                    "--changes",
                    Path.Combine(directory, "changes.json"),
                ]));
            var xml = Path.Combine(directory, "document.xml");
            Assert.Equal(0, await RunAsync(["to-xml", input, xml]));
            var restored = Path.Combine(directory, "restored.x12");
            Assert.Equal(0, await RunAsync(["from-xml", xml, restored]));
            Assert.Equal(0, await RunAsync(["html", input, Path.Combine(directory, "report.html")]));
            var acknowledgment = Path.Combine(directory, "ack.x12");
            Assert.Equal(
                0,
                await RunAsync([
                    "ack",
                    input,
                    acknowledgment,
                    "--standard",
                    "999",
                    "--ta1",
                    "requested",
                ]));
            Assert.Equal(0, await RunAsync(["dental", input, Path.Combine(directory, "dental.json")]));

            Assert.StartsWith("[", await File.ReadAllTextAsync(Path.Combine(directory, "diagnostics.json")));
            Assert.Contains(
                "\"TransactionCount\": 1",
                await File.ReadAllTextAsync(Path.Combine(directory, "metadata.json")),
                StringComparison.Ordinal);
            Assert.Contains(
                "<X12Document",
                await File.ReadAllTextAsync(xml),
                StringComparison.Ordinal);
            Assert.Contains(
                "<!doctype html>",
                await File.ReadAllTextAsync(Path.Combine(directory, "report.html")),
                StringComparison.Ordinal);
            Assert.Single((await ParseAsync(acknowledgment)).Interchanges);
            Assert.Single((await ParseAsync(restored)).Interchanges);

            async Task<int> RunAsync(string[] args) =>
                await X12Cli.RunAsync(args, output, error);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RunsConfiguredJobsRelativeToTheWorkflowFile()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(directory, "input.x12"),
                TestData.ValidInterchange);
            var configuration = new
            {
                continueOnError = true,
                jobs = new object[]
                {
                    new
                    {
                        command = "info",
                        input = "input.x12",
                        output = "output/metadata.json",
                    },
                    new
                    {
                        command = "normalize",
                        input = "input.x12",
                        output = "output/normalized.x12",
                        changes = "output/changes.json",
                        trimElementWhitespace = true,
                    },
                },
            };
            var configurationPath = Path.Combine(directory, "workflow.json");
            await File.WriteAllTextAsync(
                configurationPath,
                JsonSerializer.Serialize(configuration));
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await X12Cli.RunAsync(
                ["run", configurationPath],
                output,
                error);

            Assert.Equal(0, exitCode);
            Assert.True(File.Exists(Path.Combine(directory, "output", "metadata.json")));
            Assert.True(File.Exists(Path.Combine(directory, "output", "normalized.x12")));
            Assert.True(File.Exists(Path.Combine(directory, "output", "changes.json")));
            Assert.Contains("[2/2] normalize: exit code 0", output.ToString(), StringComparison.Ordinal);
            Assert.Equal(string.Empty, error.ToString());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task WorkflowHonorsContinueOnError(bool continueOnError, bool expectsSecondJob)
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(directory, "input.x12"),
                BuiltIn999Interchange.Replace(
                    "GS*FA*RECEIVER*SENDER*20261115*2222*1*X*005010X231",
                    "GS*FA*RECEIVER*SENDER*20261115*2222*1*X*009999",
                    StringComparison.Ordinal));
            var configuration = new
            {
                continueOnError,
                jobs = new object[]
                {
                    new
                    {
                        command = "validate",
                        input = "input.x12",
                        output = "output/diagnostics.json",
                    },
                    new
                    {
                        command = "info",
                        input = "input.x12",
                        output = "output/metadata.json",
                    },
                },
            };
            var configurationPath = Path.Combine(directory, "workflow.json");
            await File.WriteAllTextAsync(configurationPath, JsonSerializer.Serialize(configuration));
            var output = new StringWriter();

            var exitCode = await X12Cli.RunAsync(
                ["run", configurationPath],
                output,
                new StringWriter());

            Assert.Equal(1, exitCode);
            Assert.True(File.Exists(Path.Combine(directory, "output", "diagnostics.json")));
            Assert.Equal(
                expectsSecondJob,
                File.Exists(Path.Combine(directory, "output", "metadata.json")));
            Assert.Contains("[1/2] validate: exit code 1", output.ToString(), StringComparison.Ordinal);
            Assert.Equal(
                expectsSecondJob,
                output.ToString().Contains("[2/2] info: exit code 0", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ValidationFailsWhenBundledCatalogDoesNotContainTheVersion()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var input = Path.Combine(directory, "input.x12");
            var diagnostics = Path.Combine(directory, "diagnostics.json");
            await File.WriteAllTextAsync(
                input,
                BuiltIn999Interchange.Replace(
                    "GS*FA*RECEIVER*SENDER*20261115*2222*1*X*005010X231",
                    "GS*FA*RECEIVER*SENDER*20261115*2222*1*X*009999",
                    StringComparison.Ordinal));

            var exitCode = await X12Cli.RunAsync(
                ["validate", input, diagnostics],
                new StringWriter(),
                new StringWriter());

            Assert.Equal(1, exitCode);
            Assert.Contains(
                "\"Code\": \"NX3000\"",
                await File.ReadAllTextAsync(diagnostics),
                StringComparison.Ordinal);
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(diagnostics));
            Assert.Equal(
                (int)X12DiagnosticSeverity.Error,
                json.RootElement[0].GetProperty("Severity").GetInt32());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ReportsInvalidArgumentsWithoutThrowing()
    {
        var error = new StringWriter();

        var exitCode = await X12Cli.RunAsync(["validate"], error: error);

        Assert.Equal(2, exitCode);
        Assert.Contains("requires input and output paths", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NormalizeRejectsMalformedInputWithoutWritingPartialOutput()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var input = Path.Combine(directory, "input.x12");
            var normalized = Path.Combine(directory, "normalized.x12");
            await File.WriteAllTextAsync(
                input,
                BuiltIn999Interchange + "ZZZ*KEEP~TRAILING*NO-TERMINATOR");
            var error = new StringWriter();

            var exitCode = await X12Cli.RunAsync(
                ["normalize", input, normalized],
                error: error);

            Assert.Equal(2, exitCode);
            Assert.False(File.Exists(normalized));
            Assert.Contains("Cannot normalize malformed X12 input", error.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"netx12-cli-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static async Task<NetX12.Model.X12Document> ParseAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        return await new X12Parser().ParseAsync(stream);
    }

    private const string BuiltIn999Interchange =
        "ISA*00*          *00*          *ZZ*RECEIVER       *ZZ*SENDER         *261115*2222*^*00501*000000001*0*T*:~" +
        "TA1*000000001*260101*1200*A*000~" +
        "GS*FA*RECEIVER*SENDER*20261115*2222*1*X*005010X231~" +
        "ST*999*0001*005010X231~" +
        "AK1*HC*1*005010X222A1~" +
        "AK2*837*0001~" +
        "IK5*A~" +
        "AK9*A*1*1*1~" +
        "SE*6*0001~" +
        "GE*1*1~" +
        "IEA*1*000000001~";
}
