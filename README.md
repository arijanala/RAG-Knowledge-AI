# Knowledge Assistant API

A local document Q&A / Retrieval-Augmented Generation (RAG) API built with **.NET 10**, **OpenCode CLI**, and **Qdrant**.

The current implementation accepts PDF documents, extracts their text, splits it into overlapping chunks, generates embeddings, stores those vectors in Qdrant, retrieves relevant passages for a question, and asks OpenCode CLI (`opencode/big-pickle`) to generate an answer grounded in the retrieved passages.

> **Project status:** The local indexing, vector storage, semantic search, and RAG question-answering flow have been tested with pdf files.

## 1. Architecture

```mermaid
flowchart TD
    A[PDF upload] --> B[.NET 10 Web API]
    B --> C[PdfPig: extract text]
    C --> D[Chunk text: 1000 chars, 150 overlap]
    D --> E[Local hashing embedder]
    E --> F[768-dimensional vectors]
    F --> G[Qdrant: knowledge_chunks]

    H[User question] --> B
    B --> I[Embed question with hashing embedder]
    I --> J[Qdrant cosine similarity search]
    G --> J
    J --> K[Top matching passages]
    K --> L[OpenCode CLI: opencode/big-pickle]
    L --> M[Answer + source passages + performance]
```

### Components

| Component | Purpose | Configuration used |
|---|---|---|
| .NET 10 / ASP.NET Core | HTTP API and orchestration | `net10.0` |
| PdfPig | PDF text extraction | NuGet package `PdfPig` |
| OpenCode CLI | Local model runtime | `opencode.exe` |
| `hashing embedder` | Text embeddings | 768 dimensions |
| `opencode/big-pickle` | Answer generation | Local chat model |
| Qdrant | Vector database | `http://localhost:6333` |
| Qdrant collection | Stores document chunks | `knowledge_chunks`, cosine distance |
| Docker Desktop | Runs Qdrant locally | Linux container, `linux/amd64` observed |

## 2. Prerequisites

Install the following on the development machine:

1. **Git** � to clone and version the project.
2. **.NET 10 SDK** � to build and run the API.
3. **Docker Desktop** � to run Qdrant in a container.
4. **OpenCode CLI for Windows** � to reach the chat model.
5. **Visual Studio Code** or another C# editor.

Versions recorded during the original development session:

- Docker Desktop: `4.100.1`
- Docker client / engine: `29.9.3`
- Docker context: `desktop-linux`
- Container platform: `linux/amd64`
- .NET target framework: `net10.0`

The exact .NET SDK patch version and OpenCode CLI version were not recorded. Check installed versions with:

```powershell
dotnet --version
docker --version
docker context show
opencode --version
```

## 3. Install and start OpenCode CLI

Install OpenCode CLI for Windows, run `opencode auth login`, then verify `opencode --version`.

- Embeddings: local `hashing embedder`; no model download.
- Chat: `opencode/big-pickle` through `opencode.exe`; set `OpenCode:Model` to change it.
- CLI path: `OpenCode:CliPath` or `OPENCODE_CLI_PATH`; empty auto-resolves `opencode.exe`.

## 4. Start Qdrant with Docker

Docker Desktop was configured with the `desktop-linux` context. The machine used `linux/amd64`.

Start Qdrant with persistent storage:

```powershell
docker volume create qdrant_storage

docker run -d `
  --name qdrant `
  -p 6333:6333 `
  -p 6334:6334 `
  -v qdrant_storage:/qdrant/storage `
  qdrant/qdrant
```

Check the container:

```powershell
docker ps
docker logs qdrant
```

Qdrant endpoints:

- HTTP API: `http://localhost:6333`
- gRPC: `localhost:6334`
- Dashboard: `http://localhost:6333/dashboard`

The API creates the `knowledge_chunks` collection when indexing if it does not already exist. Its vector configuration is 768 dimensions with cosine distance.

> If a container named `qdrant` already exists, do not run the `docker run` command again unchanged. Start the existing container with `docker start qdrant`.

## 5. Create or open the .NET project

The project used during development was:

```text
C:\Users\projects\RAG.Knowledge.AI
```

The target framework is `.NET 10` (`net10.0`).

If creating the project from scratch:

```powershell
mkdir RAG.Knowledge.AI
cd RAG.Knowledge.AI

dotnet new web
```

Install the PDF extraction dependency:

```powershell
dotnet add package PdfPig
```

The project uses the standard ASP.NET Core minimal API approach and `IHttpClientFactory` for calls to OpenCode CLI and Qdrant.

If you already have the working project, use its existing `.csproj` rather than recreating it.

## 6. Project configuration

The current `Program.cs` configures the services directly:

| Setting | Value |
|---|---|
| OpenCode CLI base URL | `opencode.exe` |
| Qdrant base URL | `http://localhost:6333` |
| Embedding model | `hashing embedder` |
| Chat model | `opencode/big-pickle` |
| Qdrant collection | `knowledge_chunks` |
| Vector size | `768` |
| Vector distance | Cosine |
| Indexing batch size | `32` |
| Chunk size | `1000` characters |
| Chunk overlap | `150` characters |

Both HTTP clients have explicit timeouts: five minutes for OpenCode CLI and two minutes for Qdrant.

For a more configurable deployment, move these values into `appsettings.json` or environment variables. Do not commit credentials or machine-specific secrets.

## 7. Build and run the API

From the project directory:

```powershell
dotnet restore
dotnet build
dotnet run --urls http://localhost:5080
```

The API should listen on:

```text
http://localhost:5080
```

Test the health endpoint:

```powershell
Invoke-RestMethod -Uri "http://localhost:5080/"
```

Expected response:

```json
{
  "message": "Knowledge Assistant API is running!"
}
```

Keep the terminal running while testing the endpoints.

## 8. API endpoints

| Method | Endpoint | Purpose |
|---|---|---|
| `GET` | `/` | Health check |
| `POST` | `/chat` | Send a message directly to OpenCode CLI |
| `POST` | `/documents/preview` | Extract PDF text and preview chunks without indexing |
| `POST` | `/documents/index` | Extract, chunk, embed, and store a PDF |
| `POST` | `/documents/search` | Retrieve similar document chunks |
| `POST` | `/documents/ask` | Retrieve passages and generate an answer using OpenCode CLI |

PDF endpoints accept a multipart form upload with the field name `file`.

### 8.1 Preview a PDF

```powershell
curl.exe -X POST `
  http://localhost:5080/documents/preview `
  -F "file=@C:\path\to\document.pdf;type=application/pdf"
```

Use preview first to check whether the PDF text is extracted correctly and how many chunks will be created.

### 8.2 Index a PDF

Example using the development CV:

```powershell
curl.exe -X POST `
  http://localhost:5080/documents/index `
  -F "file=@C:\Users\projects\RAG.Knowledge.AI\docs\Instructions.pdf;type=application/pdf"
```

The indexing endpoint:

1. Validates the uploaded PDF.
2. Extracts text page by page with PdfPig.
3. Splits text into chunks of approximately 1,000 characters with 150 characters of overlap, preferring word boundaries.
4. Embeds chunks with the local `hashing embedder`.
5. Stores the vectors and payload metadata in Qdrant.

Each Qdrant point includes metadata such as `documentId`, `fileName`, `chunkIndex`, `pageNumber`, and the chunk `text`.

### 8.3 Search indexed content

```powershell
$body = @{
    query = "What experience does this candidate have with event-driven architecture?"
    limit = 5
} | ConvertTo-Json

Invoke-RestMethod `
    -Uri "http://localhost:5080/documents/search" `
    -Method POST `
    -ContentType "application/json" `
    -Body $body
```

The search endpoint embeds the question with the same embedding model and uses cosine similarity to retrieve relevant Qdrant points.

Use this endpoint to inspect retrieval quality independently of answer generation.

### 8.4 Ask a question (RAG)

```powershell
$body = @{
    query = "What experience does this candidate have with event-driven architecture?"
    limit = 3
} | ConvertTo-Json

Invoke-RestMethod `
    -Uri "http://localhost:5080/documents/ask" `
    -Method POST `
    -ContentType "application/json" `
    -Body $body
```

The RAG endpoint:

1. Embeds the question.
2. Retrieves the most relevant chunks from Qdrant.
3. Builds a context containing the retrieved passages and source metadata.
4. Sends the question and context to `opencode/big-pickle` through `opencode.exe run --format json`.
5. Returns the generated answer, retrieved sources, and performance measurements.

The current RAG generation configuration uses OpenCode CLI, enables thinking (`OpenCode:Think=true`), applies no token generation limit, and sets `OpenCode:Temperature=0.1` (not applied to `opencode.exe`). `OpenCodeChatClient.ChatResult` exposes `DoneReason`/`Truncated`, currently `stop`/`false`; `/documents/ask` `AskResponse` does not include `doneReason`/`truncated`.

## 9. Verified indexing result

The first successful indexing test used `Instructions.pdf`.

```json
{
  "message": "Document indexed successfully.",
  "fileName": "Instructions.pdf",
  "pageCount": 2,
  "totalCharacters": 5601,
  "indexedChunks": 7,
  "embeddingModel": "hashing embedder",
  "vectorDimensions": 768,
  "collection": "knowledge_chunks"
}
```

Qdrant then reported:

- Collection status: green
- Points stored: 7
- Vector dimensions: 768
- Payload included the original chunk text and document metadata

Semantic search was also verified. For the event-driven architecture question, the top result had a similarity score of approximately `0.64` and retrieved CV evidence describing order and customer flows implemented with Azure Event Grid, Service Bus, and Front Door.

## 10. Git setup

Create a `.gitignore` in the project root. A suitable starting point for this .NET project is:

```gitignore
# Build output
bin/
obj/

# IDE
.vs/
.vscode/*
!.vscode/extensions.json
!.vscode/launch.json

# User-specific files
*.user
*.suo

# Logs
*.log

# Local configuration / secrets
appsettings.Local.json
appsettings.*.local.json
.env
.env.*

# OS
.DS_Store
Thumbs.db
```

Review the ignore rules against your own project before committing. Do not commit personal CVs, private documents, API keys, credentials, or local database/model data unless you explicitly intend to publish them.

Initialize and push the repository:

```powershell
cd C:\Users\projects\RAG.Knowledge.AI

git init
git add .
git status
git commit -m "Initial Knowledge Assistant API"
git branch -M main
git remote add origin https://github.com/<YOUR-USERNAME>/<YOUR-REPOSITORY>.git
git push -u origin main
```

Replace the remote URL with the repository URL created on GitHub (or your Git hosting provider).

Before `git add .`, inspect `git status` and confirm that the CV PDF, secrets, generated files, and local data are not included unintentionally.

## 11. Current limitations and next development steps

**Not inherited from Ollama.** There is no Ollama server, `qwen3:4b`, `nomic-embed-text`, or Ollama `num_predict`/`think=false` path in current code. These limitations apply to the current **OpenCode CLI + local hashing embeddings + Qdrant** implementation:

- The current implementation is a local development setup; it is not yet a production deployment guide. Service URLs/model/Qdrant settings are configuration (`OpenCode:*`, `Qdrant:*`, `App:ApiBaseUrl`), not hard-coded; production auth/secrets are not included.
- **Embeddings are not learned embeddings.** `HashingEmbeddingGenerator` uses deterministic FNV-1a bag-of-words + char trigrams, token weight `1.0`, trigram weight `0.3`, signed hashing, L2 normalization, `Qdrant:VectorSize=768`, cosine. No Ollama `nomic-embed-text`, no OpenCode embedding model. Retrieval quality depends on chunk boundaries, hashing collisions, chunking, `ScoreThreshold`, `DefaultLimit`/`MaxLimit`, `MaxContextTokens`, and `Hybrid`/`Rerank` settings. `Rerank=true` is not applied in `RagService`.
- **OpenCode generation limits are CLI/provider limits, not Ollama `num_predict`.** `OpenCode:Think=true`, `opencode run --thinking`, no `num_predict`/`num_ctx` CLI flags, no token-cap prompt injection, `NumPredict=0`, `NumCtx=0`, `OpenCode:MaxQueryLength=int.MaxValue`. `OpenCode:NumPredict`/`NumCtx` are API-compatibility fields, not applied. `OpenCode:Temperature` is passed in `ChatOptions` but not applied to `opencode.exe`. Provider/cloud rate limits and context limits still apply. `OpenCodeChatClient` reports `Truncated=false`, `DoneReason="stop"`; `MaxOutputChars=200_000`, `OpenCode:Timeout=00:02:00`, `OpenCode:MaxConcurrency`, `FallbackModel`, output-kill/timeout still apply. `ReasoningStripper` strips chain-of-thought from final output.
- **RAG prompt still constrains output style.** `Rag:SystemPrompt` asks concise evidence-based answers, `Rag:NumPredict` is not applied, `Rag:MaxContextTokens`, `Rag:CitationStyle`; `OpenCodeOptions.MaxQueryLength` no longer limits `/chat`, but `DocumentEndpoints` `/documents/*` still uses `MaxQueryLength`, `Retrieval:MaxLimit`, `Pdf:MaxFileSizeMb`, `Pdf:MaxPages`, `Pdf:MaxChunks`, `Chunking:*`, upload `32 MB`, `RateLimiting`, etc.
- **Document re-indexing:** `DocumentId` is stable `StableGuid.FromName("doc:{tenantId}:{fileName}")`, independent of `documentHash`; explicit `DocumentId` overrides. `/documents/index` reindexes (`Reindex=true`, predelete + rollback) same `documentId`. Changed same-name file keeps ID, old chunks are deleted before new upsert, `documentHash` payload updates; atomicity is “atomic-ish”, not transactional. `DocumentVersion` defaults `1` and is stored; `tenantId` scoping exists, `documentId`/point IDs include `tenantId`, UI uses `null`.
- PDF text extraction can contain encoding or spacing artifacts; scanned PDFs need OCR (`Pdf:OcrFallback` exists but OCR not implemented).
- Similarity scores are not calibrated confidence; source passages are returned, not guaranteed citation correctness.
- **Multi-file/folder UI:** `/index` supports PDF file(s) + folder via `webkitdirectory`, sequential `POST /documents/index`; **C# `/documents/index` API remains single-file `IFormFile file`**; preview UI previews all selected; `/documents/preview` API remains single-file. `/documents/index/async` remains single-file. Per-file `20 MB` UI cap; total request `32 MB`.
- `Dockerfile` builds app but does not install `opencode`; Qdrant + OpenCode CLI must be reachable. `setup.*` only checks OpenCode, doesn’t install/auth. `App:ApiBaseUrl` must match in-container port.

Possible next engineering tasks:

1. Add a real learned `IEmbeddingGenerator` (provider-owned; update Qdrant vector size/versioned collection).
2. Add server-side multi-file `/documents/index` and `/documents/preview`.
3. Transactional document replacement / backup old chunks before predelete; currently `Reindex=true` predelete + rollback-delete is “atomic-ish”, not transactional.
4. Apply `OpenCode:Temperature`, token limits, timeout, output policy if desired; pass `--standalone`/`--pure`/`--dir` only on CLI versions that support them.
5. Add OCR fallback, better PDF normalization, chunking evaluation.
6. Add tests for PDF extraction, chunking, indexing, retrieval, and answer generation.
7. Add structured logging and request correlation IDs.
8. Add authentication, remove/adjust `MaxQueryLength`/input-size/rate-limit settings for production.
9. Add Docker Compose for repeatable API + Qdrant startup; install `@opencode/cli`, `opencode auth login`, set `OPENCODE_CLI_PATH`, `Qdrant__BaseUrl`, `App__ApiBaseUrl`.
10. Review production `Rag:SystemPrompt`, `ReasoningStripper`, output token/thinking policy.
