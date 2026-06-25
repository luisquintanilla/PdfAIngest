# PdfAIngest

PDF ingestion for .NET AI applications. This repo contains two things:

## Demo: PDF Ingestion Comparison

The [`demo/`](demo/) directory has three standalone apps that compare progressive PDF ingestion approaches for RAG pipelines. Same PDF, same queries, different extraction strategies.

| App | What it does |
|-----|-------------|
| `01-naive.cs` | Flat `page.Text` extraction + fixed-size chunks |
| `02-onnx-layout.cs` | ONNX layout detection (RT-DETR) + block-based chunks |
| `03-full-pipeline.cs` | MEDI IngestionPipeline with element type metadata, MetadataAwareSectionChunker, type-aware ContextualChunkEnricher |

```bash
cd demo
dotnet run 01-naive.cs
dotnet run 02-onnx-layout.cs
dotnet run 03-full-pipeline.cs
```

See [`demo/README.md`](demo/README.md) for full setup, comparison metrics, and architecture docs.

## Reference App: AI Chat with Custom Data

The Aspire-based web app (`PdfAIngest.Web/`) is a full RAG chat UI that demonstrates chatting with PDF content. See setup instructions below.

---

# Reference App Setup

>[!NOTE]
> Before running this project you need to configure the API keys or endpoints for the providers you have chosen. See below for details specific to your choices.

### Known Issues

#### Errors running Ollama or Docker

A recent incompatibility was found between Ollama and Docker Desktop. This issue results in runtime errors when connecting to Ollama, and the workaround for that can lead to Docker not working for Aspire projects.

This incompatibility can be addressed by upgrading to Docker Desktop 4.41.1. See [ollama/ollama#9509](https://github.com/ollama/ollama/issues/9509#issuecomment-2842461831) for more information and a link to install the version of Docker Desktop with the fix.

# Configure the AI Model Provider

## Configure the document-AI OCR reader

The web app reads PDFs through `OcrDocumentReader(IOcrClient)` backed by keyless Foundry Mistral OCR.
Do not commit endpoints or keys. In Development, set the Foundry endpoint with user secrets:

```bash
/home/luquinta/.dotnet/dotnet user-secrets set "FoundryOcr:Endpoint" "https://<your-foundry-account>.services.ai.azure.com" --project PdfAIngest.Web/PdfAIngest.Web.csproj
```

`FoundryOcr:Model` is optional and defaults to `mistral-ocr-4-0`. The app uses `DefaultAzureCredential`
for Entra/managed identity authentication. The OCR primitives are aligned to the local preview2 feed
(`Microsoft.Extensions.DataIngestion*` and `Microsoft.Extensions.AI*` `10.8.0-dev`) declared in `nuget.config`.

## Setting up a local environment for Ollama
This project is configured to run Ollama in a Docker container. Docker Desktop must be installed and running for the project to run successfully. An Ollama container will automatically start when running the application.

Download, install, and run Docker Desktop from the [official website](https://www.docker.com/). Follow the installation instructions specific to your operating system.

Note: Ollama and Docker are excellent open source products, but are not maintained by Microsoft.


## Setting up a local environment for Qdrant
This project is configured to run Qdrant in a Docker container. Docker Desktop must be installed and running for the project to run successfully. A Qdrant container will automatically start when running the application.

Download, install, and run Docker Desktop from the [official website](https://www.docker.com/). Follow the installation instructions specific to your operating system.

Note: Qdrant and Docker are excellent open source products, but are not maintained by Microsoft.

# Running the application

## Using Visual Studio

1. Open the `.sln` file in Visual Studio.
2. Press `Ctrl+F5` or click the "Start" button in the toolbar to run the project.

## Using Visual Studio Code

1. Open the project folder in Visual Studio Code.
2. Install the [C# Dev Kit extension](https://marketplace.visualstudio.com/items?itemName=ms-dotnettools.csdevkit) for Visual Studio Code.
3. Once installed, Open the `Program.cs` file in the PdfAIngest.AppHost project.
4. Run the project by clicking the "Run" button in the Debug view.

## Trust the localhost certificate

Several Aspire templates include ASP.NET Core projects that are configured to use HTTPS by default. If this is the first time you're running the project, an exception might occur when loading the Aspire dashboard. This error can be resolved by trusting the self-signed development certificate with the .NET CLI.

See [Troubleshoot untrusted localhost certificate in Aspire](https://learn.microsoft.com/dotnet/aspire/troubleshooting/untrusted-localhost-certificate) for more information.

# Updating JavaScript dependencies

This template leverages JavaScript libraries to provide essential functionality. These libraries are located in the wwwroot/lib folder of the PdfAIngest.Web project. For instructions on updating each dependency, please refer to the README.md file in each respective folder.

# Learn More
To learn more about development with .NET and AI, check out the following links:

* [AI for .NET Developers](https://learn.microsoft.com/dotnet/ai/)
