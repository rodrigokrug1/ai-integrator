# Integrador de IA

Um chat em grupo entre você e várias IAs trabalhando no **seu repositório**, cada uma com um papel. Por exemplo: o **Claude Code** como PO e desenvolvedor (lê o código, implementa, testa, commita e abre PR) e o **Muse**, da Meta, como QA (revisa PRs no GitHub, define cenários de teste e publica o parecer). Você conversa com todas ao mesmo tempo, em chats separados por assunto, e elas conversam entre si quando uma precisa da outra.

Roda na sua máquina. É feito em .NET 10 e Blazor.

![Chat com o Claude Code e o Muse trabalhando num bug](docs/imagens/06-chat.png)

> As imagens deste README foram geradas com um projeto fictício ("Loja Online") e respostas simuladas.

---

## Sumário

- [Funcionalidades](#funcionalidades)
- [Telas](#telas)
- [Arquitetura](#arquitetura)
- [Stack e tecnologias](#stack-e-tecnologias)
- [Integrações](#integrações)
- [Setup](#setup)
- [Configuração de um projeto](#configuração-de-um-projeto)
- [Dados, segurança e custos](#dados-segurança-e-custos)
- [Console (opcional)](#console-opcional)
- [Estrutura do repositório](#estrutura-do-repositório)
- [Limitações conhecidas](#limitações-conhecidas)
- [Licença](#licença)

---

## Funcionalidades

- **Chats por assunto, como no Claude.** A primeira mensagem vira o título, que pode ser renomeado. Todas as IAs do projeto participam de cada chat, e cada chat tem memória própria: uma sessão própria do Claude Code e um histórico próprio de cada IA via API.
- **Quem responde:**
  - sem menção, todos respondem na ordem configurada;
  - com `@Nome`, só o citado responde;
  - quando uma IA pede algo a outra (`Nome:` no começo da linha), a citada responde em seguida, até um limite de trocas automáticas. A conversa pausa quando alguém se dirige a você.
- **Contexto automático:**
  - o *contexto do projeto* (o que é, papéis, convenções, limites) vai no system prompt de todas as IAs;
  - no início de cada chat, o integrador lê as issues, os PRs e o status do repositório;
  - o botão **↻ Contexto do repositório** lê tudo de novo.
- **Claude Code de verdade no repositório**, usando a sua assinatura Claude, com uma lista explícita de comandos permitidos e bloqueados.
- **Qualquer IA compatível com a API da OpenAI** como participante: Muse (Meta), GPT, Gemini, OpenRouter, Ollama…
- **Ferramentas do GitHub para as IAs via API** (*tool calling*): ler issues, PRs, diffs e CI, comentar e criar issues, só nos repositórios que você liberar.
- **Anexos:** fotos, PDFs e arquivos de texto ou código, pelo 📎, colando com Ctrl+V ou arrastando para a caixa de mensagem.
- **Vários projetos**, com importação e exportação em JSON, sem chaves.
- **Avisos de resposta:** quando as IAs terminam de responder, o portal toca um som e mostra uma notificação do sistema (se você estiver em outra janela) ou um aviso no canto da tela (se estiver em outro chat). A aba mostra quantas falas novas chegaram, como "(2)". Liga e desliga em **Avisos**, no rodapé da lateral.
- **Custo visível** em cada fala e no total do chat.
- **Retomar qualquer chat** de onde parou: o estado é salvo depois de cada fala.

---

## Telas

### Primeiro uso

Com o portal vazio, ele oferece criar um projeto ou importar um projeto exportado.

![Boas-vindas](docs/imagens/01-boas-vindas.png)

### Projeto: pasta, contexto e regras da conversa

![Novo projeto](docs/imagens/02-novo-projeto.png)

### Agentes

O **Claude Code** tem papel, regras de resposta, modelo, modo de permissão e a lista de comandos que pode rodar sem perguntar:

![Agente Claude Code](docs/imagens/03-agentes.png)

Uma **IA via API** tem endpoint, modelo, chave (criptografada), raciocínio, preços por milhão de tokens e ferramentas do GitHub:

![Agente via API](docs/imagens/04-agente-api.png)

### Chat

Enquanto um agente trabalha, o portal mostra o que ele está fazendo e há quanto tempo:

![Agentes trabalhando](docs/imagens/05-chat-trabalhando.png)

O exemplo da primeira imagem do README mostra o fluxo completo:
1. A Ana manda um print.
2. O orquestrador traz as issues e os PRs.
3. O Claude analisa e pergunta ao Muse.
4. O Muse responde com os cenários de teste e devolve um pedido.
5. O Claude atende o pedido e pausa a conversa para a Ana decidir.

### Projetos

![Projetos](docs/imagens/07-projetos.png)

---

## Arquitetura

A solução tem três projetos. O **Core** concentra a lógica e não depende de interface; o **Web** (portal) e o **Console** são duas formas de usar o Core.

```mermaid
flowchart LR
    subgraph Navegador
        UI[Portal Blazor<br/>chat, projetos, agentes]
    end

    subgraph Web["AiIntegrator.Web (ASP.NET Core, localhost:5199)"]
        CM[ChatManager<br/>chats do projeto ativo]
        PS[PortalStore<br/>data/portal.json + Data Protection]
        MR[MarkdownRenderer<br/>Markdig]
        EP["/anexos e /projetos/{id}/exportar"]
    end

    subgraph Core[AiIntegrator.Core]
        CE[ConversationEngine<br/>rodadas, repasse, estado]
        AF[AgentFactory + SystemPromptBuilder]
        CCA[ClaudeCodeAgent]
        OAA[OpenAICompatibleAgent]
        GT[GitHubToolset]
        SS[SessionState<br/>runs/projeto/chat.json]
    end

    UI <-- SignalR --> CM
    CM --> CE
    CM --> PS
    CE --> AF --> CCA & OAA
    CE --> SS
    OAA --> GT
    CCA -- "claude -p (processo)" --> CLI[Claude Code CLI]
    CLI --> REPO[(Repositório<br/>na sua máquina)]
    OAA -- HTTPS --> API[API compatível com OpenAI<br/>Meta, OpenAI, Gemini…]
    GT -- "gh (processo)" --> GH[(GitHub)]
    CE -- "gh / git (contexto)" --> GH
```

### Componentes

| Componente | Responsabilidade |
|---|---|
| `ConversationEngine` | O canal. Guarda as mensagens e decide quem fala: rodada na ordem configurada, `@Nome`, ou repasse quando uma IA pede algo a outra. Entrega a cada agente só as mensagens novas desde a última fala dele. Salva o estado depois de cada fala e avisa a interface por eventos. |
| `ClaudeCodeAgent` | Roda o Claude Code em modo headless (`claude -p --output-format json`) na pasta do projeto. Mantém a sessão com `--resume`, aplica `--allowedTools`/`--disallowedTools` e libera a pasta de anexos com `--add-dir`. Remove `ANTHROPIC_API_KEY` do ambiente do processo para que o uso saia da assinatura. |
| `OpenAICompatibleAgent` | Chama qualquer endpoint de Chat Completions. Mantém o histórico do agente e executa o laço de *tool calling* com o `GitHubToolset`. Envia imagens e PDFs como conteúdo multimodal e calcula o custo pelo uso de tokens. |
| `GitHubToolset` | Ferramentas `ver_issue`, `ver_pr`, `ver_diff_pr`, `ver_checks_pr`, `comentar_pr`, `comentar_issue` e `criar_issue`. Cada uma vira um comando `gh` com argumentos fixos, sem shell, restrito aos repositórios e labels permitidos. |
| `SystemPromptBuilder` | Monta o prompt de cada agente com o papel dele, o dos outros, as regras do chat e o contexto do projeto. |
| `SessionState` / `TranscriptFile` | Estado do chat em JSON (mensagens, rodada, id da sessão do Claude, histórico das APIs, custos) e transcrição em Markdown. |
| `ChatManager` | Gerencia os chats do projeto ativo: cria, envia, para, renomeia, exclui, troca de projeto. Roda as falas em segundo plano no servidor, com um chat trabalhando por vez. |
| `PortalStore` | Projetos e agentes em `data/portal.json`, chaves de API criptografadas, importação e exportação. |

### Fluxo de uma mensagem

```mermaid
sequenceDiagram
    actor Ana
    participant Portal as Portal (Blazor)
    participant Engine as ConversationEngine
    participant Claude as Claude Code (CLI)
    participant Muse as Muse (API)
    participant GH as GitHub

    Ana->>Portal: mensagem + anexo
    Portal->>Engine: AddHumanMessage
    Engine->>GH: gh issue list / pr list (contexto, no 1º envio)
    Engine->>Claude: mensagens novas + caminhos dos anexos
    Claude-->>Engine: plano + "Muse: ..."
    Engine->>Muse: mensagens novas + imagem
    Muse->>GH: ver_issue (tool calling)
    Muse-->>Engine: cenários + "Claude: ..."
    Note over Engine: repasse: o Claude foi citado e ainda não respondeu
    Engine->>Claude: pedido do Muse
    Claude-->>Engine: "Ana, posso…?"
    Note over Engine: ninguém citou outra IA → pausa e espera a Ana
    Engine-->>Portal: eventos (mensagens, atividade, custo)
```

---

## Stack e tecnologias

| Camada | Tecnologia |
|---|---|
| Linguagem e runtime | C# / .NET 10 |
| Interface | ASP.NET Core Blazor Web App, modo *Interactive Server* (SignalR) |
| Cliente de IA | [OpenAI .NET SDK](https://github.com/openai/openai-dotnet) 2.x, apontado para qualquer endpoint compatível |
| Markdown | [Markdig](https://github.com/xoofx/markdig), com HTML desativado e links filtrados |
| Criptografia das chaves | ASP.NET Core Data Protection (no Windows, protegido pelo DPAPI do usuário) |
| Persistência | Arquivos JSON e Markdown (`System.Text.Json`), sem banco |
| Agente de código | Claude Code CLI em modo headless |
| GitHub | GitHub CLI (`gh`) e `git` |

---

## Integrações

| Integração | Para quê | Como | Autenticação |
|---|---|---|---|
| **Claude Code** | Agente que lê, edita e testa o código e usa git e `gh` | Processo `claude -p --output-format json` na pasta do projeto | Login da sua assinatura Claude (`/login`). Usa o crédito mensal do Agent SDK do plano |
| **Meta Model API (Muse)** | Agente via API (ex.: QA) | `POST /v1/chat/completions` em `https://api.meta.ai/v1` | Chave da API, cadastrada no portal ou numa variável de ambiente |
| **Outras APIs compatíveis com OpenAI** | Mais agentes | Endpoint e modelo configuráveis. O portal sugere OpenAI, Gemini (`/v1beta/openai/`), OpenRouter e Ollama | Chave por agente |
| **GitHub CLI** | Contexto do repositório (issues, PRs) e ferramentas das IAs via API | Processo `gh` com argumentos fixos | `gh auth login` |
| **git** | Status e `git diff --stat` depois de cada fala do Claude | Processo `git` | O do repositório |

---

## Setup

### Pré-requisitos

| Requisito | Observação |
|---|---|
| [.NET 10 SDK](https://dotnet.microsoft.com/download) | `dotnet --version` deve mostrar 10.x |
| [Claude Code](https://docs.claude.com/en/docs/claude-code) | Instale, rode `claude` uma vez e faça `/login` com a sua assinatura (Pro, Max…) |
| [GitHub CLI](https://cli.github.com/) | `gh auth login`. Necessário para o contexto do repositório e as ferramentas do GitHub |
| Git | O repositório do seu projeto clonado na máquina |
| Chave de API | Para cada IA via API, por exemplo a da [Meta Model API](https://ai.developer.meta.com/docs/) |

> ⚠️ **Não** deixe `ANTHROPIC_API_KEY` definida no ambiente. Se ela existir, o Claude Code passa a cobrar pela API em vez de usar a assinatura. O integrador remove essa variável do processo do Claude, mas outras ferramentas continuam afetadas.

### Instalação

```powershell
git clone https://github.com/rodrigokrug1/ai-integrator.git
cd ai-integrator
dotnet build AiIntegrator.slnx
dotnet run --project src/AiIntegrator.Web
```

O portal abre em **http://localhost:5199**.

### Executável (sem IDE)

Para abrir o portal com um duplo clique, sem Rider nem terminal:

```powershell
.\publicar.ps1
```

O script:
- publica o portal em `publish\`, dentro do repositório;
- cria o atalho **AI Integrator** na área de trabalho.

Ao abrir, o portal sobe em `http://localhost:5199` e o navegador abre sozinho. Se já estiver rodando, o atalho só abre a página. Fechar a janela do console encerra o portal.

- **Mesmos dados:** como o executável fica dentro do repositório, ele usa o mesmo `data\` (projetos e chaves) e o mesmo `runs\` (chats) do `dotnet run`. Para publicar em outra pasta, informe onde estão os dados em `DataRoot`, no `appsettings.json` ao lado do `.exe` (ex.: `"DataRoot": "D:\\projetos\\ai-integrator"`).
- **Outra máquina:** `.\publicar.ps1 -SelfContained` inclui o runtime do .NET no pacote (cerca de 100 MB). As chaves de API não vão junto, porque são criptografadas para o seu usuário do Windows.
- **Atualizar:** depois de um `git pull`, feche o portal e rode o script de novo.
- **Log:** a janela do console mostra cada rodada, cada fala (tempo, custo, tokens), comandos negados pelas regras do Claude Code, troca de sessão por estouro de contexto e erros com o detalhe completo. O mesmo log fica em `logs\portal-AAAAMMDD.log` (um arquivo por dia, guardado por 14 dias). Para ver também as ferramentas que as IAs chamam, troque `"AiIntegrator"` para `"Debug"` no `appsettings.json`.

### Primeiro projeto

1. Clique em **Criar projeto**. Outra opção é importar `exemplos/projeto-exemplo.json` em **Projetos → Importar**.
2. Informe o nome, a **pasta do repositório** e o seu nome na conversa.
3. Escreva o **contexto do projeto**: o que é, quem faz o quê, quem verifica o quê, convenções e limites. O formulário já vem com um modelo.
4. Nos agentes:
   - **Claude:** confira os **comandos permitidos**. O padrão permite ler e editar o código, commitar, fazer push só em branches `feat/`, `fix/` etc., e trabalhar com issues e PRs.
   - **Muse** (ou outra IA via API): cole a **chave da API**. Se quiser que ele use o GitHub, preencha as **ferramentas do GitHub**:
     ```json
     { "Enabled": true, "Repos": ["dono/repositorio"], "AllowWrite": true, "AllowedLabels": ["bug"], "Signature": "— Muse (QA)" }
     ```
5. Clique em **Testar** em cada agente. O Claude Code roda `claude --version`; a IA via API faz uma chamada mínima. Depois clique em **Salvar**.
6. Volte ao chat, clique em **+ Novo chat** e escreva o assunto.

---

## Configuração de um projeto

| Campo | O que faz |
|---|---|
| **Pasta do projeto** | Onde o Claude Code trabalha e onde `gh` e `git` rodam |
| **Seu nome na conversa** | Como as IAs te chamam (ex.: `[Ana]:`) |
| **Contexto do projeto** | Vai no system prompt de todas as IAs em todo chat |
| **Contexto do repositório** | Comandos e arquivos lidos no início de cada chat. Ex.: `[{ "Title": "Issues abertas", "Command": "gh", "Args": "issue list --state open --limit 40" }]` |
| **Uma rodada por mensagem** | Ligado (recomendado): cada mensagem sua gera uma rodada. Desligado: as rodadas seguem até o limite ou até todos encerrarem com `[CONCLUIDO]` |
| **Trocas automáticas entre IAs** | Quantas vezes, por mensagem sua, uma IA pode passar a vez a outra (padrão 4) |
| **Repositórios git na pasta** | Subpastas com repositórios próprios (ex.: `backend, frontend`), para o `git diff --stat` |

**Agente Claude Code**

| Campo | O que faz |
|---|---|
| Executável | `claude` (instalador nativo) ou `claude.cmd` (instalação via npm no Windows) |
| Modelo | Vazio usa o padrão da conta. `sonnet` costuma bastar e gasta menos crédito |
| Modo de permissão | `acceptEdits` (edita arquivos; comandos só da lista), `default` ou `plan` (só planeja) |
| Comandos permitidos e bloqueados | Regras do Claude Code, como `Bash(git commit *)` ou `Read`. O bloqueio vence a permissão, e o que não está na lista é negado sem perguntar |
| Turnos internos e timeout | Limites por fala |

**Agente via API**

| Campo | O que faz |
|---|---|
| Endpoint e modelo | Qualquer API compatível com Chat Completions |
| Chave | Cadastrada no portal (criptografada) ou numa variável de ambiente própria do agente (ex.: `MUSE_API_KEY`) |
| Raciocínio, temperatura e máx. tokens | Controlam custo e estilo. Raciocínio também conta como saída |
| Preços | US$ por milhão de tokens de entrada, de entrada em cache e de saída, para calcular o custo de cada fala |
| Ferramentas do GitHub | JSON com `Repos`, `AllowWrite`, `AllowedLabels`, `Signature`, `MaxChars` e `MaxCallsPerTurn` (padrão 20; `0` = sem limite) |

---

## Dados, segurança e custos

### Onde ficam os dados

| Pasta | Conteúdo | No Git? |
|---|---|---|
| `data/portal.json` | Projetos, agentes e chaves de API (criptografadas) | Não |
| `runs/<projeto>/<chat>.json` | Estado do chat, para retomar | Não |
| `runs/<projeto>/<chat>.md` | Transcrição legível | Não |
| `runs/<projeto>/<chat>.anexos/` | Anexos enviados | Não |

### Segurança

- **Só local:** o portal escuta apenas em `localhost`, porque guarda chaves e comanda o Claude Code no seu repositório. Não o exponha na rede.
- **Chaves:** são criptografadas com Data Protection e só valem na máquina e no usuário que as cadastrou. A exportação de projeto não inclui chaves.
- **Claude Code:** roda em modo não interativo. As regras de comando filtram pelo texto do comando e não são uma barreira absoluta, então **proteja a `main` no GitHub** com um ruleset que exija PR e não permita bypass.
- **IAs via API:** só alcançam os repositórios listados e só leem, comentam e criam issues. Não fazem merge, review nem mudam labels. O que publicam leva uma assinatura, porque o `gh` usa o seu usuário.
- **Conteúdo exibido:** o Markdown das falas é renderizado sem HTML cru, e os links passam por filtro. Os anexos só são servidos de dentro da pasta do chat, e arquivos HTML e de código são entregues como texto puro.

### Custos

- **Claude Code:** sai do crédito mensal do Agent SDK da sua assinatura. Cada fala mostra o custo equivalente em API, para você acompanhar o consumo.
- **IAs via API:** cobradas pelo provedor. Com os preços preenchidos, cada fala mostra custo e tokens (entrada, cache e saída).
- **Para gastar menos:**
  - um assunto por chat;
  - regras de resposta curtas;
  - raciocínio em `low`.
  - O conteúdo de anexos e os resultados de ferramentas são enviados só na fala em que chegam; depois, fica apenas uma menção no histórico.

---

## Console (opcional)

O portal é o caminho principal. O console roda uma sessão no terminal a partir de um arquivo de configuração:

```powershell
dotnet run --project src/AiIntegrator -- --config data/meu-projeto.json          # nova sessão
dotnet run --project src/AiIntegrator -- --config data/meu-projeto.json --list   # sessões salvas
dotnet run --project src/AiIntegrator -- --config data/meu-projeto.json --resume last
```

O modelo de configuração está em `src/AiIntegrator/appsettings.json`. Ao fim de cada rodada, aperte **Enter** para continuar, digite uma mensagem para entrar na conversa, ou digite `sair`.

A sessão do Claude Code de qualquer chat pode ser aberta no terminal, de forma interativa, com `claude --resume <id>`, rodado na pasta do projeto. O id fica no `.json` do chat, em `AgentStates`.

---

## Estrutura do repositório

```
AiIntegrator.slnx
src/
  AiIntegrator.Core/          motor (sem interface)
    Agents/                   IAgent, ClaudeCodeAgent, OpenAICompatibleAgent
    Tools/                    GitHubToolset (tool calling)
    ConversationEngine.cs     rodadas, @menções, repasse entre IAs, estado
    SystemPromptBuilder.cs    prompt de cada agente
    SessionState.cs           estado do chat, mensagens, anexos
    Config.cs                 projeto, agentes, preços, ferramentas
  AiIntegrator.Web/           portal Blazor
    Components/Pages/         Chat, Projetos, ProjetoEditar
    Components/Layout/        lateral com projetos e chats
    Services/                 ChatManager, PortalStore, ProjectTemplates, AgentTester, MarkdownRenderer, AttachmentTypes, FileLoggerProvider
    wwwroot/                  app.css, chat.js (Enter para enviar, anexos), notify.js (avisos de resposta)
  AiIntegrator/               console (opcional)
exemplos/                     projeto e contexto de exemplo
publicar.ps1                  gera o executável e o atalho na área de trabalho
docs/imagens/                 imagens deste README
```

---

## Limitações conhecidas

- **Um chat trabalhando por vez:** evita que duas sessões do Claude Code alterem o mesmo repositório ao mesmo tempo.
- **Progresso do Claude Code:** durante a fala, o portal mostra só que ele está trabalhando e há quanto tempo, sem o detalhe de cada arquivo ou comando.
- **IAs via API não executam o app:** avaliam pelo código, pelo CI e pelas evidências que o Claude traz.
- **PDF em IAs via API:** depende do provedor aceitar arquivos no endpoint de Chat Completions.
- **Sem autenticação:** o portal é de um usuário só e roda localmente.

---

## Licença

Distribuído sob a licença MIT. Veja [LICENSE](LICENSE).
