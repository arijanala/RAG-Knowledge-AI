# Knowledge Assistant API

A local document Q&A / Retrieval-Augmented Generation (RAG) API built with **.NET 10**, **OpenCode CLI**, and **Qdrant**.

The current implementation accepts PDF, DOCX, Markdown, and plain-text documents, extracts their text locally, splits it into overlapping chunks, generates embeddings, stores those vectors in Qdrant, retrieves relevant passages for a question, and asks OpenCode CLI (`opencode/big-pickle`) to generate an answer grounded in the retrieved passages.

> **Project status:** The local indexing, vector storage, semantic search, and RAG question-answering flow have been tested with pdf files.

## Quick start from a fresh clone (Docker only)

**No .NET SDK, no local OpenCode installation, no local embedding service, and no local Qdrant are needed.** The image contains the app, BGE-small-en-v1.5 ONNX model files, OpenCode CLI v2, and the local Poppler/Tesseract tools used for optional OCR; Compose starts Qdrant on a private network.

1. Install **Docker Desktop** (or Docker Engine + Compose plugin) and make sure the daemon is running with Linux containers.
2. Clone and launch:

   ```powershell
   git clone <repository-url> RAG.Knowledge.AI
   cd RAG.Knowledge.AI
   docker compose up -d --build
   ```

3. Open **http://localhost:5085**. Upload a PDF, then use the Ask page. Health checks: `GET /live`, `GET /health`, `GET /ready`.
4. Operate it:

   ```powershell
   docker compose ps                 # status
   docker compose logs -f api        # API + OpenCode CLI logs
   docker compose down               # stop; keeps data in named volumes
   docker compose down -v            # stop AND delete PDFs, vectors, CLI state
   ```

Optional overrides — copy `.env.example` to `.env` and edit: `API_PORT` (if 5085 is busy), `QDRANT_API_KEY`, `OPENCODE_VERSION` (pin e.g. `2.4.2` for reproducible builds), `OPENCODE_WARMUP`, `OPENCODE_THINK`, `EMBEDDING_THREADS` (0 = ONNX Runtime chooses automatically), and `RETRIEVAL_HYBRID`.

Data lives in four named volumes: `api_blobs` (original source documents), `qdrant_storage` (vectors), `opencode_data` (CLI state), `dp_keys` (Blazor anti-forgery keys). `App_Data/` is gitignored; a fresh clone starts empty.

The API is published on loopback only and has **no authentication** — do not expose it to an untrusted network. Citations open the stored PDF inline in the browser's native viewer at the cited page.

Sections 2–11 below are the original Windows/local-development setup (SDK + local CLI + standalone Qdrant). Use them only if you intentionally want to run without containers.

## Production readiness (read before exposing this service)

**This build is still not safe to expose to an untrusted network.** The following are deliberate, unresolved blockers — not oversights:

| Blocker | Status | Required before production |
|---|---|---|
| Authentication / authorization | **Not implemented** | Add JWT/OIDC or an API-key scheme; protect `/api/v1`, Blazor routes, and health/OpenAPI endpoints as appropriate. |
| Tenant isolation | **Client-asserted** | Derive `tenantId` from an authenticated principal; reject client-supplied tenant IDs; add integration tests for cross-tenant access. |
| Qdrant hardening | **Dev setup only** | Private network + `Qdrant__ApiKey` from a secret store; never publish Qdrant ports to the host network. |
| Secrets | **None** | Move CLI credentials and Qdrant keys to a secret manager. |
| Durable indexing queue | **In-process** | Move job state off-process for multi-instance deployments. |
| Embedding operations | **Local ONNX, in-process** | Move inference behind a service or queue if API replicas must scale independently. |
| Hybrid retrieval | **Implemented, opt-in** | Enable `Retrieval:Hybrid`; Qdrant full-text results and vector results are combined with reciprocal-rank fusion. |
| Reranking | **Not implemented** | `Retrieval:Rerank` remains reserved and has no effect. |

Hardening already applied in this revision:

- Fixed the unconditional second CLI invocation on every `/ask` (a stray `` `n `` had commented out the empty-answer guard).
- Citations are validated against the chunks actually sent to the model, and `AskResponse.Citations` maps labels to source metadata.
- Search cache keys are canonical JSON + SHA-256 (no ambiguous colon-delimited collisions across queries/filters).
- Evidence is delimited/escaped and untrusted-data rules are placed last in the prompt.
- OpenCode CLI processes are concurrency-bounded, timeout applies to stdin, output buffers are synchronized, and timeouts kill the process tree.
- Qdrant scroll offsets preserve their JSON type; document lookups are filtered server-side; payload-index failures are logged.
- Config values are validated at startup; query/system-prompt lengths, score thresholds, uploads, preview size, and the async indexing queue are bounded.
- Rate limiting is partitioned by client IP with `Retry-After`; CORS uses an explicit allowlist; error responses no longer expose internal exception text.
- Container runs as a non-root user with a liveness probe on `/live`; development scripts bind Qdrant to loopback.
- Indexing retains the original source file; citations link to that file and PDF links open at the cited page. The supporting excerpt is shown with the source in the answer.

## 1. Architecture

```mermaid
flowchart TD
    A[PDF upload] --> B[.NET 10 Web API]
    B --> C[PdfPig: extract text]
    C --> D[Chunk text: 384 tokens, 64-token overlap]
    D --> E[Local BGE-small-en-v1.5 ONNX embedder]
    E --> F[384-dimensional vectors]

    F --> G[Qdrant: knowledge_chunks_bge_small_en_v1_5]

    H[User question] --> B
    B --> I[Embed question with BGE-small-en-v1.5]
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
| `BAAI/bge-small-en-v1.5` (ONNX int8) | Text embeddings | 384 dimensions, `[CLS]` pooling + L2 normalization |
| `opencode/big-pickle` | Answer generation | Local chat model |
| Qdrant | Vector database | `http://localhost:6333` |
| Qdrant collection | Stores document chunks | `knowledge_chunks_bge_small_en_v1_5`, cosine distance |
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

- Embeddings: local `BAAI/bge-small-en-v1.5` ONNX int8 model files in `Models/bge-small-en-v1.5`; no download or embedding service at runtime.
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

The API creates the `knowledge_chunks_bge_small_en_v1_5` collection when indexing if it does not already exist. Its vector configuration is 384 dimensions with cosine distance. A collection holding vectors from the old hashing embedder is intentionally not reused; index into the model-versioned collection.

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
| Embedding model | `BAAI/bge-small-en-v1.5` ONNX int8 |
| Chat model | `opencode/big-pickle` |
| Qdrant collection | `knowledge_chunks_bge_small_en_v1_5` |

| Vector size | `384` |
| Vector distance | Cosine |
| Embedding batch size | `32` |
| Chunk size | `384` tokens (approximately) |
| Chunk overlap | `64` tokens (approximately) |

Scanned-PDF OCR is optional and disabled by default. Set `Pdf:OcrFallback` to `true` to OCR pages with no extractable text. Docker includes Poppler and English Tesseract data. For local runs, install `pdftoppm` and `tesseract` with the configured language data, or set `Pdf:PdfToPpmPath` and `Pdf:TesseractPath` to their executable paths. `Pdf:OcrMaxDimension` and `Pdf:OcrLanguage` control rasterization and OCR; `Pdf:OcrTimeoutSeconds` is the total per-document OCR budget, including time waiting for the OCR slot.

Both HTTP clients have explicit timeouts: five minutes for OpenCode CLI and two minutes for Qdrant.

For a more configurable deployment, move these values into `appsettings.json` or environment variables. Do not commit credentials or machine-specific secrets.

## 7. Build and run the API

From the project directory:

```powershell
dotnet restore
dotnet build
dotnet run --urls http://localhost:5085
```

The API should listen on:

```text
http://localhost:5085
```

Test the liveness endpoint:

```powershell
Invoke-RestMethod -Uri "http://localhost:5085/live"
```

Use `/health` and `/ready` for dependency checks; `/live` is process-level only.

Keep the terminal running while testing the endpoints.

## 8. API endpoints

All API routes below are prefixed with `/api/v1`.

| Method | Endpoint | Purpose |
|---|---|---|
| `GET` | `/live`, `/health`, `/ready` | Liveness / dependency health |
| `POST` | `/chat` | Send a message directly to OpenCode CLI |
| `POST` | `/documents/preview` | Extract supported document text and preview chunks without indexing |
| `POST` | `/documents/index` | Extract, chunk, embed, and store a supported document |
| `POST` | `/documents/index/async` | Queue a supported document for background indexing |
| `POST` | `/documents/search` | Retrieve similar document chunks |
| `POST` | `/documents/ask` | Retrieve passages and generate an answer using OpenCode CLI |
| `GET` | `/documents/{documentId}/file` | Stream the retained source file (supports HTTP range) |

Document endpoints accept a multipart form upload with the field name `file`. Supported extensions are `.pdf`, `.docx`, `.md`, `.markdown`, and `.txt`; the maximum upload size is 20 MB by default.

### 8.1 Preview a document

```powershell
curl.exe -X POST `
  http://localhost:5085/api/v1/documents/preview `
  -F "file=@C:\path\to\document.docx"
```

Use preview first to check whether document text is extracted correctly and how many chunks will be created. DOCX extraction reads the Open XML document body; Markdown keeps headings, lists, and code while removing common formatting; plain text is decoded as UTF-8 (including BOM-marked UTF-16 files).

### 8.2 Index a document

Example using a DOCX file:

```powershell
curl.exe -X POST `
  http://localhost:5085/api/v1/documents/index `
  -F "file=@C:\path\to\document.docx"
```

The indexing endpoint:

1. Validates the file extension and size.
2. Extracts text locally with PdfPig for PDF, Open XML parsing for DOCX, and text readers for Markdown/TXT.
3. Splits text into token-aware chunks (384 tokens with 64-token overlap by default), preferring word boundaries.
4. Embeds chunks with the local `BGE-small-en-v1.5` ONNX model.
5. Stores the vectors and payload metadata in Qdrant.

Each Qdrant point includes metadata such as `documentId`, `fileName`, `chunkIndex`, `pageNumber`, and the chunk `text`. An exact SHA-256 hash of the uploaded file is checked before extraction/embedding; duplicate content returns HTTP `409` with code `DOCUMENT_DUPLICATE` and the existing `documentId`. The check is tenant-scoped when tenant IDs are supplied. The UI shows file-by-file indexing progress and displays validation, duplicate, and indexing-stage errors.

### 8.3 Search indexed content

```powershell
$body = @{
    query = "What experience does this candidate have with event-driven architecture?"
    limit = 5
} | ConvertTo-Json

Invoke-RestMethod `
    -Uri "http://localhost:5085/api/v1/documents/search" `
    -Method POST `
    -ContentType "application/json" `
    -Body $body
```

The search endpoint embeds the question with the same embedding model and uses cosine similarity to retrieve relevant Qdrant points. Set `Retrieval:Hybrid` to also search the indexed chunk text and fuse keyword and vector rankings. Hybrid mode creates a Qdrant full-text payload index on `text` (including for existing collections); its returned scores are fusion scores, not cosine similarity. Keyword matches are bounded to 5,000 candidates per request.

Use this endpoint to inspect retrieval quality independently of answer generation.

### 8.3.1 Evaluate retrieval quality

The evaluation runner is a dependency-free .NET 10 console project. It calls `/documents/search` and does not call an LLM. The API and Qdrant must be running first. From the repository root, run the included demo suite with PowerShell syntax (the backtick is the line-continuation character and must be the final character on each continued line):

```powershell
dotnet run --project tools/RetrievalEvaluation -- `
  --cases tools/RetrievalEvaluation/evaluation/demo-cases.json `
  --seed-demo `
  --base-url http://localhost:5085 `
  -k 2 `
  --label vector-only `
  --out tools/RetrievalEvaluation/evaluation/results/vector-only.json
```

If your current directory is `tools/RetrievalEvaluation`, use the shorter relative paths:

```powershell
dotnet run -- `
  --cases evaluation/demo-cases.json `
  --seed-demo `
  --base-url http://localhost:5085 `
  -k 2 `
  --label vector-only `
  --out evaluation/results/vector-only.json
```

Or run `.\tools\RetrievalEvaluation\run-demo.ps1` from the repository root, or `.\run-demo.ps1` from the evaluation project directory. It selects the correct paths and saves a report named for the label.

The demo option indexes four small synthetic PDFs, runs four known-answer retrieval cases against the top two results, then deletes those temporary documents. You should see four result lines plus aggregate Recall@2, MRR@2, and hit rate; the JSON report includes per-query results and Precision@2. Similarity rankings can vary with embedding/configuration, so scores are measured rather than assumed. The first run may take longer while the local embedding model warms up.

To compare hybrid search, set `RETRIEVAL_HYBRID=true` in `.env`, recreate the API container with `docker compose up -d --force-recreate api`, then rerun the command with `--seed-demo --label hybrid --out tools/RetrievalEvaluation/evaluation/results/hybrid.json`. For a local API process, set `$env:Retrieval__Hybrid = "true"` before starting it.

For your own corpus, copy `tools/RetrievalEvaluation/evaluation/retrieval-cases.template.json` to a new JSON file in that folder. Each case has a `query` and a `relevant` array; identify a passage by `documentId` and optionally `pageNumber` and `chunkIndex`. You can also identify it by `fileName`. Manually verify the relevant passage against the source document, then run the tool without `--seed-demo`. Keep the same suite and K when comparing settings. Reports under `tools/RetrievalEvaluation/evaluation/results/` are ignored by git.

### 8.4 Ask a question (RAG)

```powershell
$body = @{
    query = "What experience does this candidate have with event-driven architecture?"
    limit = 3
} | ConvertTo-Json

Invoke-RestMethod `
    -Uri "http://localhost:5085/api/v1/documents/ask" `
    -Method POST `
    -ContentType "application/json" `
    -Body $body
```

The RAG endpoint:

1. Embeds the current question, using the most recent prior exchange as retrieval context when supplied.
2. Retrieves fresh, relevant chunks from Qdrant for this turn.
3. Builds a context containing the retrieved passages and source metadata.
4. Sends the question and context to `opencode/big-pickle` through `opencode.exe run --format json`.
5. Returns the generated answer, retrieved sources (with deep links), and performance measurements.

The Ask page supports follow-up questions within the current page session. It sends at most the last three question/answer turns; the API enforces the same turn limit, a 6,000-character history limit, and a 512-token history budget. Conversation history helps resolve references but is not evidence: every turn performs retrieval again and citations must refer to that turn's retrieved passages. Use **New conversation** to clear the page history. Refreshing the page also starts a new conversation.

For API callers, include optional `history` entries in `POST /api/v1/documents/ask`:

```json
{
  "query": "What about its limitations?",
  "history": [
    {
      "question": "What does the report say about the system?",
      "answer": "It describes the indexing and retrieval workflow."
    }
  ]
}
```

The current RAG generation configuration uses OpenCode CLI, enables thinking (`OpenCode:Think=true`), applies no token generation limit, and sets `OpenCode:Temperature=0.1` (not applied to `opencode.exe`). `OpenCodeChatClient.ChatResult` exposes `DoneReason`/`Truncated`, currently `stop`/`false`; `/documents/ask` `AskResponse` does not include `doneReason`/`truncated`.

### 8.4 Clickable source citations

`AskResponse.Citations` includes `sourceNumber`, `sourceUrl`, and a short `text` excerpt. The Ask page renders each `[Source N, p. X]` in the answer as a link to:

```
/api/v1/documents/<id>/file#page=<page>
```

The file endpoint serves the PDF inline, so the browser's native PDF viewer opens it at the cited page. There is no custom viewer page and no text-level highlighting; use the excerpt shown with the source to locate the passage.

Storage details:

- Source PDFs are written to `DocumentStore:RootPath` (`App_Data/documents` by default, relative to the content root), keyed by a SHA-256 hash of `tenantId + documentId` — client filenames never become paths.
- Writes are atomic (temp file + replace) and per-document serialized; delete/reindex replaces or removes the blob.
- A failed blob save rolls back the vector upsert, so responses never advertise a dead link.
- Documents indexed before this change have no stored source; re-upload them to enable links. `/documents/{id}/file` returns `SOURCE_NOT_STORED` in that case.
- Set `DocumentStore:Enabled=false` to skip retention entirely.
- In production, mount `App_Data` on a persistent volume (or replace `IDocumentBlobStore` with object storage) and apply the same auth/tenant checks as the rest of the API.

## 9. Verified indexing result

The first successful indexing test used `Instructions.pdf`.

```json
{
  "message": "Document indexed successfully.",
  "documentId": "<stable-document-id>",
  "fileName": "Instructions.pdf",
  "pageCount": 2,
  "totalCharacters": 5601,
  "indexedChunks": 7,
  "documentHash": "<sha256>",
  "documentVersion": 1,
  "collection": "knowledge_chunks_bge_small_en_v1_5",
  "elapsedMs": 0,
  "warnings": []
}
```

After re-indexing with BGE, Qdrant should report:

- Collection status: green
- Vector dimensions: 384
- Payload includes the original chunk text and document metadata

The exact chunk count and elapsed time depend on the PDF and machine. Existing `knowledge_chunks` points from the hashing embedder are not compatible with this collection and must be re-uploaded.

Semantic search was also verified. A previous hashing-embedder run reported a top score around `0.64`; that number is not comparable to BGE cosine scores. Re-run `/documents/search` after indexing to establish the new baseline for your corpus.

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

This is still a local development setup, not a production deployment guide. Service/model/Qdrant settings are configuration (`OpenCode:*`, `Embedding:*`, `Qdrant:*`, `App:ApiBaseUrl`); authentication and secrets management are intentionally absent (see [Production readiness](#production-readiness-read-before-exposing-this-service)).

### Current limitations

- **Embeddings:** `BgeOnnxEmbeddingGenerator` runs `BAAI/bge-small-en-v1.5` int8 ONNX in-process: BERT WordPiece tokenizer, 512-token cap, `[CLS]` pooling, L2 normalization, 384 dimensions, stored in `knowledge_chunks_bge_small_en_v1_5`. Changing the embedder or vector size requires reindexing into a new collection. `Retrieval:Hybrid` is opt-in and combines Qdrant full-text and vector rankings; `Retrieval:Rerank` remains unimplemented.
- **Generation:** answers come from `opencode/big-pickle` through OpenCode CLI v2. `/ask` honors `OpenCode:Think`; `/chat` always runs without thinking. `NumPredict`/`NumCtx`/`Temperature` are API-compatibility fields not applied by the CLI, and there is no enforced output-token cap. Token counts are estimates when the CLI reports none; provider rate/context limits still apply. Timeouts, concurrency gating, fallback model, and output kill are enforced.
- **Prompting and input bounds:** evidence is escaped and delimited with data-only rules applied last; `Rag:MaxContextTokens` is reserved before packing evidence. Query length, score threshold, upload size/pages/chunks, async queue, rate limiting, and CORS are bounded.
- **Reindexing:** `DocumentId` is stable from tenant + filename; `Reindex=true` predeletes and rolls back on failure. Point IDs are `{documentId}:{chunkIndex}`, so tenant changes require a reindex. Atomicity is "atomic-ish", not transactional. `tenantId` is client-supplied and the UI passes `null`. Source PDF blobs are replaced atomically and removed on delete.
- **Retrieval quality:** cosine scores are not calibrated confidence; citations are validated against retrieved chunks, but correctness is not guaranteed.
- **PDF handling:** extraction can include encoding or spacing artifacts. Optional `Pdf:OcrFallback` uses local Poppler and Tesseract on pages where PDF text extraction returns no text; it is disabled by default and OCR quality depends on scan quality and installed language data. Citations use the browser's native PDF viewer; text-level highlighting is not provided.
- **Deployment:** no auth/tenant enforcement, no TLS, and the in-process indexing queue is not shared across replicas — run a single `api` replica until a durable queue exists. The multi-file UI uploads sequentially and the APIs remain single-file; per-file UI cap is 20 MB and the total request cap is 32 MB.

### Next engineering tasks

1. Add authentication/tenant enforcement derived from an authenticated principal, plus secrets management and a TLS reverse proxy.
2. Add retrieval eval tooling before changing embeddings, chunking, or adding reranking.
3. Replace the in-process indexing queue with a durable queue for multi-replica deployments.
4. Add server-side multi-file `/documents/index` and `/documents/preview`.
5. Improve OCR fallback quality and PDF normalization.
6. Move blobs to object storage and add auth checks on `/documents/{id}/file`.
7. Add structured logging and request correlation IDs.

## 12. Docker deployment (API + OpenCode + Qdrant)

The image uses **Kestrel**, not IIS — IIS/ANCM only exists in Windows containers, while Qdrant is Linux-only. The stack is two Linux containers on a private bridge network:

```text
browser ──127.0.0.1:5085──> api (Kestrel + OpenCode CLI v2)
                                  │ HTTP
                                  └──────> qdrant:6333 (private network)
```

### Run it

```powershell
Copy-Item .env.example .env
docker compose build
docker compose up -d
docker compose logs -f api
```

Open `http://localhost:5085`. Liveness is `GET /live`; dependency readiness is `GET /ready`.

### What is in the image

- `mcr.microsoft.com/dotnet/aspnet:10.0` (Debian), published Release app.
- **BGE-small-en-v1.5 int8 ONNX** model files bundled under `/app/Models/bge-small-en-v1.5`; no embedding API or download at startup.
- **OpenCode CLI v2** installed from `https://opencode.ai/v2/install` into `/usr/local/bin/opencode`. It is a native binary — no Node.js runtime is needed. Pin the build with `OPENCODE_VERSION` in `.env`.
- Non-root user `app` (uid 10001), `DOTNET_EnableDiagnostics=0`, and a `/live` HEALTHCHECK (also in Compose).
- `HOME=/home/app`, `XDG_DATA_HOME`, `XDG_CONFIG_HOME` so OpenCode writes inside the writable home directory.

### Volumes and configuration

| Volume | Mount | Purpose |
|---|---|---|
| `api_blobs` | `/app/App_Data/documents` | Retained source documents for citation links |
| `qdrant_storage` | `/qdrant/storage` | Vector index |
| `opencode_data` | `/home/app/.local/share/opencode` | OpenCode v2 SQLite DB (accounts/settings) |
| `dp_keys` | `/home/app/.aspnet` | ASP.NET DataProtection keys (Blazor anti-forgery) |

Environment overrides are in `.env`: `API_PORT`, `QDRANT_API_KEY`, `OPENCODE_VERSION`, `OPENCODE_WARMUP`, `OPENCODE_THINK`, and `EMBEDDING_THREADS` (0 = ONNX Runtime chooses). The API port is published on **loopback only**; Qdrant publishes no host port at all (the API reaches it over the private network). Put a TLS reverse proxy in front of the API before exposing it beyond localhost.

`App__ApiBaseUrl` is intentionally `http://localhost:8080` inside Compose: Blazor Server makes these HTTP calls from the container itself, not from the browser. `API_PORT` only changes the published host port.

### Credentials

The configured model `opencode/big-pickle` is a bundled free model, so no login is required. For other providers, OpenCode v2 stores credentials in `opencode.db` (not a writable `auth.json`); choose one:

- Set the provider's supported key on the container process, e.g. `OPENAI_API_KEY=...` in `.env` and add it under `api.environment`.
- Or authenticate once into the `opencode_data` volume:

```powershell
docker compose run --rm --entrypoint /bin/bash api
# inside the container:
opencode auth login
exit
```

Legacy `auth.json` files are imported into the database on first migration. Never bake credentials into the image.

### Caveats

- Auth/tenant enforcement is still not implemented; do not expose the API directly to an untrusted network.
- Documents indexed by an older build live in `knowledge_chunks` and cannot be queried by this build. Re-upload them into `knowledge_chunks_bge_small_en_v1_5`.
- Citations rely on the browser's native PDF viewer; there is no custom viewer or text highlighting.
- The in-process indexing queue is not shared across replicas; run a single `api` replica unless you replace it with a durable queue.
