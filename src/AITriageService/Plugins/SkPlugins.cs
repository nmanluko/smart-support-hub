// src/AITriageService/Plugins/KnowledgePlugin.cs
// SK native plugin — lets the AI search the knowledge base during triage

using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using Microsoft.SemanticKernel;
using System.ComponentModel;

namespace AITriageService.Plugins;

/// <summary>
/// Semantic Kernel plugin that wraps Azure AI Search for RAG.
/// The AI can call search_knowledge_base() during triage to find
/// relevant KB articles and include them in draft replies.
/// </summary>
public class KnowledgePlugin
{
    private readonly SearchClient _searchClient;
    private readonly ILogger<KnowledgePlugin> _logger;

    public KnowledgePlugin(SearchClient searchClient, ILogger<KnowledgePlugin> logger)
    {
        _searchClient = searchClient;
        _logger = logger;
    }

    [KernelFunction("search_knowledge_base")]
    [Description("Search the knowledge base for articles relevant to a customer issue. Returns article titles, summaries, and IDs.")]
    public async Task<string> SearchKnowledgeBaseAsync(
        [Description("The customer's question or issue description")] string query,
        [Description("Maximum number of articles to return (1-5)")] int maxResults = 3)
    {
        _logger.LogInformation("KB search: {Query}", query);

        try
        {
            var options = new SearchOptions
            {
                Size = Math.Clamp(maxResults, 1, 5),
                Select = { "id", "title", "summary", "category", "url" },
                QueryType = SearchQueryType.Semantic,
                SemanticSearch = new SemanticSearchOptions
                {
                    SemanticConfigurationName = "knowledge-base-semantic-config",
                    QueryCaption = new QueryCaption(QueryCaptionType.Extractive),
                },
            };

            var response = await _searchClient.SearchAsync<KbArticle>(query, options);
            var results = new List<string>();

            await foreach (var result in response.Value.GetResultsAsync())
            {
                results.Add($"[{result.Document.Id}] {result.Document.Title}: {result.Document.Summary}");
            }

            return results.Count > 0
                ? string.Join("\n", results)
                : "No relevant knowledge base articles found.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "KB search failed for query: {Query}", query);
            return "Knowledge base search temporarily unavailable.";
        }
    }

    private record KbArticle
    {
        public string Id { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string Summary { get; init; } = string.Empty;
        public string Category { get; init; } = string.Empty;
        public string Url { get; init; } = string.Empty;
    }
}

// ─────────────────────────────────────────────────────────────────────────────

// src/AITriageService/Plugins/TicketHistoryPlugin.cs
// Plugin to check customer's ticket history — informs priority decisions

namespace AITriageService.Plugins;

public class TicketHistoryPlugin
{
    private readonly HttpClient _ticketServiceClient;
    private readonly ILogger<TicketHistoryPlugin> _logger;

    public TicketHistoryPlugin(IHttpClientFactory httpClientFactory, ILogger<TicketHistoryPlugin> logger)
    {
        _ticketServiceClient = httpClientFactory.CreateClient("TicketService");
        _logger = logger;
    }

    [KernelFunction("get_customer_ticket_history")]
    [Description("Get a customer's recent support ticket history. Useful for identifying repeat issues or VIP customers.")]
    public async Task<string> GetCustomerHistoryAsync(
        [Description("The customer's email address")] string customerEmail)
    {
        try
        {
            var response = await _ticketServiceClient.GetAsync(
                $"/api/tickets?customerId={Uri.EscapeDataString(customerEmail)}&pageSize=5");

            if (!response.IsSuccessStatusCode)
                return "Customer history unavailable.";

            var content = await response.Content.ReadAsStringAsync();
            using var doc = System.Text.Json.JsonDocument.Parse(content);

            var total = doc.RootElement.GetProperty("total").GetInt32();
            var items = doc.RootElement.GetProperty("items");

            if (total == 0) return "No previous tickets for this customer.";

            var summaries = new List<string>();
            foreach (var item in items.EnumerateArray().Take(5))
            {
                var title = item.GetProperty("title").GetString();
                var status = item.GetProperty("status").GetString();
                var priority = item.GetProperty("priority").GetString();
                summaries.Add($"- [{priority}] {title} ({status})");
            }

            return $"Customer has {total} previous tickets:\n{string.Join("\n", summaries)}";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch customer history for {Email}", customerEmail);
            return "Customer history unavailable.";
        }
    }
}
