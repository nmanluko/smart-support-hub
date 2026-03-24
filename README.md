# Smart Support Hub 🏢

A **production-grade enterprise support platform** built as a **.NET 8 microservices system** powered by **Microsoft Semantic Kernel** and the **Azure AI Foundry** stack. Each service is independently deployable, communicates via Azure Service Bus, and the AI layer uses Semantic Kernel's plugin system and RAG pipeline for intelligent ticket handling.

## ✨ Features

- **AI-powered triage** — Semantic Kernel agent classifies priority, category, sentiment, and drafts replies
- **RAG knowledge base** — Azure AI Search with vector + semantic retrieval surfaces relevant KB articles
- **Event-driven architecture** — all inter-service communication via Azure Service Bus topics
- **YARP API Gateway** — single entry point with JWT auth, rate limiting, and health-checked routing
- **Real-time dashboard** — SignalR pushes live metrics to the frontend
- **SLA tracking** — auto-deadline calculation by priority, breach detection
- **Auto-escalation** — AI triage can auto-promote ticket priority when it detects critical signals
- **Full audit log** — every status change, assignment, and comment is persisted in PostgreSQL
- **Structured AI output** — Semantic Kernel uses `response_format: json_object` for reliable parsing

## 🏗️ Architecture

```
                        ┌──────────────────┐
  Clients ─────────────►│   API Gateway    │ YARP + JWT + Rate Limiting
                        │   (port 8080)    │
                        └────────┬─────────┘
                                 │ routes to
          ┌──────────────────────┼──────────────────────┐
          │                      │                       │
          ▼                      ▼                       ▼
  ┌───────────────┐    ┌──────────────────┐    ┌──────────────────┐
  │ TicketService │    │ KnowledgeService │    │ AnalyticsService │
  │  (port 5001)  │    │  (port 5004)     │    │  (port 5005)     │
  │  EF Core +    │    │  Azure AI Search │    │  SignalR Hub     │
  │  PostgreSQL   │    │  RAG pipeline    │    │  Metrics store   │
  └───────┬───────┘    └──────────────────┘    └──────────────────┘
          │
          │ publishes events
          ▼
  ┌────────────────────────────────┐
  │     Azure Service Bus          │
  │   topic: ticket-events         │
  └──┬──────────────┬──────────────┘
     │              │              │
     ▼              ▼              ▼
┌──────────┐  ┌──────────┐  ┌───────────┐
│ AITriage │  │ Notifica-│  │ Analytics │
│ Service  │  │ tion Svc │  │ Consumer  │
│ SK Agent │  │ Email/SMS│  │           │
│(port5002)│  │(port5003)│  │           │
└──────────┘  └──────────┘  └───────────┘
     │
     │ Semantic Kernel plugins
     ├── KnowledgePlugin  (Azure AI Search)
     └── TicketHistoryPlugin (HTTP → TicketService)
```

## 🧠 Semantic Kernel Integration (Microsoft CoreAI)

The AI Triage Service is built on **Microsoft Semantic Kernel 1.14** — the same SDK powering Azure AI Foundry products:

```csharp
// Kernel with Azure OpenAI + plugins
builder.Services.AddKernel()
    .AddAzureOpenAIChatCompletion("gpt-4o", endpoint, apiKey);

// Native C# plugins exposed as AI tools
kernel.Plugins.AddFromObject(knowledgePlugin, "KnowledgeBase");
kernel.Plugins.AddFromObject(ticketHistoryPlugin, "TicketHistory");

// Auto-invoke: SK decides when to call plugins
var settings = new OpenAIPromptExecutionSettings {
    FunctionChoiceBehavior = FunctionChoiceBehavior.Auto(),
    ResponseFormat = "json_object",
    Temperature = 0.1,
};
var result = await kernel.InvokePromptAsync(prompt, new KernelArguments(settings));
```

### Plugin system
| Plugin | Trigger | What it does |
|--------|---------|-------------|
| `KnowledgePlugin` | `search_knowledge_base(query)` | Semantic search on Azure AI Search |
| `TicketHistoryPlugin` | `get_customer_ticket_history(email)` | HTTP call to TicketService for prior tickets |

### RAG Pipeline (KnowledgeService)
1. Documents chunked at ~1000 chars with paragraph awareness
2. Each chunk embedded via `text-embedding-ada-002`
3. Stored in Azure AI Search with vector + semantic config
4. Retrieved at triage time with hybrid vector + semantic search

## 🚀 Getting Started

### Prerequisites
- .NET 8 SDK
- Docker + Docker Compose
- Azure subscription (for Service Bus, OpenAI, AI Search)
  - OR use emulators for local dev (see below)

### 1. Clone and configure

```bash
git clone https://github.com/YOUR_USERNAME/smart-support-hub
cd smart-support-hub
cp .env.example .env
# Fill in your Azure credentials in .env
```

### 2. Start with Docker Compose

```bash
docker-compose up -d
```

Services will be available at:
| Service | URL |
|---------|-----|
| API Gateway | http://localhost:8080 |
| Ticket Service (direct) | http://localhost:5001/swagger |
| AI Triage Service | http://localhost:5002/swagger |
| Knowledge Service | http://localhost:5004/swagger |
| Analytics Service | http://localhost:5005 |

### 3. Run tests

```bash
dotnet test
```

### 4. Create your first ticket

```bash
curl -X POST http://localhost:8080/api/tickets \
  -H "Content-Type: application/json" \
  -d '{
    "title": "Cannot access billing portal",
    "description": "Getting 500 errors on the billing page since the last deployment. Our invoices are due today.",
    "customerId": "cust-001",
    "customerEmail": "finance@acme.com",
    "priority": "High",
    "category": "Billing"
  }'
```

The AI Triage Service will automatically:
1. Consume the `TicketCreated` event from Service Bus
2. Run the Semantic Kernel agent (searches KB, checks customer history)
3. Classify priority, category, sentiment
4. Draft a first response
5. Publish `TicketAITriageCompleted` event
6. Notification Service sends confirmation email
7. Analytics Service updates live dashboard

## 📡 API Reference

### Ticket Service
```http
POST   /api/tickets                         # Create ticket
GET    /api/tickets                         # List (with filters + pagination)
GET    /api/tickets/:id                     # Get single ticket
POST   /api/tickets/:id/assign              # Assign to agent
PATCH  /api/tickets/:id/status              # Update status
POST   /api/tickets/:id/comments            # Add comment
GET    /api/tickets/sla-breaching           # Tickets past SLA deadline
```

### Knowledge Service
```http
GET    /api/knowledge/search?q=query        # Search KB articles
POST   /api/knowledge/ingest                # Ingest a new document
```

### Analytics Service
```http
GET    /api/analytics/stats                 # Aggregate metrics snapshot
WS     /hubs/dashboard                      # SignalR live metrics stream
```

## 🧪 Tests

```bash
dotnet test tests/TicketService.Tests      # Domain model + SLA logic
dotnet test tests/AITriageService.Tests    # Triage agent + parsing
```

## 📁 Project Structure

```
src/
├── ApiGateway/             YARP reverse proxy, JWT, rate limiting
├── TicketService/          ASP.NET Core + EF Core + PostgreSQL
│   ├── Controllers/        REST endpoints
│   ├── Models/             Ticket aggregate root
│   └── Data/               EF Core DbContext
├── AITriageService/        Semantic Kernel agent
│   ├── Agents/             TriageAgent (SK + structured output)
│   ├── Plugins/            KnowledgePlugin, TicketHistoryPlugin
│   └── Services/           Service Bus consumer
├── NotificationService/    Email/SMS via Service Bus events
├── KnowledgeService/       Azure AI Search + RAG ingestion
├── AnalyticsService/       SignalR hub + metrics aggregation
└── Shared/                 Domain events + enums (shared contracts)
tests/
├── TicketService.Tests/    xUnit — domain model, SLA, audit log
└── AITriageService.Tests/  xUnit — triage parsing, priority logic
```

## 🏆 Interview Talking Points

- **Semantic Kernel plugins** — native C# functions exposed as AI tools with `[KernelFunction]` attribute
- **Auto function invocation** — SK decides when to call `search_knowledge_base()` vs answer directly
- **Event-driven microservices** — Azure Service Bus with dead-lettering, retry, and competing consumers
- **YARP gateway** — rate limiting, JWT auth, active health checks — no custom proxy code
- **RAG pipeline** — chunking strategy, vector + semantic hybrid search, embedding model choice
- **Aggregate root pattern** — Ticket encapsulates all business rules (SLA, escalation, audit)
- **Structured AI output** — `json_object` response format prevents hallucinated schema

## License
MIT
