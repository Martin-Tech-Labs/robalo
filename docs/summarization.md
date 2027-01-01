# Why Robalo asks for a summary in the last user message

![A leading system instruction can leave the model continuing a completed reply. Robalo asks for the summary in a final user message.](summarization.svg)

Robalo sends the older part of a conversation as individual chat messages, then appends one temporary **user** message asking for a summary. This gives the model a clear next task even when the last selected message is an assistant reply. It also avoids relying on a chat template accepting a **system** message at the end.

The distinction that matters is **where the old conversation ends and the new request begins**. A system prompt can work well when the conversation is quoted inside a new user message. Robalo keeps the original messages separate, so it needs to make that boundary clear another way.

## What goes to the model

Suppose the older part of the thread ends after the assistant explains a decision. More recent messages will be copied separately. The following example abbreviates the actual instruction.

```text
user       Which database should we use?
assistant  SQLite, because this is a single-user installation.
user       Summarize the conversation above for another assistant. Start with "Goal"…
```

Only the first two messages came from the thread. The last line is an instruction created for this model call. It does not become a user event, an unanswered question, or part of the history that gets copied forward.

1. [CompactionService selects the messages](../src/Robalo.Domain/Services/CompactionService.cs#L115-L152) from a snapshot. It walks backwards to reserve recent messages for copying, keeping at least four. The remaining prefix is the input to summarization. The cut is based on size and message count, so either speaker can end the prefix. Even a thread ending in a user question can have a prefix ending in an assistant answer.
2. The service converts each selected message through [ThreadMessage.FromContextMessage](../src/Robalo.Domain/Clients/Models/ThreadMessage.cs#L8-L22), preserving order, content and domain role. [LlmClient](../src/Robalo.Domain/Clients/LlmClient.cs#L34-L46) uses the normal chat conversion. User and assistant messages retain their roles. A previous Robalo summary becomes user-role content. There is no single text transcript with speaker labels.
3. The [summary instruction](../src/Robalo.Domain/Services/CompactionService.cs#L40-L43) asks for goals, constraints, decisions and reasons, completed work, outcomes and unresolved requests. It asks for exact identifiers where relevant, folds in earlier summaries and requests an opening of `Goal`. The current prompt gives a character target of `ceil(summaryMaxTokens × 0.8 × 4)`. The request also sets a separate output limit of `floor(summaryMaxTokens)`.
4. On success, the service [records a break and a summary](../src/Robalo.Domain/Services/CompactionService.cs#L206-L224) referencing the IDs of the selected messages, then copies the recent messages. The generated text has the domain role `Summary`. It remains distinct from both the temporary instruction and an ordinary assistant answer. On a later request, [the client maps that summary to the user role](../src/Robalo.Domain/Clients/Models/ThreadMessage.cs#L10-L16).

## Why the instruction moved

[Commit bf93190](https://github.com/Martin-Tech-Labs/robalo/commit/bf9319099a5d9ae72250446534c8c9172f793030) replaced `Insert(0, summaryPrompt)` with `Add(summaryPrompt)` and changed the role from `System` to `User`. The original implementation **prepended** a system instruction. A trailing system instruction was a separate alternative.

| Request shape | What the model or template sees |
|---|---|
| `system(summary task) → user → assistant` | The summary instruction is at the front. The final message looks like an answer that may be continued. |
| `user → assistant → system(summary task)` | The instruction is last, but a template that permits system messages only at the beginning will reject the request. |
| `user → assistant → user(summary task)` | The last message asks for a new answer about the preceding conversation. This is Robalo's current format. |
| `system(summary task) → user(quoted transcript and task)` | The old assistant answer is text inside the new request. Its original role can no longer determine how generation starts. |

**Why the last role matters.** A leading system instruction leaves the last speaker unchanged. In one test with Gemma, the selected history ended with a completed assistant reply and the model returned an empty response.

One possible explanation is *assistant prefill*. Some runtimes treat the last assistant message as the beginning of a reply to continue. If that reply already looks complete, generation may stop immediately. For example, [Hugging Face's text-generation pipeline](https://github.com/huggingface/transformers/blob/main/docs/source/en/chat_templating.md#L150-L181) switches to continuing the final message in this case. If the prefix ends with a user request, there is a different ambiguity. The most recent question still belongs to the old conversation. Appending the summary task addresses both endings.

**Why a trailing system message is not portable.** The client can construct a system message, but the model's template determines where it can appear. For example, [Qwen3.5-9B's published chat template](https://huggingface.co/Qwen/Qwen3.5-9B/blob/main/chat_template.jinja#L81-L88) explicitly rejects a system message after the first position. This applies in the middle of the history as well as at the end. We identified this risk from the template source without running a trailing-system test. It is not a universal rule of chat APIs.

**What the evidence establishes.** The commit records the change and also revises the wording, opening cue and length guidance. It does not include the original request and response or a controlled comparison of those changes. The examples above explain the compatibility risks. They do not identify which runtime behavior caused the original failure.

The current approach has a limitation too. If the selected history ends with a user message, two user messages occur in a row. [Ollama's template helper](https://github.com/ollama/ollama/blob/main/template/template.go#L290-L310) can merge adjacent messages of the same role. The instruction still comes last in the text, but the two messages may reach the model as one. A model requiring strict role alternation would need its own compatibility check.

## How other clients request summaries

![Robalo, OpenCode, local Codex and OpenClaw’s cold checkpoint can send individual messages. Pi and OpenCode’s fallback use a transcript.](summarization-clients.svg)

The links below pin the implementations reviewed. They describe the request each client constructs, before any provider-specific rendering. A project can have several paths.

### Pi

Pi explicitly [serializes the conversation to avoid continuing it](https://github.com/badlogic/pi-mono/blob/d5c6ac060b2949b62a0ff274da7e27fb10ed0cbb/packages/coding-agent/src/core/compaction/compaction.ts#L714-L746). It wraps the transcript in `<conversation>`, optionally adds `<previous-summary>`, and appends instructions for creating or updating the summary. Its [request builder](https://github.com/badlogic/pi-mono/blob/d5c6ac060b2949b62a0ff274da7e27fb10ed0cbb/packages/coding-agent/src/core/compaction/compaction.ts#L682-L699) supplies a dedicated system prompt and a single user message. Even if the quoted transcript ends with an assistant reply, the actual request ends with a user message.

### OpenClaw

OpenClaw's [checkpoint orchestration](https://github.com/openclaw/openclaw/blob/02a810229b7792fa03c63744906dc4e99510b3ad/src/agents/sessions/compaction/checkpoint.ts#L1061-L1079) can try a warm request before rebuilding one from session history. In the [rebuilt request](https://github.com/openclaw/openclaw/blob/02a810229b7792fa03c63744906dc4e99510b3ad/src/agents/sessions/compaction/checkpoint.ts#L764-L865), it fits the messages into the budget, appends the checkpoint instruction as a user message and passes the system prompt separately. It disables tool selection for that call.

### OpenCode

OpenCode [keeps the normal conversation prefix when it fits](https://github.com/anomalyco/opencode/blob/7fafc0befcd85966bf280547ee321973e98f679a/packages/core/src/session/compaction.ts#L505-L562) to reuse the prompt cache. It appends `Message.user(prompt)` and can add a further user instruction if the reply misses the expected format. When history needs shortening, OpenCode [converts exchanges into a text transcript](https://github.com/anomalyco/opencode/blob/7fafc0befcd85966bf280547ee321973e98f679a/packages/core/src/session/compaction.ts#L763-L843) and can shorten older exchanges first. The summary task still follows the material being summarized.

### Codex

The [local Codex path](https://github.com/openai/codex/blob/8eb11e410dab255ba2cb9ab4545b73e4805a3e1a/codex-rs/core/src/compact.rs#L284-L311) creates a user-role fragment from the configured compaction prompt and records it in a copy of the session history. Like Robalo and OpenCode, it places the user instruction after the individual messages. The [remote V2 path](https://github.com/openai/codex/blob/8eb11e410dab255ba2cb9ab4545b73e4805a3e1a/codex-rs/core/src/compact_remote_v2_attempt.rs#L279-L308) instead appends a dedicated compaction trigger. That client code does not reveal what prompt the server uses internally.

## What to verify when changing the model client

The [existing unit test](../test/Robalo.Domain.UnitTests/Services/CompactionServiceTests.cs#L269-L274) checks the selected messages, their order, the token limit and one extra final user message. It stops at the client boundary. It cannot tell us how a provider renders the request or whether the model produces a useful summary.

For a comparison on a specific model, keep the model, template, wording and output budget fixed. Try each request shape above with a history ending in an assistant answer, then with one ending in a user question. Record whether the backend accepts it and whether the reply summarizes the history, continues the assistant text or answers the old question. Include a previous summary to check that the new one carries forward unresolved work. This separates request validation from the quality of the generated summary.
