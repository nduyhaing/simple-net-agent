# Simple Net Agent

A small AI agent app in .NET. It runs on your own computer in Rancher Desktop and uses either
a local model (Ollama) or Azure OpenAI.

- Create agents with their own instructions and tools
- Give an agent text documents to answer from
- Let one agent ask others for help
- Chat with streaming replies and saved history

## Run it

You need Windows, [Rancher Desktop](https://rancherdesktop.io) and, for local models,
[Ollama](https://ollama.com).

```powershell
.\start.ps1 -Provider ollama
```

Then open <http://localhost:5080>. If Windows blocks the script, run it with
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

## Develop

```powershell
dotnet test
```

To run the app outside a container, start only the database with `docker compose up -d db`, then:

```powershell
$env:ConnectionStrings__Postgres = "Host=localhost;Port=5433;Database=agent;Username=agent;Password=<POSTGRES_PASSWORD from .env>"
dotnet run --project src/SimpleNetAgent
```

| Folder in `src/SimpleNetAgent` | Contents |
| --- | --- |
| `Llm` | Provider settings and clients |
| `Agents` | Tools, and building a runnable agent from a stored one |
| `Knowledge` | Splitting, embedding and searching documents |
| `Data` | PostgreSQL schema and queries |
| `Api` | HTTP endpoints and reply streaming |
| `wwwroot` | Web page (plain HTML, CSS and JavaScript) |

To add a tool, write a method in `Agents/ToolBox.cs` and list it in `All`.

## Limits

- There is no sign-in. The app only accepts connections from this computer; add authentication before
  exposing it to a network.
- Documents must be plain text, such as `.txt`, `.md` or `.csv`. PDF and Word files are not read.
- Small local models sometimes pick the wrong tool or make mistakes. A larger model, set with
  `OLLAMA_CHAT_MODEL` in `.env`, does better but is slower.

## License

[MIT](LICENSE)
