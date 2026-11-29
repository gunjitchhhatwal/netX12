# NetX12

NetX12 is an Apache-2.0, idiomatic .NET 11 equivalent of pyx12 for reading,
validating, transforming, writing, and reporting on X12 documents.

## Capabilities

- Parse X12 documents into an interchange, group, transaction, segment, and
  element model.
- Validate envelopes, transaction structures, data elements, loops, syntax
  rules, and externally supplied code lists.
- Use the bundled 4010/5010 transaction catalog and code lists, or load schemas
  from application-defined sources.
- Query and update segments, elements, components, repetitions, and loops.
- Write X12 documents while preserving their selected delimiters.
- Convert X12 documents to and from XML.
- Produce structured diagnostics and standalone reports.
- Normalize documents and perform explicit, auditable envelope repairs.
- Generate TA1, 997, and 999 acknowledgments.
- Extract transaction metadata and project supported healthcare transactions
  into application-oriented models.
- Run validation, normalization, conversion, reporting, acknowledgment, and
  metadata workflows from the `netx12` command-line tool.
- Integrate the SDK into .NET applications through its public model, parsing,
  validation, transformation, reporting, and writing APIs.

## Extensibility

NetX12 exposes small application-facing contracts so domain content and
partner-specific behavior can remain outside the core package:

- Implement `IX12SchemaReader` to translate an authorized XML, JSON, YAML,
  database, API, or vendor source into the neutral NetX12 schema model.
- Implement `IX12SchemaProvider` to resolve transaction schemas dynamically
  using interchange, group, transaction, and purpose context.
- Implement `IX12CodeListProvider` to validate values against external,
  private, licensed, or application-managed code sets.
- Implement `IX12AcknowledgmentGenerator` to produce application-specific
  functional acknowledgment transactions.
- Configure tokenization, validation, diagnostic suppression, and
  normalization through their corresponding options records.
- Build application-specific transformations, projections, reports, and
  persistence around the public document model and structured diagnostics.

For example, an application can load schemas from its own source and supply
its own code-list provider to validation:

```csharp
IX12SchemaReader reader = new PartnerSchemaReader(configuration);
IX12SchemaProvider schemas = await X12SchemaReaderProvider.LoadAsync(reader);
IX12CodeListProvider codeLists = new PartnerCodeListProvider(configuration);

var diagnostics = await new X12Validator().ValidateAsync(
    document,
    schemas,
    codeLists,
    new X12ValidationOptions(
        SuppressedDiagnosticCodes: suppressedCodes));
```

Custom readers and providers are composed by the hosting .NET application.

## SDK example

Install the `NetX12` package:

```powershell
dotnet add package NetX12 --version 0.1.0
```

Then use the SDK directly:

```csharp
using System.Text;
using NetX12.Parsing;
using NetX12.Schemas;
using NetX12.Validation;
using NetX12.Writing;

const string x12 =
    "ISA*00*          *00*          *ZZ*SENDER         *ZZ*RECEIVER       *260101*1200*^*00501*000000001*0*T*:~" +
    "GS*FA*SENDER*RECEIVER*20260101*1200*1*X*005010~" +
    "ST*999*0001~" +
    "AK1*HC*1~" +
    "AK9*A*1*1*1~" +
    "SE*4*0001~" +
    "GE*1*1~" +
    "IEA*1*000000001~";

await using var input = new MemoryStream(Encoding.Latin1.GetBytes(x12));
var document = await new X12Parser().ParseAsync(input);
var catalog = await X12BuiltInCatalog.LoadAsync();
var diagnostics = await new X12Validator().ValidateAsync(
    document,
    catalog.Schemas,
    catalog.CodeLists);

var transaction = document.Interchanges[0].Groups[0].Transactions[0];
transaction.Select("AK1").Single().SetElement(1, "PO");

using var output = new StringWriter();
await new X12Writer().WriteAsync(document, output);

Console.WriteLine($"Diagnostics: {diagnostics.Count}");
Console.WriteLine(output);
```

## Command-line tool

Install the .NET 11 tool package:

```powershell
dotnet tool install --global NetX12.Tool --version 0.1.0
```

Use `netx12 --help` for the complete syntax. Common commands include:

```powershell
netx12 validate input.x12 diagnostics.json
netx12 normalize input.x12 normalized.x12 --changes changes.json
netx12 info input.x12 metadata.json
netx12 to-xml input.x12 document.xml
netx12 from-xml document.xml restored.x12
netx12 html input.x12 report.html
netx12 ack input.x12 acknowledgment.x12 --standard 999 --ta1 requested
```

To use a local package build instead of a published feed:

```powershell
dotnet pack src\NetX12\NetX12.csproj --configuration Release --output artifacts\packages
dotnet pack src\NetX12.Cli\NetX12.Cli.csproj --configuration Release --output artifacts\packages
dotnet add package NetX12 --version 0.1.0 --source artifacts\packages
dotnet tool install NetX12.Tool --version 0.1.0 `
  --tool-path artifacts\tool --source artifacts\packages
artifacts\tool\netx12.exe --help
```

Validation uses the bundled catalog by default. It can instead load
caller-supplied JSON schemas and code lists or another compatible map
directory:

```powershell
netx12 validate input.x12 diagnostics.json `
  --legacy-map-dir C:\authorized-x12-content
```

For repeatable file workflows, use `netx12 run workflow.json`. Relative paths
are resolved from the configuration file:

```json
{
  "continueOnError": true,
  "jobs": [
    {
      "command": "validate",
      "input": "inbound/claim.x12",
      "output": "reports/claim-diagnostics.json",
      "legacyMapDirectory": "content"
    },
    {
      "command": "normalize",
      "input": "inbound/claim.x12",
      "output": "normalized/claim.x12",
      "changes": "reports/claim-changes.json"
    }
  ]
}
```

## X12 content and licensing

The Apache-2.0 license in this repository applies to the original NetX12
software.

### Bundled transaction catalog

`src/NetX12/Content/Maps` contains the runtime XML map catalog and code lists
from pyx12 4.1.0. Those files retain the BSD-3-Clause terms reproduced in
`src/NetX12/Content/Maps/PYX12-LICENSE.txt` and are included in the NetX12 SDK
and tool packages. The package license expression is therefore
`Apache-2.0 AND BSD-3-Clause`.

X12 standards, implementation guides, code lists, transaction definitions,
examples, test data, and other X12-derived or proprietary content may still be
subject to separate ownership, usage restrictions, or license requirements.

Downstream users remain responsible for determining whether their use,
modification, or redistribution of X12 standards, implementation guides, code
lists, transaction definitions, or other third-party intellectual property
requires additional rights. This responsibility also applies to hand-authored
samples and fixtures in this repository; their presence does not grant rights
to underlying X12 intellectual property.

## Parity and roadmap

NetX12 implements a tested .NET equivalent of pyx12's generally available
engine workflows without claiming complete behavioral identity across every
legacy map or application integration.

## Build

Install the .NET 11 SDK, then run:

```powershell
dotnet restore NetX12.slnx
dotnet test NetX12.slnx --configuration Release
dotnet format NetX12.slnx --verify-no-changes
```
