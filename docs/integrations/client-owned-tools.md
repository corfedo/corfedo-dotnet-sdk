# Client-owned tools

A message may declare client tools: functions the application runs while Corfedo's
agent works. `client.Ai` declares them with `SendAiMessage.ClientTools`, and
`CorfedoChatClient` declares the `ChatOptions.Tools` functions. When the model calls
them, the run waits; the call that started the turn ends with the calls
(`AiRunStream.RequiredCalls`, or `FunctionCallContent` with
`FinishReason.ToolCalls`), and the application submits their results to the
conversation by call ID (`StreamToolResults`, or `FunctionResultContent` with the
conversation ID, as `UseFunctionInvocation` sends it).

What the SDK guarantees:

- A message or tool-result call returns each client tool call of its run turn to
  application code at most once, also when it reattached after a dropped connection.
  `Reattach` and `GetRunAsync` report open calls as `PendingCalls` and never as calls
  to run.
- A resubmission of identical results, after a lost response, is answered
  `alreadyResolved`; a different result for a resolved call is `conflict`.
- A result is JSON of at most 64 KiB, checked before sending.

What the application owns: executing the tool, its side effects and their
deduplication. Corfedo requests each call once and gives no exactly-once guarantee.
Pass the call ID to tools that accept an idempotency key. After a crash, look up the
call ID in the application's own records, then submit the result, run the tool, or
submit an error result saying the outcome is unknown; a wait left to expire
continues the run as `client_unresponsive`.

## Platform rules

The platform handles client tools as follows:

- **Binding.** Client tools are declared per run and frozen with it. Results are
  accepted only from the run's actor and originating client connection, for calls
  of one run of the addressed conversation whose waits are open.
- **Deduplication.** An identical repeat returns `alreadyResolved`; a different
  result for a resolved call is a `conflict`. A retry whose response was lost reaches
  the same run through its call IDs, even after the run completed.
- **Lifecycle.** Each call has a deadline; expiry, cancellation and disconnects are
  independent. Disconnecting never cancels the run; cancellation is explicit.
- **Execution ownership.** The logical SDK call that started the turn owns its calls,
  including across reconnects, and returns each call to application code at most
  once. Explicit reattach, other processes and run reads only observe pending calls.
  There is no server-side claim or fencing of execution: a claim records who started
  a tool, not what it did, and does not resolve a crash after execution; submission
  is already confined to one client connection.
- **Uncertain outcomes.** After a crash the application decides from its own records,
  using the call ID as the external action's idempotency key, and submits a result,
  runs the tool, or submits an error result; an expired wait continues the run as
  `client_unresponsive`.
- **Approvals.** Corfedo's core tools are read-only and have no approval waits;
  approval of a client tool is the application's, before it executes the call.
- **Results.** A result is JSON of at most 64 KiB, stored as client-provided and never
  used as evidence or authority.
- **Transport.** The public API streams server-sent events from the message and
  tool-result requests; AG-UI and `AGUIChatClient` are not used.
