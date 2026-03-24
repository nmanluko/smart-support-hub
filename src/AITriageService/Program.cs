// src/AITriageService/Program.cs
// Wires up Semantic Kernel, Azure AI Search, Service Bus, and all plugins

using AITriageService.Agents;
using AITriageService.Plugins;
using AITriageService.Services;
using Azure;
using Azure.AI.OpenAI;
using Azure.Messaging.ServiceBus;
using Azure.Search.Documents;
using Microsoft.SemanticKernel;

var builder = WebApplication.CreateBuilder(args);

// ── Semantic Kernel setup ─────────────────────────────────────────────────
builder.Services.AddKernel()
    .AddAzureOpenAIChatCompletion(
        deploymentName: builder.Configuration["AzureOpenAI:DeploymentName"] ?? "gpt-4o",
        endpoint: builder.Configuration["AzureOpenAI:Endpoint"] ?? "",
        apiKey: builder.Configuration["AzureOpenAI:ApiKey"] ?? ""
    );

// Register SK plugins as services so they get DI'd into the kernel
builder.Services.AddSingleton(sp =>
{
    var searchEndpoint = new Uri(builder.Configuration["AzureAISearch:Endpoint"] ?? "https://placeholder.search.windows.net");
    var searchKey = new AzureKeyCredential(builder.Configuration["AzureAISearch:Key"] ?? "placeholder");
    return new SearchClient(searchEndpoint, "knowledge-base", searchKey);
});

builder.Services.AddScoped<KnowledgePlugin>();
builder.Services.AddScoped<TicketHistoryPlugin>();

// Wire plugins into Kernel via a factory
builder.Services.AddScoped<Kernel>(sp =>
{
    var kernel = sp.GetRequiredService<Kernel>();
    kernel.Plugins.AddFromObject(sp.GetRequiredService<KnowledgePlugin>(), "KnowledgeBase");
    kernel.Plugins.AddFromObject(sp.GetRequiredService<TicketHistoryPlugin>(), "TicketHistory");
    return kernel;
});

builder.Services.AddScoped<TriageAgent>();

// ── Azure Service Bus ─────────────────────────────────────────────────────
builder.Services.AddSingleton(new ServiceBusClient(
    builder.Configuration["AzureServiceBus:ConnectionString"] ?? ""
));

// ── HTTP client for calling TicketService ─────────────────────────────────
builder.Services.AddHttpClient("TicketService", c =>
{
    c.BaseAddress = new Uri(builder.Configuration["Services:TicketService"] ?? "http://ticket-service");
    c.Timeout = TimeSpan.FromSeconds(10);
});

// ── Background service — consumes Service Bus events ─────────────────────
builder.Services.AddHostedService<TicketTriageConsumer>();

// ── Health + observability ────────────────────────────────────────────────
builder.Services.AddHealthChecks()
    .AddAzureServiceBusQueue(
        builder.Configuration["AzureServiceBus:ConnectionString"] ?? "",
        "ticket-events",
        name: "servicebus");

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();
app.MapControllers();
app.MapHealthChecks("/health");

app.Run();
