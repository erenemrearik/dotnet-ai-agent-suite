# Security policy

## Supported versions

There are no releases yet. Fixes go to the `main` branch.

## Reporting a vulnerability

Please don't open a public issue. Use GitHub's private reporting instead:
[Report a vulnerability](https://github.com/erenemrearik/dotnet-ai-agent-suite/security/advisories/new).

Include the commit or version, the input that triggers it, and what an attacker gains.
I aim to reply within a week. The advisory is published once the fix is on `main`.

## What counts

These tools read SQL that comes from AI agents, and the planned MCP server and plan tools will
connect to SQL Server. They are meant to be read-only, so these are
in scope:

- A way to make a tool change a database, its schema or its data.
- Input that runs on a server when the tool should only parse it or ask for its plan.
- Connection strings, credentials or database data leaking into tool output or logs.
- Input that makes the analyzer hang or use unbounded memory.

Out of scope: a script the analyzer rates wrongly (a missed or false finding is a bug, so
please open an issue), and issues in SQL Server, EF Core or ScriptDom themselves.
