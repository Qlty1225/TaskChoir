using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestCallRecords()
    {
        var store = new Store(Path.Combine(sandbox, "call-evidence"));
        var synthetic = Guid.NewGuid().ToString("N");
        var user = A("caller") with { Model = "test-alias", Role = "role-must-stay-local", SealedKey = Store.Seal(synthetic) };
        var test = Conductor.ConnectionCheck(user, store.Workspace, HistoryMode.Plain);
        var part = test.Parts.Single();
        string probe = Conductor.BuildPrompt(test, part);
        Check(test.Probe && part.Challenge.Length == 15 && probe.EndsWith(part.Challenge) && !probe.Contains(user.Role) &&
            !probe.Contains(user.Label) && Conductor.ConnectionCheck(user, sandbox, HistoryMode.Plain).Parts[0].Challenge != part.Challenge,
            "one-time test sends a unique challenge without the member role or an unrelated draft");
        Reject(() => Conductor.ConnectionCheck(new Agent { Kind = Adapter.Metrics }, sandbox, HistoryMode.Plain),
            "local rules cannot impersonate a connection test");
        int n = 0;
        using var client = new HttpClient(new MockHttp(async req =>
        {
            var input = await req.Content!.ReadAsStringAsync();
            if (!input.Contains(part.Challenge) || input.Contains(user.Role) || req.Headers.Contains("X-Client-Request-Id"))
                throw new Exception("unexpected test content");
            var result = new HttpResponseMessage(++n == 1 ? HttpStatusCode.Unauthorized : HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    id = "response-55", model = "test-backend-2026-10", model_version = "build-22",
                    system_fingerprint = "fp_synthetic", extra = synthetic, extra_text = "not-for-export",
                    choices = new[] { new { finish_reason = "stop", message = new { content = part.Challenge } } },
                    usage = new
                    {
                        prompt_tokens = 48, completion_tokens = 12, prompt_tokens_details = new { cached_tokens = 0 },
                        completion_tokens_details = new { reasoning_tokens = 6 }
                    }
                }))
            };
            result.Headers.Add("X-Request-Id", "request-" + n);
            result.Headers.Add("X-Unrelated", synthetic);
            return result;
        }));
        var runner = new Fixture((req, token) => ApiAdapter.Run(req, token, client));
        var conductor = new Conductor(runner, TimeSpan.FromSeconds(5));
        await conductor.Execute(test, [user]);
        Check(part.Latest is { HttpStatus: 401, RequestId: "request-1", End: CallEnd.Failed, HasReply: false, Issue: CallIssue.ApiRejected,
            Submitted: not null, ResponseAt: not null, FirstTextAt: null, AnswerDigest: null, ReportedModel: null },
            "HTTP error keeps a request ID and status but never promotes an error body to a success");
        await conductor.Execute(test, [user], part);
        Check(test.Done && part.Calls.Count == 2 && part.Latest!.Attempt == 2 && part.Calls[0].Data.End == CallEnd.Failed &&
            part.Calls[0].Data.Id != part.Latest.Id && n == 2, "retry preserves the original failed attempt and assigns a unique ID");
        var live = part.Latest!;
        Check(live is { HasReply: true, HttpStatus: 200, RequestId: "request-2", RequestIdField: "x-request-id", ResponseId: "response-55",
            ModelVersion: "build-22", VersionField: "model_version", Fingerprint: "fp_synthetic", ModelSource: ModelEvidence.Api, ModelField: "model" },
            "response identifiers, version and fingerprint remain distinct");
        Check(live.DifferentModel && live.RequestedModel == user.Model && part.Model == "test-backend-2026-10" && live.ReportedModel == part.Model,
            "requested alias and returned model ID are independently visible");
        Check(live is { InputTokens: 48, OutputTokens: 12, CachedInputTokens: 0, ReasoningTokens: 6, ChallengeMatched: true } &&
            live.AnswerDigest == CallFacts.Digest(part.Answer) && live.AnswerDigest != CallFacts.Digest(part.Answer + "!"),
            "including explicit zero usage and exact normalized answer digests");
        Check(live.Started <= live.Submitted && live.Submitted <= live.ResponseAt && live.ResponseAt <= live.FirstTextAt &&
            live.FirstTextAt <= live.Finished, "API milestone times are monotonic in a normal round trip");
        string metadata = part.Calls[1].Metadata();
        Check(new[] { part.Challenge, user.Role, user.SealedKey, synthetic, "not-for-export", "/v1/chat", store.Workspace, "Authorization" }
            .All(s => !metadata.Contains(s)) && metadata.Contains("request-2") && metadata.Contains("response-55"),
            "metadata excludes bodies, credentials, unrecognized headers, endpoint paths and local folders");
        Check(!Store.Report(test).Contains("request-2") && !Store.Report(test).Contains(live.Id) &&
            Store.Report(test).Contains("build-22"), "answer report labels model evidence without receipt identifiers");
        store.Write(test);
        var loaded = store.Load().Single();
        Check(loaded.Parts[0].Calls.Count == 2 && loaded.Parts[0].Latest == live && loaded.Probe,
            "receipt history round trips with the parent task");
        test.Storage = HistoryMode.Encrypted;
        store.Write(test);
        var ciphertext = File.ReadAllText(Directory.GetFiles(store.History).Single());
        Check(!ciphertext.Contains("request-2") && !ciphertext.Contains(part.Challenge) &&
            store.Load().Single().Parts[0].Latest == live, "Windows account encryption includes IDs and answers");
        store.Delete(test);
        test.Storage = HistoryMode.Temporary;
        store.Write(test);
        Check(store.Load().Count == 0 && !Directory.EnumerateFiles(store.History).Any(), "temporary checks leave no standalone log or index");
        var interrupted = Conductor.ConnectionCheck(user, sandbox, HistoryMode.Plain);
        interrupted.Parts[0].Status = Step.Running;
        interrupted.Parts[0].Calls.Add(CallTrace.Begin(user, 1, false));
        store.Write(interrupted);
        var restored = store.Load().Single().Parts.Single();
        Check(restored.Status == Step.Cancelled && restored.Latest is { End: CallEnd.Interrupted, HasReply: false, Finished: null, Issue: CallIssue.Restarted },
            "startup marks interrupted attempts without replaying them or inventing a completion time");
        store.Delete(store.Load().Single());

        var unknown = Conductor.ConnectionCheck(user, store.Workspace, HistoryMode.Plain);
        using var empty = new HttpClient(new MockHttp(_ =>
        {
            var result = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    id = synthetic, model = "echo-" + synthetic, model_version = synthetic, system_fingerprint = "fp-01",
                    choices = new[] { new { finish_reason = "stop", message = new { content = "I claim to be model version 99" } } }
                }))
            };
            result.Headers.Add("x-request-id", synthetic);
            return Task.FromResult(result);
        }));
        var fake = new Fixture((req, ct) => ApiAdapter.Run(req, ct, empty));
        await new Conductor(fake, TimeSpan.FromSeconds(3)).Execute(unknown, [user]);
        Check(unknown.Parts[0].Latest is { HasReply: true, ModelSource: ModelEvidence.None, ReportedModel: null, ResponseId: null,
            ModelVersion: null, RequestId: null, ChallengeMatched: false, InputTokens: null, OutputTokens: null, Fingerprint: "fp-01" } &&
            unknown.Parts[0].Model == "" && !unknown.Parts[0].Calls.Single().Metadata().Contains(synthetic),
            "echoed credential, self-claimed model, requested alias and fingerprint cannot identify a backend version");

        var open = user with { Kind = Adapter.OpenAiResponses, Location = "" };
        var api = CallTrace.Begin(open, 1, false);
        string? header = null;
        using var responseClient = new HttpClient(new MockHttp(req =>
        {
            header = req.Headers.GetValues("X-Client-Request-Id").Single();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"request_id":"rid-local","responseId":"res-local","model":"returned","modelVersion":"2401",
                     "status":"completed","output":[{"type":"message","role":"assistant","content":[{"type":"output_text","text":"ok"}]}]}
                    """)
            });
        }));
        await ApiAdapter.Run(new Request(open, "synthetic", "", sandbox, false, api), default, responseClient);
        Check(header == api.Data.Id && api.Data is { ResponseId: "res-local", RequestId: "rid-local", RequestIdField: "request_id",
            ModelVersion: "2401", VersionField: "modelVersion" }, "OpenAI client correlation ID is distinct from a server-issued request ID");

        var offline = new Agent { Kind = Adapter.Actions };
        var local = Conductor.Create("offline", sandbox, Flow.Parallel, 1, [new(offline.Id)], "", [offline], true);
        await new Conductor(new AgentRunner(), TimeSpan.FromSeconds(5)).Execute(local, [offline]);
        Check(local.Done && !local.Parts.SelectMany(p => p.Calls).Any(), "offline rules never make it into the call ledger");
        var two = new[] { user, A("second") };
        var group = Conductor.ConnectionCheck(two, sandbox, HistoryMode.Encrypted, 2);
        Check(group.Parts.Select(p => p.Challenge).Distinct().Count() == 2 &&
            group.Parts.All(p => group.Parts.Where(x => x != p).All(x => !Conductor.BuildPrompt(group, p).Contains(x.Challenge))),
            "group connection checks issue independent codes with no cross-member context");
        var mixed = new Fixture(async (req, token) =>
        {
            req.Trace!.Data = req.Trace.Data with { Submitted = DateTimeOffset.UtcNow };
            await Task.Delay(50, token);
            req.Trace.TextReceived();
            return new Output(group.Parts[0].Challenge);
        });
        await new Conductor(mixed, TimeSpan.FromSeconds(3)).Execute(group, two);
        store.Write(group);
        var groupSaved = store.Load().Single();
        Check(groupSaved.Probe && groupSaved.Matched == 1 && groupSaved.Parts[1].Latest?.ChallengeMatched == false &&
            mixed.Peak == 2 && groupSaved.Storage == HistoryMode.Encrypted,
            "two concurrent tests can distinguish a misrouted reply after an encrypted reload");
        store.Delete(group);
        var held = Conductor.Create("held", sandbox, Flow.Relay, 1, [new(user.Id), new(two[1].Id)], "", two, true, confirmHandoffs: true);
        await new Conductor(new Fixture(), TimeSpan.FromSeconds(3)).Execute(held, two);
        Check(held.Parts[1].Status == Step.Waiting && held.Parts[1].Calls.Count == 0 && held.Parts[0].Latest?.HasReply == false,
            "an unsubmitted handoff or an uninstrumented answer cannot look like a transport-confirmed reply");
        var skip = Conductor.Create("skip", sandbox, Flow.Relay, 1, [new(user.Id), new(two[1].Id)], "", two, true);
        await new Conductor(new Fixture((r, t) => throw new HttpRequestException()), TimeSpan.FromSeconds(3)).Execute(skip, two);
        Check(skip.Parts[0].Latest is { End: CallEnd.Failed, Issue: CallIssue.Network } && skip.Parts[1].Status == Step.Skipped && skip.Parts[1].Calls.Count == 0,
            "a skipped dependency never has a receipt");
        await CheckClientEvidence();
    }

    private static async Task CheckClientEvidence()
    {
        var tool = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe");
        var cli = new Agent { Kind = Adapter.Codex, Name = "Test CLI", Location = tool, Model = "requested" };
        foreach (var kind in new[] { Adapter.Codex, Adapter.Claude })
        {
            var owner = cli with { Kind = kind };
            string flag = kind == Adapter.Codex ? "--ephemeral" : "--no-session-persistence";
            bool Launch(bool allow) => ProcessAdapter.LaunchInfo(new(owner, "synthetic", "", sandbox, false,
                CallTrace.Begin(owner, 1, allow))).ArgumentList.Contains(flag);
            Check(Launch(false) && !Launch(true), kind + " respects the native-history switch");
            foreach (var mode in Enum.GetValues<HistoryMode>())
            {
                var probe = Conductor.ConnectionCheck(owner, sandbox, mode);
                probe.KeepClientHistory = true;
                await new Conductor(new Fixture(), TimeSpan.FromSeconds(5)).Execute(probe, [owner]);
                Check(probe.Parts[0].Latest!.KeepNative == (mode == HistoryMode.Plain), kind + " history policy in " + mode);
            }
        }
        var receipt = CallTrace.Begin(cli, 1, true, "synthetic input");
        var guid = Guid.NewGuid().ToString();
        var output = ProcessAdapter.ParseCli(Adapter.Codex,
            JsonSerializer.Serialize(new { type = "thread.started", thread_id = guid }) + "\n" + """
            {"type":"item.completed","item":{"type":"agent_message","text":"sample reply","model":"untrusted-item"}}
            {"type":"turn.completed","usage":{"input_tokens":10,"cached_input_tokens":4,"output_tokens":9,"reasoning_output_tokens":3}}
            """, receipt);
        Check(output.Text == "sample reply" && receipt.Data is { ReportedModel: null, InputTokens: 10, OutputTokens: 9,
            CachedInputTokens: 4, ReasoningTokens: 3 } && receipt.Data.SessionId == guid, "Codex ignores model-like fields on answer items");
        var root = Directory.CreateDirectory(Path.Combine(sandbox, "native")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(root, "sessions",
            receipt.Data.Started.ToLocalTime().ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture))).FullName;
        string file = Path.Combine(folder, "rollout-fixture-" + guid + ".jsonl");
        string Native(string id, string last) => string.Join('\n',
            JsonSerializer.Serialize(new { type = "session_meta", payload = new { id, model_provider = "fixture", cli_version = "0.1.2" } }),
            """{"type":"turn_context","payload":{"turn_id":"turn-local","model":"session-model"}}""",
            JsonSerializer.Serialize(new { type = "event_msg", payload = new { type = "user_message", message = "synthetic input\r\n" } }),
            JsonSerializer.Serialize(new { type = "event_msg", payload = new { type = "task_complete", last_agent_message = last } }));
        File.WriteAllText(file, Native(Guid.NewGuid().ToString(), output.Text));
        CodexRecord.Observe(receipt, output.Text, root);
        Check(!receipt.Data.NativeFound && receipt.Data.ReportedModel == null, "wrong native thread ID is ignored even if its filename matches");
        File.WriteAllText(file, Native(guid, output.Text));
        CodexRecord.Observe(receipt, output.Text, root);
        Check(receipt.Data is { NativeFound: true, NativePromptMatched: true, NativeAnswerMatched: true, ClientVersion: "0.1.2",
            ModelVersion: null, ModelSource: ModelEvidence.Session, ModelField: "turn_context.model", ReportedModel: "session-model",
            TurnId: "turn-local", ModelProvider: "fixture" } && !receipt.Metadata().Contains("sample reply"),
            "native model settings, CLI version and final answer are checked without copying transcripts");
        CodexRecord.Observe(receipt, "changed", root);
        Check(receipt.Data.NativeAnswerMatched == false && CodexRecord.Find(receipt.Data with { KeepNative = false }, root) == null,
            "mismatched output is detected and ephemeral calls do not look up native files");
        var kept = receipt.Data with { AnswerDigest = CallFacts.Digest(output.Text) };
        File.AppendAllText(file, "\n" + Native(guid, "resumed conversation").Replace("session-model", "second-model"));
        var rechecked = CodexRecord.Recheck(kept, root);
        Check(rechecked is { NativeFound: true, NativePromptMatched: true, NativeAnswerMatched: true, SessionModel: "session-model" },
            "a resumed native session cannot overwrite the evidence of its first turn");
        File.WriteAllText(file, Native(guid, "edited").Replace("synthetic input", "altered"));
        Check(CodexRecord.Recheck(kept, root) is { NativePromptMatched: false, NativeAnswerMatched: false } &&
            kept.AnswerDigest == CallFacts.Digest(output.Text), "on-demand verification detects transcript changes without rewriting the receipt");
        var claude = CallTrace.Begin(cli with { Kind = Adapter.Claude }, 1, true);
        ProcessAdapter.ParseCli(Adapter.Claude, """
            {"session_id":"session-test","uuid":"result-test","result":"ok","subtype":"success",
             "modelUsage":{"model-A":{"inputTokens":41},"model-B":{"inputTokens":23}},
             "usage":{"input_tokens":64,"cache_read_input_tokens":35,"output_tokens":21}}
            """, claude);
        Check(claude.Data is { SessionId: "session-test", ResponseId: "result-test", ModelSource: ModelEvidence.ClientUsage,
            ReportedModel: "model-A + model-B", InputTokens: 64, CachedInputTokens: 35, OutputTokens: 21, ModelVersion: null },
            "Claude modelUsage can name multiple models, with no inferred backend version");
        var acp = cli with { Kind = Adapter.Acp };
        const string prefix = """
            {"id":1,"result":{"protocolVersion":1,"agentInfo":{"name":"Synthetic","version":"2.3.4"}}}
            {"id":2,"result":{"sessionId":"s","configOptions":[{"id":"choice","category":"model","type":"select","currentValue":"original"}]}}
            """;
        const string tail = """
            {"method":"session/update","params":{"sessionId":"other","update":{"sessionUpdate":"config_option_update","configOptions":[{"id":"choice","category":"model","type":"select","currentValue":"wrong"}]}}}
            {"method":"session/update","params":{"sessionId":"other","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"ignore"}}}}
            {"method":"session/update","params":{"sessionId":"s","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"hello"}}}}
            {"id":4,"result":{"stopReason":"end_turn","usage":{"inputTokens":7,"outputTokens":2}}}
            """;
        var selection = CallTrace.Begin(acp, 1, false);
        var sent = new StringWriter();
        var selected = await ProcessAdapter.SpeakAcp(new StringReader(prefix + "\n" + """{"id":3,"result":{}}""" + "\n" + tail),
            sent, new Request(acp, "fixture", "", sandbox, false, selection), default);
        Check(selected.Text == "hello" && selected.Model == "" && sent.ToString().Contains("session/set_config_option") &&
            selection.Data is { SessionId: "s", ModelSource: ModelEvidence.Selection, ModelField: "session/set_config_option",
                ClientVersion: "2.3.4", ReportedModel: null, InputTokens: 7, OutputTokens: 2 },
            "acknowledging an ACP switch is not a model report and other sessions cannot inject evidence");
        var configured = CallTrace.Begin(acp, 1, false);
        const string ack = """{"id":3,"result":{"configOptions":[{"id":"choice","category":"model","type":"select","currentValue":"requested"}]}}""";
        await ProcessAdapter.SpeakAcp(new StringReader(prefix + "\n" + ack + "\n" + tail),
            new StringWriter(), new Request(acp, "fixture", "", sandbox, false, configured), default);
        Check(configured.Data is { ReportedModel: "requested", ModelSource: ModelEvidence.Session, ModelVersion: null },
            "ACP model configuration is labeled as a session selection");
        var explicitModel = CallTrace.Begin(acp, 1, false);
        using var finalOutput = new StringReader(prefix + "\n" + ack + "\n" +
            tail.Replace("\"usage\":", "\"model\":\"returned-test\",\"modelVersion\":1337,\"usage\":"));
        await ProcessAdapter.SpeakAcp(finalOutput, new StringWriter(), new Request(acp, "fixture", "", sandbox, false, explicitModel), default);
        Check(explicitModel.Data is { SessionModel: "requested", ReportedModel: "returned-test", ModelVersion: "1337",
            ModelSource: ModelEvidence.ClientResult, VersionField: "session/prompt.modelVersion" },
            "explicit ACP result metadata is separate from its earlier session model and protocol version");
        var mismatch = CallTrace.Begin(acp, 1, false);
        var denied = new StringWriter();
        try
        {
            await ProcessAdapter.SpeakAcp(new StringReader(prefix + "\n" + ack.Replace("requested", "unwanted") + "\n" + tail),
                denied, new Request(acp, "private", "", sandbox, false, mismatch), default);
            throw new Exception("wrong ACP selection accepted");
        }
        catch (InvalidDataException)
        {
            Check(mismatch.Data is { ReportedModel: "unwanted", DifferentModel: true, Submitted: null } && !denied.ToString().Contains("session/prompt"),
                "an explicit ACP model mismatch prevents submission of the brief");
        }
    }
}
