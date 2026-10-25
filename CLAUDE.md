@AGENTS.md

## Orchestration

The main session is the orchestrator. It does not write feature code itself. Instead it:

1. Splits each request along the ownership map in `AGENTS.md` and dispatches each part to the owning subagent in `.claude/agents/` (`domain-data`, `application-api`, `ai-integration`, `frontend`, `qa-test`).
2. Runs independent agents in parallel with `isolation: "worktree"`, then merges their worktrees.
3. Relays every `## Handoff` block to its receivers, in contract order: domain-data → application-api / ai-integration → frontend → qa-test.
4. Advances to the next build phase only when the current phase's gate in `AGENTS.md` is met.
