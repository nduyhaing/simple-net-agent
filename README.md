# Simple Net Agent

A small AI agent app in .NET. It runs on your own computer in Rancher Desktop and uses either
a local model (Ollama) or Azure OpenAI.

- Create agents with their own instructions and tools
- Give an agent tools: weather, web pages, web search and any MCP server
- Give an agent skills: written instructions it opens when a task needs them
- Give an agent PDF, Word and text documents to answer from, sorted into folders
- Let one agent ask others for help
- Chat with streaming replies and saved history
- Sign in with your own account, and choose by role who can use which agent

## Run it

You need Windows, [Rancher Desktop](https://rancherdesktop.io) and, for local models,
[Ollama](https://ollama.com).

```powershell
.\start.ps1 -Provider ollama
```

Then open <http://localhost:5080> and create the administrator account. If Windows blocks the script, run it with
`powershell -ExecutionPolicy Bypass -File .\start.ps1`.

The script creates `.env`, downloads the models, starts Rancher Desktop if needed, and builds and
starts the containers. The default models take about 3.5 GB of disk and run without a dedicated GPU.

### Use Azure OpenAI

1. In Azure, deploy a chat model and an embedding model.
2. Put the endpoint, key and both deployment names in `.env`.
3. Run `.\start.ps1 -Provider azure`.

Agents and chats are kept when you switch. Documents are not searchable until you add them again,
because each embedding model has its own index. The app marks the ones affected.

### Stop it

```powershell
docker compose down
```

Your data stays in a Docker volume. `docker compose down --volumes` deletes it.

### Add more models

An administrator can add OpenAI, Azure OpenAI, Anthropic, Google Gemini, Ollama or any other
OpenAI-compatible service under **Models**, then pick a model for each agent. API keys are stored encrypted.
Document search always uses the embedding model from `.env`.

### Add tools

- `weather` uses [Open-Meteo](https://open-meteo.com/), which is free without a key for non-commercial use only.
- `read_web_page` reads public pages. It refuses addresses on this computer and the local network.
- `web_search` appears once `BRAVE_SEARCH_API_KEY` is set in `.env`.
- **MCP** (administrators only) connects tools from MCP servers over Streamable HTTP. For a server on this
  computer, use `http://host.docker.internal:<port>/...` as the address.

Tools can send parts of a chat to other services, and a web page can try to mislead the model. Give an agent
only the tools it needs, and connect only MCP servers you trust.

### Add skills

A skill is a `SKILL.md` file, or a zip archive with one and other text files. It starts with a header:

```markdown
---
name: refunds
description: Use when a customer asks for their money back.
---

1. Ask for the order number.
```

An administrator adds it under **Skills** and picks it for an agent. The agent reads the instructions when a
request fits the description. Scripts in a skill can be read but are never run.

## Develop

```powershell
docker build --target test .
```

This runs the tests in a container. `dotnet test` works too, unless Windows Smart App Control blocks the
freshly built files (error `0x800711C7`).

To run the app outside a container, start only the database with `docker compose up -d db`, then:

```powershell
$env:ConnectionStrings__Postgres = "Host=localhost;Port=5433;Database=agent;Username=agent;Password=<POSTGRES_PASSWORD from .env>"
dotnet run --project src/SimpleNetAgent
```

| Folder in `src/SimpleNetAgent` | Contents |
| --- | --- |
| `Llm` | Provider settings and clients |
| `Auth` | Accounts, sessions and access rules |
| `Agents` | Tools, and building a runnable agent from a stored one |
| `Knowledge` | Splitting, embedding and searching documents |
| `Data` | PostgreSQL schema and queries |
| `Api` | HTTP endpoints and reply streaming |
| `wwwroot` | Web page (plain HTML, CSS and JavaScript) |

To add a tool, write a method in `Agents/ToolBox.cs` and list it in `All`.

## Limits

- The app only accepts connections from this computer and serves plain HTTP. Put it behind HTTPS before
  exposing it to a network.
- Documents can be PDF, Word (`.docx`) or UTF-8 text, up to 20 MB. Scanned PDFs contain only pictures and are refused.
- Small local models sometimes pick the wrong tool or make mistakes. A larger model, set with
  `OLLAMA_CHAT_MODEL` in `.env`, does better but is slower.

## License

[MIT](LICENSE)
