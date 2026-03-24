// src/KnowledgeService/Program.cs + Ingestion + Retrieval

using Azure;
using Azure.AI.OpenAI;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;
using KnowledgeService.Ingestion;
using KnowledgeService.Retrieval;
using Serilog;

Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateLogger();

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();

var searchEndpoint  = new Uri(builder.Configuration["AzureAISearch:Endpoint"] ?? "");
var searchKey       = new AzureKeyCredential(builder.Configuration["AzureAISearch:Key"] ?? "");
var openAiEndpoint  = builder.Configuration["AzureOpenAI:Endpoint"] ?? "";
var openAiKey       = builder.Configuration["AzureOpenAI:ApiKey"] ?? "";

builder.Services.AddSingleton(new SearchClient(searchEndpoint, "knowledge-base", searchKey));
builder.Services.AddSingleton(new SearchIndexClient(searchEndpoint, searchKey));
builder.Services.AddSingleton(new OpenAIClient(new Uri(openAiEndpoint), new AzureKeyCredential(openAiKey)));

builder.Services.AddScoped<DocumentIngestionService>();
builder.Services.AddScoped<KnowledgeRetrievalService>();
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddHealthChecks();

var app = builder.Build();
app.UseSwagger();
app.UseSwaggerUI();
app.MapControllers();
app.MapHealthChecks("/health");
app.Run();

// ── Document Ingestion ────────────────────────────────────────────────────────
namespace KnowledgeService.Ingestion;

using Azure.AI.OpenAI;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;
using Azure.Search.Documents.Models;

public class DocumentIngestionService
{
    private readonly SearchClient _searchClient;
    private readonly SearchIndexClient _indexClient;
    private readonly OpenAIClient _openAiClient;
    private readonly ILogger<DocumentIngestionService> _logger;
    private const string IndexName = "knowledge-base";
    private const string EmbeddingModel = "text-embedding-ada-002";

    public DocumentIngestionService(
        SearchClient searchClient, SearchIndexClient indexClient,
        OpenAIClient openAiClient, ILogger<DocumentIngestionService> logger)
    {
        _searchClient = searchClient;
        _indexClient = indexClient;
        _openAiClient = openAiClient;
        _logger = logger;
    }

    public async Task EnsureIndexExistsAsync()
    {
        var index = new SearchIndex(IndexName)
        {
            Fields =
            [
                new SimpleField("id", SearchFieldDataType.String) { IsKey = true },
                new SearchableField("title") { IsFilterable = true, IsSortable = true },
                new SearchableField("content"),
                new SearchableField("summary"),
                new SimpleField("category", SearchFieldDataType.String) { IsFilterable = true, IsFacetable = true },
                new SimpleField("url", SearchFieldDataType.String),
                new SimpleField("updatedAt", SearchFieldDataType.DateTimeOffset) { IsSortable = true },
                new VectorSearchField("contentVector", 1536, "hnsw-config"),
            ],
            VectorSearch = new VectorSearch
            {
                Algorithms = { new HnswAlgorithmConfiguration("hnsw-config") },
                Profiles = { new VectorSearchProfile("vector-profile", "hnsw-config") },
            },
            SemanticSearch = new SemanticSearch
            {
                Configurations =
                {
                    new SemanticConfiguration("knowledge-base-semantic-config", new SemanticPrioritizedFields
                    {
                        TitleField   = new SemanticField("title"),
                        ContentFields = { new SemanticField("content") },
                        KeywordsFields = { new SemanticField("summary") },
                    })
                }
            }
        };

        await _indexClient.CreateOrUpdateIndexAsync(index);
        _logger.LogInformation("Azure AI Search index ensured: {Index}", IndexName);
    }

    public async Task IngestDocumentAsync(KbDocument document)
    {
        _logger.LogInformation("Ingesting document: {Title}", document.Title);

        // Chunk the content for better retrieval
        var chunks = ChunkContent(document.Content, maxChunkSize: 1000);

        var searchDocs = new List<KbSearchDocument>();
        for (int i = 0; i < chunks.Count; i++)
        {
            var chunk = chunks[i];
            var embedding = await GenerateEmbeddingAsync(chunk);

            searchDocs.Add(new KbSearchDocument
            {
                Id          = i == 0 ? document.Id : $"{document.Id}-chunk-{i}",
                Title       = document.Title,
                Content     = chunk,
                Summary     = i == 0 ? document.Summary : $"{document.Title} (part {i + 1})",
                Category    = document.Category,
                Url         = document.Url,
                UpdatedAt   = DateTimeOffset.UtcNow,
                ContentVector = embedding,
            });
        }

        await _searchClient.MergeOrUploadDocumentsAsync(searchDocs);
        _logger.LogInformation("Ingested {Count} chunks for '{Title}'", searchDocs.Count, document.Title);
    }

    private async Task<IReadOnlyList<float>> GenerateEmbeddingAsync(string text)
    {
        var response = await _openAiClient.GetEmbeddingsAsync(
            new EmbeddingsOptions(EmbeddingModel, [text]));
        return response.Value.Data[0].Embedding.ToArray();
    }

    private static List<string> ChunkContent(string content, int maxChunkSize)
    {
        var chunks = new List<string>();
        var paragraphs = content.Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        var current = new System.Text.StringBuilder();

        foreach (var para in paragraphs)
        {
            if (current.Length + para.Length > maxChunkSize && current.Length > 0)
            {
                chunks.Add(current.ToString().Trim());
                current.Clear();
            }
            current.AppendLine(para);
        }

        if (current.Length > 0) chunks.Add(current.ToString().Trim());
        return chunks.Count > 0 ? chunks : [content];
    }
}

// ── Retrieval ─────────────────────────────────────────────────────────────────
namespace KnowledgeService.Retrieval;

using Azure.Search.Documents;
using Azure.Search.Documents.Models;

public class KnowledgeRetrievalService
{
    private readonly SearchClient _searchClient;
    private readonly ILogger<KnowledgeRetrievalService> _logger;

    public KnowledgeRetrievalService(SearchClient client, ILogger<KnowledgeRetrievalService> logger)
    {
        _searchClient = client;
        _logger = logger;
    }

    public async Task<List<KbSearchResult>> SearchAsync(string query, int top = 5, string? category = null)
    {
        var options = new SearchOptions
        {
            Size = top,
            QueryType = SearchQueryType.Semantic,
            SemanticSearch = new SemanticSearchOptions
            {
                SemanticConfigurationName = "knowledge-base-semantic-config",
                QueryCaption = new QueryCaption(QueryCaptionType.Extractive),
                QueryAnswer = new QueryAnswer(QueryAnswerType.Extractive) { Count = 1 },
            },
            Select = { "id", "title", "summary", "category", "url" },
        };

        if (category != null)
            options.Filter = $"category eq '{category}'";

        var response = await _searchClient.SearchAsync<KbSearchDocument>(query, options);
        var results = new List<KbSearchResult>();

        await foreach (var result in response.Value.GetResultsAsync())
        {
            results.Add(new KbSearchResult
            {
                Id       = result.Document.Id,
                Title    = result.Document.Title,
                Summary  = result.Document.Summary,
                Category = result.Document.Category,
                Url      = result.Document.Url,
                Score    = result.Score ?? 0,
            });
        }

        _logger.LogInformation("KB search '{Query}' returned {Count} results", query, results.Count);
        return results;
    }
}

// ── Shared models ─────────────────────────────────────────────────────────────
public record KbDocument
{
    public string Id { get; init; } = Guid.NewGuid().ToString();
    public string Title { get; init; } = string.Empty;
    public string Content { get; init; } = string.Empty;
    public string Summary { get; init; } = string.Empty;
    public string Category { get; init; } = "General";
    public string Url { get; init; } = string.Empty;
}

public record KbSearchDocument
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; }
    public IReadOnlyList<float>? ContentVector { get; set; }
}

public record KbSearchResult
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Summary { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public double Score { get; init; }
}
