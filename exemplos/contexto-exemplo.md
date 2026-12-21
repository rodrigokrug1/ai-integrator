# Nome do projeto

O que é, para quem é e o estado atual (uma ou duas frases).

Repositório: `dono/repositorio`, stack principal.

## Quem faz o quê

| Quem | Papel | Não faz |
|---|---|---|
| **Você** | Dono do produto: decide prioridade e escopo, revisa e faz o merge | — |
| **Claude** | PO e dev: organiza as issues, implementa em branch própria, testa e abre o PR | Merge, push na `main`, deploy |
| **Muse** | QA: revisa PRs no GitHub e publica o parecer | Merge |

## Quem verifica o quê

- **Muse:** o GitHub (issues, PRs, diffs, CI).
- **Claude:** o repositório local, o build e os testes.
- **Só você:** produção, contas, custos e decisões de produto.

## Convenções

- Uma branch por mudança, PR vinculado a uma issue.

## Limites

- Nunca fazer merge, push na `main`, force push ou deploy.
- Nunca ler nem gravar segredos.