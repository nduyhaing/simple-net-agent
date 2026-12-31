# Simple Net Agent

[![CI](https://github.com/nduyhaing/simple-net-agent/actions/workflows/ci.yml/badge.svg)](https://github.com/nduyhaing/simple-net-agent/actions/workflows/ci.yml)

A small AI agent platform in .NET that you run yourself. It works offline with a local model in Ollama, or with
Azure OpenAI and other model services.

## Features

- **Agents** with their own instructions, model, temperature and tools. One agent can ask others for help,
  and an agent can think before it answers.
- **Models** from Ollama, Azure OpenAI, OpenAI, Anthropic, Google Gemini or any OpenAI-compatible service.
- **Tools**: time, calculator, weather, web pages, web search and any MCP server.
- **Skills**: written instructions an agent opens when a task needs them.
- **Knowledge** from PDF, Word and text files, scans and pictures, web pages and pasted text, found by meaning and by
  exact words.
- **Connections**: a knowledge graph of the people, places and terms in the documents.
- **Drafts and copies**: prepare an agent before others see it, or start from a copy of another one.
- **Long chats** stay usable: their older part is summarized for the model.
- **Chat** with streaming replies, attached files and pictures, automatic titles, history, search, ratings,
  share links and personal preferences.
- **Cards and forms** inside answers, for agents that present things or need several details.
- **Appearance**: light or dark, in one of five colors.
- **Access** by account, role and agent, with two-step sign-in, optional self-registration and guests who need no
  account.
- **Administration** of users, models, tools and skills, with statistics of tokens and costs.
- **Monitoring** with OpenTelemetry, if you turn it on.

## Architecture

```mermaid
flowchart LR
    browser["Browser<br/>HTML and JavaScript"] -->|HTTP, streamed replies| app
    subgraph rancher["Rancher Desktop"]
        app["ASP.NET Core app<br/>API, agents, search"] --> db[("PostgreSQL<br/>+ pgvector")]
    end
    app --> models["Ollama, Azure OpenAI<br/>or another model service"]
    app --> tools["MCP servers,<br/>weather, web"]
```

One app and one database. The app serves the web page, runs the agents and searches the documents.
PostgreSQL holds everything else: accounts, agents, chats, documents, their vectors and connections.

## Technologies

- .NET 11 and ASP.NET Core minimal APIs
- [Microsoft Agent Framework](https://github.com/microsoft/agent-framework) and Microsoft.Extensions.AI
- [Model Context Protocol C# SDK](https://github.com/modelcontextprotocol/csharp-sdk)
- PostgreSQL 17 with [pgvector](https://github.com/pgvector/pgvector)
- [PdfPig](https://github.com/UglyToad/PdfPig) and [PDFtoImage](https://github.com/sungaila/PDFtoImage) for reading
  PDF files and [QRCoder](https://github.com/Shane32/QRCoder) for the two-step sign-in picture
- Plain HTML, CSS and JavaScript, with no build step
- OpenTelemetry, with the [Aspire dashboard](https://aspire.dev/dashboard/overview/) to look at it
- Docker Compose on Rancher Desktop

## Getting started

You need Windows, [Rancher Desktop](https://rancherdesktop.io) and, for local models, [Ollama](https://ollama.com).

### Quick start with Ollama

```powershell
git clone https://github.com/nduyhaing/simple-net-agent.git
cd simple-net-agent
.\start.ps1 -Provider ollama
```

Then open <http://localhost:5080> and create the administrator account. There is no default password.

The script creates `.env`, downloads the models, starts Rancher Desktop if needed, and builds and starts the
containers. The default models take about 3.5 GB of disk and run without a dedicated GPU. If Windows blocks the
script, run it with `powershell -ExecutionPolicy Bypass -File .\start.ps1 -Provider ollama`.

### Quick start with Azure OpenAI

1. In Azure, deploy a chat model and an embedding model.
2. Copy `.env.example` to `.env` and fill in the endpoint, the key and both deployment names.
3. Run `.\start.ps1 -Provider azure`.

You can switch later by running the script with the other provider. Agents and chats are kept. Documents are not
searchable until you add them again, because each embedding model has its own index; the app marks the ones affected.

### What starts

| Service | Address | Purpose |
| --- | --- | --- |
| `app` | <http://localhost:5080> | Web page and API |
| `db` | `localhost:5433` | PostgreSQL |

| `dashboard` | <http://localhost:5090> | Monitoring, only when turned on |

All accept connections from this computer only.

### Stop

```powershell
docker compose down
```

Your data stays in Docker volumes. `docker compose down --volumes` deletes it, including all accounts and chats.

## Configuration

Settings live in `.env`, which Git ignores. Run `start.ps1` again after changing them.

| Purpose | Variables |
| --- | --- |
| Default provider, `ollama` or `azure` | `LLM_PROVIDER` |
| Ollama models | `OLLAMA_CHAT_MODEL`, `OLLAMA_EMBEDDING_MODEL` |
| Attached text an Ollama model gets | `OLLAMA_ATTACHED_CHARACTERS` |
| Ollama on another computer | `OLLAMA_BASE_URL` |
| Azure OpenAI | `AZURE_OPENAI_ENDPOINT`, `AZURE_OPENAI_API_KEY`, `AZURE_OPENAI_CHAT_DEPLOYMENT`, `AZURE_OPENAI_EMBEDDING_DEPLOYMENT` |
| Web search ([Brave Search](https://brave.com/search/api/) key) | `BRAVE_SEARCH_API_KEY` |
| Limits for guests | `GUEST_REPLIES_PER_MINUTE`, `GUEST_REPLIES_PER_DAY` |
| Another OpenTelemetry collector | `OTLP_ENDPOINT`, `OTLP_HEADERS` |
| Ports and database password | `APP_PORT`, `DB_PORT`, `MONITORING_PORT`, `POSTGRES_PASSWORD` |

### More models

Administrators add services under **Models** and then pick a model for each agent. **Get models** asks the service
which ones it has. Document search always uses the embedding model from `.env`.

| Provider | Address |
| --- | --- |
| OpenAI | `https://api.openai.com` |
| Azure OpenAI | `https://<resource>.openai.azure.com` |
| Anthropic | `https://api.anthropic.com` |
| Google Gemini | `https://generativelanguage.googleapis.com` |
| Ollama | `http://host.docker.internal:11434` |

So far the app has been tested with Ollama only. The others use the same protocol but still need a test with a real key.

### Costs

**Statistics** counts tokens by agent, person, model and day, for any period. Enter what your provider charges under
**Prices of the models** to see the cost in US dollars too. It is an estimate: discounts, such as those for repeated
input, are not known to the app. Days begin at midnight UTC.

### Thinking

Turn on **Think before answering** for an agent whose model can reason. Answers to hard questions get better but
take longer. The thoughts appear folded above the answer if the service sends them; some, such as OpenAI, keep
them to themselves. With a model that cannot reason, the service may refuse the request.

## Attached files

**Attach** adds up to 5 files of 10 MB together to a question: PDF, Word, text and pictures (PNG, JPEG, WebP, GIF).
Pictures need a model that can see, such as the default `qwen3.5:2b`. Files stay with the chat, and the agent
still knows them in later questions. Up to 4 scanned pages of a PDF go along as pictures.
Guests cannot attach files, and share links show only the messages.

Ollama gives a model little room by default, so a local model reads only the first 8,000 characters of attached
text. The app says so when it cuts a file. To raise the limit, increase the context length in Ollama's settings
and then `OLLAMA_ATTACHED_CHARACTERS`. Other services get up to 100,000 characters.

## Cards and forms

An agent with **Answer with cards and forms** can show things as cards, with buttons that suggest what to say next, and
ask for several details at once with a form. What you press or fill in is sent as your next message, so you always see
what the agent gets. Only the newest answer can be used; older ones stay readable, also in shared chats.

The model describes them as data, and the page builds them. A model cannot add scripts, pictures or web addresses this
way. If it gets the format wrong, you see that data as text. Do not enter passwords into a form: they would be
stored in the chat like everything else.

## Speaking

**Speak** writes what you say into the message box, so you can correct it before you send it. Choose the language under
**Appearance**. The browser does the listening, not this app: most browsers send the sound to a service of their maker,
such as Google or Microsoft, even when the model runs on your own computer. Browsers without this feature, such as
Firefox, do not show the button. Outside this computer the microphone needs HTTPS.

## Long chats

A model can read only so much at once. When a chat grows too long, the app writes a short summary of its older
part in the background. The model then gets that summary, your own short messages from that part word for word, and
the newest messages. You still see the whole chat. A summary can lose or distort details, above all with a small
model, so for something new it is better to start a new chat.

This happens after about 4,000 characters with Ollama, half of `OLLAMA_ATTACHED_CHARACTERS`, and after 50,000 with
other services. Files from the older part stay available as long as there is room for them.

## Drafts, copies and limits

- Clear **Published** to keep an agent as a draft that only administrators can use.
- **Duplicate** copies the settings and documents of an agent to a new draft. Chats stay with the original.
- **Longest answer** stops an answer that gets too long, and says so. For an agent that thinks first, the thoughts
  count too, so leave enough room.

## Accounts and access

People sign in with a name and password. Administrators create the accounts, give them roles, and decide for each
agent who can use it, also for several people at once under **Roles**: everyone who signs in, only certain roles, or everybody including guests.

- Chats are private to their owner. Administrators cannot open them in the app; they see ratings, comments and
  token counts.
- A share link shows a chat as it was when the link was made, or a single answer with its question. **Shared links**
  lists all your links; there you can withdraw them or change when they expire.
- Guests' chats are not stored. They see how many messages are left today. Behind Docker all guests look like one
  address, so they share one limit.
- People can delete their own account, with all their chats, under **Password**. The last administrator cannot.
- API keys and access tokens are stored encrypted and never sent back to the browser.

### Self-registration

Under **Users**, administrators choose whether people can create their own account: not at all, which is the default,
after an administrator approves, or at once. New accounts are never administrators and have no roles, but once active
they can use every agent open to everyone who signs in.

### Two-step sign-in

With **Two-step sign-in**, signing in also takes a code from an authenticator app such as Google Authenticator or
Microsoft Authenticator. The app then shows 10 recovery codes, once. Keep them somewhere safe.

An administrator can turn it off under **Users** for somebody who lost the phone. If the only administrator has lost
both the phone and the recovery codes, run this in the project folder, with the right name at the end:

```powershell
docker compose exec db psql -U agent -d agent -c "UPDATE users SET two_factor_secret = NULL, recovery_codes = '{}' WHERE name = 'admin'"
```

## Knowledge

Administrators add knowledge under **Documents**, sorted into folders if they like:

- **Add files** takes PDF, Word (`.docx`), UTF-8 text files and pictures of up to 20 MB.
- **Add web page** copies the text of a public page as it is at that moment.
- **Add text** keeps text you paste.

Click a document to read the text the agent works with, which also shows whether a file was read correctly. The arrow
downloads the original. Documents added before this existed have none.

The app splits them into passages and searches those in two ways: by meaning, with vectors, and by the words they
contain, which finds names and product codes.

### Scans and pictures

Pages that are only pictures are read by the agent's own model, so it has to be one that can see, such as the default
`qwen3.5:2b`. This happens in the background: the list shows how many pages are left, and the work goes on after a
restart. If it fails, click the document and choose **Try again**.

- Expect one or two minutes for a page with a local model that runs on the processor alone. Chats with a local model
  have to wait while it reads a page.
- A PDF can have up to 100 such pages.
- Models can misread a scan, above all handwriting, tables and poor copies. Click the document to compare the text
  before you rely on it.

### Connections

Search finds passages that resemble the question. It misses answers spread over several documents, such as "which city
does the head of Orion work in?", when one file names the head and another the city. For an agent with **Find
connections between things in the documents**, its model reads every passage and notes who or what is connected and how.
A search then also returns the connections that lead away from the question and the passages found.

**Connections** next to the documents shows them as a picture and a list. They are stored in the same database.

- The model reads each passage, about 150 words, once. With a local model on the processor alone that takes roughly 10
  to 30 seconds each, so hours for a long book, and chats wait in between. With a paid service it costs tokens, which
  **Statistics** counts. It is off unless you turn it on.
- Only things named in the passage are kept, but a model can still connect them wrongly. A larger model does better;
  **Read everything again** starts over after you change it.

## Tools

| Tool | Notes |
| --- | --- |
| `current_time`, `calculate` | Work offline |
| `weather` | Uses [Open-Meteo](https://open-meteo.com/), free without a key for non-commercial use only |
| `read_web_page` | Public pages only; refuses this computer and the local network |
| `web_search` | Appears once `BRAVE_SEARCH_API_KEY` is set |
| MCP servers | Added under **MCP**, over Streamable HTTP |

An agent gets all tools of its MCP servers unless you pick some with **Choose tools** in its settings. Tools the server
adds later then stay off.

For an MCP server on this computer, use `http://host.docker.internal:<port>/...` as its address.

Tools can send parts of a chat to other services, and a web page can try to mislead the model. Give an agent only
the tools it needs, and connect only MCP servers you trust.

## Skills

A skill is a `SKILL.md` file, or a zip archive with one and other text files:

```markdown
---
name: refunds
description: Use when a customer asks for their money back.
---

1. Ask for the order number.
```

Add it under **Skills** and pick it for an agent. The agent sees the description and opens the instructions when a
request fits. Scripts in a skill can be read but are never run.

## Monitoring

```powershell
.\start.ps1 -Monitoring on
```

This starts the Aspire dashboard next to the app and prints its address with the key to sign in. It shows what happened
during a request and how long each part took: model calls with their tokens, tools, database queries and calls to other
services, together with logs and metrics. Questions, answers and documents are not part of it, but the
addresses of web pages an agent opens are. The dashboard keeps everything in memory, so it starts empty each time. `-Monitoring off` removes it again.

To use a collector of your own instead, set `OTLP_ENDPOINT`, and `OTLP_HEADERS` if it needs a key.

## Development

Run the tests in a container:

```powershell
docker build --target test .
```

GitHub Actions does the same for every push to `main` and every pull request. It also starts the app with its
database and searches the whole history for passwords and keys.

`dotnet test` works too, unless Windows Smart App Control blocks the freshly built files (error `0x800711C7`).

To run the app outside a container, start only the database with `docker compose up -d db`, then:

```powershell
$env:ConnectionStrings__Postgres = "Host=localhost;Port=5433;Database=agent;Username=agent;Password=<POSTGRES_PASSWORD from .env>"
dotnet run --project src/SimpleNetAgent
```

| Folder in `src/SimpleNetAgent` | Contents |
| --- | --- |
| `Agents` | Tools, skills, MCP, and building a runnable agent from a stored one |
| `Api` | HTTP endpoints and reply streaming |
| `Auth` | Accounts, sessions, limits and access rules |
| `Data` | PostgreSQL schema and queries |
| `Knowledge` | Reading, splitting, embedding and searching documents, and finding connections |
| `Llm` | Model providers and token counting |
| `wwwroot` | Web page |

To add a tool, write a method and list it in the constructor of `Agents/ToolBox.cs`.

## Limits

- The app serves plain HTTP to this computer only. Put it behind HTTPS before opening it to a network.
- Small local models sometimes pick the wrong tool or make mistakes. A larger one, set with `OLLAMA_CHAT_MODEL`,
  does better but is slower.

## Contributing

Bug reports, ideas and pull requests are welcome.

- Open an [issue](https://github.com/nduyhaing/simple-net-agent/issues) before a larger change.
- Keep pull requests small, and add tests for new behaviour.
- Never commit `.env` or any key.

## License

[MIT](LICENSE)
