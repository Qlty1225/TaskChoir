<p align="center">
  <img alt="TaskChoir" src="docs/mark.png" width="72">
</p>

<h1 align="center">TaskChoir</h1>
<p align="center"><strong>Give one task to a team of agents. Decide what they share.</strong></p>
<p align="center">
  <a href="#try-it-in-a-minute">Windows x64 setup</a> ·
  <a href="README.md">简体中文</a> ·
  <a href="docs/connections.md">Connect an agent</a> ·
  <a href="examples">Team templates</a>
</p>

TaskChoir brings up to six agents into a native Windows desktop window. Write the brief once, assign roles and compare answers without copying text between separate clients. You decide which results to carry into another round and who, if anyone, writes the final synthesis.

![Peer review with three example roles in the native desktop app](docs/workspace.png)

*This is a peer review session with three simulated agents. New teams start in coordinator mode. Screenshots show example data with shortened test paths.*

## Try it in a minute

1. Download and extract [TaskChoir-1.0.7-win-x64.zip](https://github.com/Qlty1225/TaskChoir/releases/download/v1.0.7/TaskChoir-1.0.7-win-x64.zip). The Windows x64 build includes its .NET runtime. To build it from source, use the [Windows build instructions](#build-on-windows).
2. Open **TaskChoir.exe**. The lower-left selector shows the current language. Click it to choose **English** or **简体中文**. The app remembers your selection. Choose **Offline demo** in the top right, then **Run offline**.
3. Compare the proposed C# patch, bug reproduction and regression checks. Click **Use next** on just the results you want. **Next round** opens an editable draft.
4. For a live session, open **Connections** and set up your own tools or API keys. Review the recipients and permissions before sending.

The built-in pagination exercise runs without a model, account, browser or network access. The desktop app starts no web server. The executable is unsigned. Compare the output of `Get-FileHash -Algorithm SHA256 .\TaskChoir-1.0.7-win-x64.zip` with the accompanying [SHA-256 checksum](https://github.com/Qlty1225/TaskChoir/releases/download/v1.0.7/TaskChoir-1.0.7-win-x64.zip.sha256).

### Drafts and quick navigation

Press `Ctrl+K` to find actions or recent sessions. Use the arrow keys and Enter, or Esc to dismiss. Use `Ctrl+N` for a new task, `Ctrl+H` for history and `Ctrl+L` for the call log.

Drop text or Office files on the brief, edit the preview and select **Insert text**. See [Review file contents](#review-file-contents) for formats and limits. Expand the editor for long briefs or undo an accidental clear immediately.

Press `Ctrl+S` in **My agents** to save the current brief, attachments, working folder, roles, coordinator and model overrides. **Drafts** supports search, preview, restore, update, save a copy and deletion. Restore uses current connections and requires another review before any dispatch. Connection credentials and execution grants are excluded.

Up to 24 drafts per history folder are encrypted for the current Windows account in `TaskChoir.drafts`. Switching folders or copying history leaves drafts in their original location. Submitted tasks keep their manually saved draft until you delete it. Temporary sessions and offline examples cannot be saved as drafts.

### Try the file exercise

Choose **Offline demo → File exercise**. Try a subtotal of 100 CNY, select **Lead omits page** and turn revisions off. The new policy gives free shipping at 100 CNY. The order charges 100 while the old page still shows 108. Both workers pass their own tests, but the integrated change passes only five of seven.

Select **Try with revisions** to rerun the same example. The lead revises once and both totals match. Choose **Stale shipping fee** to see a worker revise instead. Expand any step for the file changes and checks. The exercise uses temporary built-in data, bypasses live connections and leaves drafts, history and member profiles untouched.

![Checking the integrated order and page](docs/file-exercise-en.png)

## Choose a model and reasoning effort

Click **Model** beside a configured member. Enter a model ID or pick a saved ID or example. Edit **Saved choices** in Connections to keep up to 20 IDs for a member. Examples do not guarantee access. Choose **Use for task** for this member's steps in the current task, or **Save default** for future tasks. **Reset** clears a task override. A queued session keeps its approved settings.

**Use default** omits effort and lets the client or provider decide. Review each member's request before sending. Call details distinguish requested effort, ACP session settings and service reports. Missing reports stay unknown. See the [protocol notes](docs/connections.md) for limits.

Choose **List client models** or **List API models** on supported connections. Review the executable and working folder or the GET address before confirming. Search by name or ID. Codex can list effort options for each model. ACP reports levels for the selected model in a new empty session. Select another ID and read again to inspect its levels. A client may connect or retain the session. You can cancel a read. It times out after 20 seconds.

![Selecting the model and effort of an example CLI agent](docs/model-picker-en.png)

## Check an agent and inspect each call

1. Choose **Connections → Test call** or **Test an agent** at the bottom of the workspace. For two or more selected members you can test the whole selection. Each gets a different random code and can incur a charge. Review recipients and confirm. TaskChoir omits your draft, roles and other answers. A matching code shows a round trip to that connection.
2. Open **Call details** on a result or press **Ctrl + L** for the searchable call log. Failed attempts and retries have separate receipts. Temporary calls appear only inside their session. Offline examples and older records without receipts are excluded.
3. Compare the requested model with the returned ID and its source. API responses, client results, usage breakdowns and session settings are distinguished. Only explicit `model_version` or `modelVersion` fields populate the model version. A client version, model alias or fingerprint cannot establish a backend snapshot.
4. **Messages** displays the reconstructed prompt and stored reply when their hashes match. **Timing & usage** shows local milestones and reported counts. **Session check** offers a second check against a matching Codex session file. **Export receipt** previews plain JSON containing metadata and digests. Review hosts and IDs before sharing.

Plain mode allows native Codex and Claude Code history by default. Clear the checkbox before sending to opt out. Encrypted and temporary sessions request nonpersistent mode for both clients. Other tools and providers control their own histories. Local receipts have no vendor signature. Check the timestamp and request ID with the endpoint operator to investigate routing.

## Queue and recovery

The sidebar separates active and waiting sessions. Use the arrows in **View queue** to reorder waiting sessions. The current job continues and each queued session retains the folder, model choices and limits you confirmed.

While a session is running, return to **Workspace**, prepare another project and choose **Add to queue**. Review each submission. Sessions start in order with the confirmed agents, folder and concurrency limit. A session paused for approval releases its place. You can withdraw a queued session before any request starts.

Closing the running window keeps work in the Windows notification area. Click the tray icon or start the app again to return. **Stop and exit** asks before withdrawing pending sessions and stopping local calls. Restarting the app after interruption never submits queued or interrupted calls automatically.

Saved sessions checkpoint on step changes and check for new activity every two seconds. Changes since the last save can be lost after a crash. If the folder disconnects, restore access and choose **Save again**, or use **Save and switch** to save unsaved results to a trusted new folder with their original protection. Neither operation repeats calls.

**TaskChoir v1.0.7** saves a call ID before launching a client for a saved session. If a write fails, further saved calls stop. Check local and provider history before confirming a retry, especially for older records marked **Submission uncertain**. Calls already started can still incur charges.

Long queues show eight waiting sessions per page. **Stop and exit** signals local calls before saving withdrawals in batches. Drafts in separate history folders can be saved concurrently. A stale edit cannot overwrite a newer version.

If a restored backup shows an old title or receipt, open the affected record or use **Verify history index** in Settings. Verification reads the session files and updates only the local index. You can cancel a long scan.

For eligible plain-text Codex sessions with native history enabled, **Check for final reply** compares the local completion event, thread, original prompt and turn. Review the file and full reply before accepting it. The original call receipt stays intact. Subsequent handoffs require approval. A fragment alone cannot be accepted.

## Waiting and retries

Each call has an independent timer. Time in the queue is excluded. Set a default in **Settings**, or change it in the confirmation window. Older settings keep their interval and switch to reminders on upgrade.

| Wait mode | Behavior |
| --- | --- |
| Remind and keep waiting | By default, show a reminder after 10 minutes without progress and keep the same request open. |
| Stop if idle | Client activity, text, HTTP headers and incoming response data refresh the idle interval. |
| Fixed time limit | Stop at the configured total duration even if output continues. |

**Add 15 min** preserves the time remaining or postpones an overdue reminder from now. **No time limit** removes the reminder or deadline for this call. You can still stop it manually. See **Timing & usage** for the most recent signal and any adjustments.

**View partial** shows visible Codex or ACP text when available. An interrupted step can keep its latest fragment, up to the last 60,000 characters, under the session's history policy. Fragments stay out of handoffs, reviews, synthesis, follow-up drafts, reports and JSON receipts. **Find native text** checks an eligible Codex transcript against the thread, prompt digest and original turn ID when available. This lookup leaves history unchanged.

Remote services can still time out or charge for stopped work. Check the request or session ID before retrying. Each retry requires confirmation and defaults to reminders after a timeout. TaskChoir never automatically resends interrupted requests.

## Find a session

Press `Ctrl+H` for History and `Ctrl+F` to focus search. Full text includes labels, briefs, assignments, members, models and replies. **Titles and labels** searches the list titles and your labels only. Combine the date or type filter with state and favorites. Open a row and use **Back to history** or `Alt+Left` to return to the same results and scroll position.

Select the star to save a favorite or the pencil to label a session. Quick find includes favorite sessions and sessions needing action. Labels and favorites are protected for the current Windows account in `TaskChoir.organizer`. They stay in their original folder when switching or copying history. Deleting a session removes its label and favorite. Temporary sessions are excluded. Personal labels stay out of briefs and prompts.

## Personalize the desktop

Open Settings with `Ctrl+,` and use the section buttons. Copy either path or open an existing local folder. A separate draft override is shown alongside the default and can be reset on the spot. Session details identify a client working folder, a project source with isolated copies, a test workspace or an API-only run. Mixed teams disclose the folder for later local steps even when the planner uses an API.

Under **Runs**, choose whether new tasks pause before each handoff and whether new plain-text Codex or Claude Code tasks leave native history unchecked. With **Review each handoff by default**, new coordinator tasks start with planning only. Existing drafts retain their choice. Under **Display**, preview the default reader size or hide recent titles in the sidebar, Quick find and completion notices. History and details still show the content. Press `F1` for shortcuts or `Ctrl+F` to focus a page's search field.

## Check before sending

Use **Check task** in Workspace or Quick find to review recipients, requested models and effort, local folders and history mode. This local check does not contact a client or model. It cannot verify sign-in, available balance or model access. Connection tests are separate and may incur charges.

The coordinator estimate includes one revision by default. Adjust it on the next screen. Planning alone uses one call. Manual-task counts include the synthesizer. Expand **Review prompts by step** to see the text TaskChoir generates. Dependent steps list prerequisites until replies are available. Review the selected material again before a handoff. Clients may add their own instructions or context.

## Resolve incomplete steps

Open **See options** on the session page to check failed, stopped and skipped steps. Review recorded submissions, receipts, partial replies and missing prerequisites. The absence of a submission time does not prove the service received nothing. To retest a mismatch, run a fresh probe for that agent. Previous test results remain available.

By default a retry sends one call and later handoffs wait. If **Choose retry scope** is available, review the recipients and call limit before allowing follow-up work. Only dependent steps that have never been sent are eligible. Completed work, manual stops and other failures stay intact. Long or sensitive replies still pause. Coordinator, project, revision and approval-only runs keep their existing handoff rules.

## Edit during a background run

Return to the workspace to prepare the next brief. Your input selection and undo history survive background transitions, withdrawals and queue reordering. Searches in the roster, connections, history and call log stay in place. Use Ctrl+S before leaving the app to keep a draft.

## Hold upcoming sessions

Open the sidebar queue and choose **Pause queue** while at least one session is waiting. The current session continues, including its timers. New sessions join the end of the paused queue. Reorder or withdraw items, then select **Resume queue** to start confirmed sessions in the current order. Ctrl+K also finds the queue. Withdrawing the last item removes the hold. Quitting cancels the queue. History folder changes and connection edits wait until the queue clears.

## Review file contents

Use **Add files** or drop text, DOCX, XLSX and PPTX files on the brief. Press Ctrl+F, choose **Keep selection** or edit the text, and use **Reset text** to start over. Inserting the reviewed text leaves your files unchanged and sends nothing. Recipients will see names and text retained in the brief when you confirm sending. Check private details yourself. The preview blocks known credential patterns until removed.

Select 1–24 files. Text files can contain up to 240,000 bytes each. UTF-8 and Unicode with a byte order mark are supported. Possible GB18030 text is flagged for review. Office files are limited to 8 MiB each. Encrypted, complex or oversized documents may require a shorter unencrypted copy. The combined preview allows 512,000 characters and the edited brief allows 64,000.

- Word supplies main paragraphs and table text. Formatting, comments and scanned images are outside this preview.
- Excel uses cell addresses and raw values. Dates may appear as numbers. Formulas use cached results which can be stale. Formulas and links are never executed.
- PowerPoint keeps slide order, omits hidden slides and speaker notes and reads common text shapes. It does not reconstruct charts or interpret images.

## Read results and recover failed work

Under **Output format**, choose **Text only** or **Create an image**. Check whether TaskChoir will add a drawing instruction. Remove conflicting wording in the brief before sending. These options add editable text. The agent may still return a different format.

The reader recognizes ordinary Markdown tables with up to 16 columns. The reader repeats the first column across groups. For tables wider than eight columns, Word uses landscape pages and HTML supports horizontal scrolling. Common inline and display calculations show readable symbols for rounding, arithmetic and inequalities. TaskChoir does not run TeX or calculate the answers. Complex formulas or documents over the layout limits may appear as source.

For replies up to 12,000 source characters without SVG, the reader shows two lengths. The plain-text count ignores whitespace and includes punctuation and each table cell once. The source length includes whitespace, line breaks and Markdown. Longer replies and those containing SVG show only the source length.

Choose how you want the answer presented, review the original text, or recover a failed task without changing its history.

1. Choose **Output format** to preview a briefing, comparison table, procedure or ranking chart request. **Apply to task** inserts editable wording in the brief without calling a model. Switching formats replaces the unchanged request.
2. Everyday replies, blind comparisons and desktop answers support headings, quotes, lists, tables, bold and code. Relays open on the final handoff. In the reader, **Original** shows the exact text. Searching uses that text and clearing the search restores the previous view. **Copy reply** retains markup. **Copy plain text** produces tab-separated columns and a placeholder for a supported drawing. Long answers use segments. Complex formatting and markup spanning segments may appear as source.
3. If a step fails, check its receipt and submission status. For ordinary tasks, **Try another model** or **Try another agent** starts a single-agent draft with just the original brief. The prior roles and replies stay in the old session. To continue the original workflow, review the retry scope and handoffs. New calls can cost money.

DeepSeek Harness can list separate IDs for account sign-in and API keys. Choose **Model** beside the member, then **List client models**. If your client offers `deepseek-account`, **Fill account example · Flash / low** fills in `["deepseek-account","deepseek-flash"]` and `low`. Review and select **Use for task**. Listing a model does not confirm access to inference.

- Before a lookup, the Harness picker suggests `off / low / high / max` and **Use default**. A live listing for the selected model can supply different levels. The session must confirm any explicit effort before receiving the brief. If your client omits `medium`, choose a supported level. **Save default** applies it to future tasks.
- Existing drafts and teams can override saved defaults. Use **Change effort** to correct an incompatible choice before planning. After a failed ACP step in a coordinator task, **Edit with current connections** opens a new unsent draft. The previous receipt stays intact. A new run starts from planning and can incur new charges.

## Export documents and offline web pages

Use **Export** on a session to review the whole report, completed replies, selected replies or the final synthesis. Selected replies take precedence. Edits are kept separately for each scope until you close the window. **Export reply** in the reader saves just that reply, without the brief, other agents or receipts.

- Markdown and plain text preserve the edited source as UTF-8.
- When exporting a single reply, Word and offline HTML can embed one supported inline SVG as a static PNG at its original position. Multiple drawings, unsupported markup and verbatim source fences remain text. Save separate PNG and JPEG attachments using the image controls.
- Word and offline HTML support common headings, bold, quotes, bullets, fenced code and simple pipe tables. Use **Layout preview**, then **Edit source** to make changes. Very long previews show a notice. Saving includes the entire source. The full report preserves quoted tasks and replies literally.
- Offline HTML is printable. Input links and HTML remain text. No remote resources are loaded. Review the destination and content carefully. Exports are unencrypted.

## Voice input and interruption

In the workspace choose Voice input or Ctrl+M, then Start dictation. Install the corresponding Windows desktop speech pack for Mandarin or US English and allow microphone access. Each listening period lasts up to two minutes. Press Ctrl+M again, minimize, or close the dialog to stop. Check the transcript, especially the last provisional phrase. Insert into brief replaces any selected text. Cancel leaves the original intact. TaskChoir saves no audio. Inserted text follows the usual draft and session rules.

Use Ctrl+. in the app or Interrupt on the sidebar to request cancellation of the current calls and hold the remaining queue. During dictation a standalone “stop now” also works if recognized. Speech can lag or be misheard. Use the button or shortcut for an urgent stop and verify progress. To let current work finish first, use the takeover control in the session. Resume pending work explicitly in Queue. Submitted calls may keep running or incur charges.

## Desktop assistant

Open the floating window with Ctrl+J. Pick a member and optionally edit its model ID and effort for this conversation. You can type or explicitly start Windows dictation. No mic or capture starts when you open the window.

- Choose Screen or Ctrl+Shift+S, drag within one monitor and release to preview. Esc or right-click cancels. Refresh once or use Live preview locally for up to two minutes. A fixed rectangle can show different content when you switch windows. Move the assistant outside it or refresh manually.
- Review freezes one frame. Inspect pixels or drag to cover private details. After covering information, select a new area to capture again. Check privacy yourself. The longest image edge is capped at 1,600 pixels and PNG size at 4 MB.
- Confirm the recipient, folder, image and full prompt. Only one member receives a request. Vision support depends on the model. Supported image transports include Codex CLI with a temporary PNG deleted when all handles close, ACP with advertised image capability, Chat Completions, Azure v1, Responses and Messages. ACP and APIs use inline PNG data.
- A location marker refers to the reviewed preview. You perform the action. A follow-up can include the previous exchange with the same member and model. Images are excluded until explicitly reattached or captured again. Move text to the workspace to make it part of a normal draft.
- Interrupt or Ctrl+. stops dictation, drops the image, requests cancellation of the side call and active team session, and holds queued work. When the window reports a successful binding, Ctrl+Alt+. also works outside TaskChoir. Esc in the assistant affects the assistant alone. Minimizing discards the image and stops dictation. Closing also clears the exchange and releases the shortcut. Submitted calls may continue. TaskChoir creates no session or call history for the side chat. Providers and local clients may retain data, incur charges or have their own access to local files.

## Voice chat and reading aloud

Ordinary dictation fills the editor for manual review. For short conversations, choose the recognition language, open **Voice chat** and review the member, model, effort, folder, optional first image and 1–3 call limit.

- Permission lasts up to two minutes. Speak your question, pause, then say “please answer” in US English or “请回答” in Mandarin as a separate phrase. Alternatively, click Ask now. This sends the current input, including typed text, immediately. Use the button if the speech engine misses a command. Nearby speech and misrecognition can trigger calls. Charges may apply.
- The optional still goes with the first question only. Follow-ups can include the previous exchange. Uncheck the option to omit it. Automatic narration is optional. The reply also offers Read aloud using a matching Windows voice. Playback covers at most the first 900 characters and skips suspected credentials. Use headphones for privacy.
- During narration, voice commands are limited to interruption. Say “stop” or “停下” by itself. For urgent interruptions, use a button or shortcut. Press Esc twice in TaskChoir to interrupt team and assistant and close the floating window. Ending the chat, minimizing, interruption, expiry or reaching the cap ends permission. External calls already sent may continue.

## Pointing and single-step navigation

Click a still preview to include an optional relative point of interest in the reviewed prompt. A reply can suggest a point as well. Clear the mark to remove it. **Show on screen** compares a fresh local view to the preview and draws a click-through ring for about three seconds. It never moves the cursor. Check the location yourself.

**Navigate** rechecks the selected area on this device and inspects the target with Windows UI Automation. Depending on the application, you can choose focus, paging, expanding or collapsing a list, or selecting a tab. Inspect the target, then confirm one step within 30 seconds. TaskChoir rechecks the pixels, process, control identity, bounds and available actions. A completed step clears the old image. The verification frames and control data stay local.

Move the assistant out of the way if it overlaps the area. Covered images have no live navigation. Password controls, changed images and unsupported controls can prevent a step. TaskChoir does not simulate clicks, text or keystrokes. A receiving application can react to focus and selection changes. Interrupt stops future actions. An already-issued step may have taken effect.

## Ask an agent for an image

Try “Draw a ranking chart of quarterly sales. Central sold 1,180 units, College 943, Riverside 860 and New Town 710.” Look for **Shared brief · Image**. Pick a single agent to draw it, or let the coordinator assign research and draw the final result. If you select a separate summary agent, that agent draws it. A manually reviewed text request in the desktop assistant can also return an image.

- Enlarge and save a PNG from the session. Basic inline SVG replies also support SVG export. Switch between results when multiple agents draw independently. Viewing or saving makes no further calls.
- Some ACP and API clients can also return embedded PNG or JPEG. Each drawing step keeps the first supported image as a PNG, up to 4 MB per image and 6 MB per session. TaskChoir does not follow paths or fetch links in the reply.
- If no supported final image arrives, choose **Edit image request** to review a new draft. Your client still needs working credentials and a model that supports the requested output.
- The session history setting applies to images. Save desktop assistant images before the next reply. Image exports are unencrypted. Check the evidence and any estimates yourself.

### Retry one missing image

Choose **Retry this image** next to a missing result. Check the original recipient, model, folder and previous reply. **Request image** starts a separate, single-call task with the same history mode. Cancelling sends nothing. Your draft and earlier results stay intact.

Only the brief, drawing request and that agent’s own previous reply are included. Use **Edit image request** to supply missing data. Supported replies with embedded PNG or JPEG data in Markdown keep surrounding notes and sources. If the original call failed, check the connection and sign-in first.

### Revise an image

Open a delivered image and choose **Edit image**. Try “Use a dark bar chart, highlight the top store and keep the sales figures.”

1. Enter the changes and choose **Review request**. Check the artist, model, effort, original brief and reference material.
2. The original agent receives the previous SVG and notes. For a PNG or JPEG, review the reference or turn it off for a text-only redraw. Sending a reference requires vision support from the client and model.
3. **Request changes** makes one call. A separate session uses the original storage mode. The original result and unsent draft stay intact. Choose **Compare versions** when the edit included an SVG or reference image.

References use a white background for transparency and are limited to 1,600 pixels on the long edge and 4 MB. Check for private details before sending. The new session keeps its own reference even if you delete the original. Text-only redraws may differ visually. Older records without enough connection details may require a new task.

In the enlarged view, use Ctrl + wheel and drag, or select **Fit to window** or **Actual size**. PNG export keeps the complete drawing. The viewer accepts a limited set of inline SVG styles and RGB or RGBA colors. It rejects stylesheets, scripts and external resources.

## Delegate a goal

With two or more agents in Coordinator mode, type or dictate the goal. **Start session** and **Delegate** open the same review. You can also press `Ctrl+Enter` or `Ctrl+Shift+Enter`. Review the brief, recipients, budget and possible charges. One revision is allowed by default. Use **Adjust scope** to change the coordinator, budget or approval mode. Select **Authorize this run** once to let the coordinator dispatch work, review and synthesize.

The coordinator decides who should do the work and which tasks depend on earlier replies. Sharing candidate model details is optional. The planning call can include their API, CLI or ACP channel, requested model ID and reasoning effort. Client defaults may be unknown. The lead can repeat information in assignments. Roles are a separate choice.

The assistant shortcut transfers only the typed or dictated question. Images stay out of the team brief. Text is appended for editing if another draft already exists. Last-turn context cannot cross working folders, agent identities or model settings.

## Take over and add requirements

Open the assistant with `Ctrl+J` to follow the team. Choose **View** to return to the session. During automatic coordination, choose **Take over** on the assistant or **Take over & edit** in the session. Issued calls can finish. Upcoming steps stay on hold even if you cancel editing.

1. Type or dictate the change. If you start from the assistant, only the current input text carries over.
2. Once issued calls finish, select the unsent steps that need the change. For example, ask only the delivery agent to check the free shipping threshold. The limit is 2,000 characters per assignment, including the note.
3. Choose **Save note**, review the recipients and instructions, then approve the handoff. Saving sends nothing. Later reviewers may receive the new details. Existing replies, receipts and other queued sessions stay unchanged.

Use `Ctrl+.` if you need to request cancellation of active calls as well. A provider may already have accepted a request.

## Long replies and excerpts

Open **Session steps** to jump to a member. In a session with completed replies, press `Ctrl+F` to search across the replies available when the reader opened. Use Enter and Shift+Enter to navigate, or select **This reply**. Matches across segment boundaries remain visible. The synthesis is shown first when available. Blind comparisons keep the reader hidden until identities are revealed.

Adjust text size, use **Draft from selection** to start a new unsent brief or **Copy reply** to copy the entire reply. **Export reply** saves only the edited preview as Markdown, plain text, Word or offline HTML, leaving the history record intact.

When several large tables arrive together, select **View full table** to read the complete reply. Very large tables appear as source text. The preview leaves the full copy, handoff and export intact. Code fences crossing segment boundaries stay literal. If a formatted selection has no exact source match, select it again in Original view.

A literal `<svg>` in a caption stays separate from the drawing. Fully transparent output does not count as a delivered image. Inspect the visible content and figures before using them.

Complete replies can contain up to 180,000 characters. Use the segment picker for long text. Each segment holds up to 12,000 characters. The copy button on a reply copies the entire answer. Incomplete output remains limited to the last 60,000 characters.

Sharing pauses when any earlier reply exceeds 60,000 characters or the formatted prompt exceeds 240,000. Pick the replies and consecutive segments to share. Check the longest prompt and select **Review recipients**. Verify recipients, selected text and potential charges before the final confirmation. The local prompt limit is 1,000,000 characters. Provider and client limits may be lower.

![Selecting the second segment of an example reply and checking the prompt length](docs/excerpts.en.png)

The original selection is the default for a retry. Each receipt uses that attempt's source digests and offsets to reconstruct the prompt. A new draft remains limited to 64,000 characters and can omit the original brief. Creating a draft never sends it. Limits use UTF-16 code units. Older builds may not open new records above 8 MiB. Records over 24 MiB cannot replace the existing file.

## Example input and output

In the English interface, run the built-in **Offline demo** with its original text.

```text
Development task · Fix C# pagination
Task IDs run from 1 to 45 in order. Pages start at 1.
int pageSize = 20;
var rows = tasks.Skip(page - 1).Take(pageSize);
Page 2 repeats records from page 1.
Reproduce the issue, propose a minimal patch and test the boundaries.
```

| Tool | Result |
| --- | --- |
| Reproduction | Pages 1 and 2 return IDs 1–20 and 2–21. They share 19 records. |
| Patch | `tasks.Skip((page - 1) * pageSize).Take(pageSize)` returns IDs 21–40 on page 2. |
| Regression tests | 4/4 checks pass for the first, second and last pages and an empty list. |

Change only `pageSize` to a value between 2 and 22. At 10, the overlap drops to 9 records and the corrected page returns IDs 11–20. Editing other text switches to offline action, risk and number extraction. The app runs only its built-in logic and never executes pasted source code.

<details>
<summary>See the offline results</summary>

![Patch, reproduction and regression tests for the C# pagination example](docs/offline.png)

</details>

## Compare two fixes

After the offline pagination demo, select **Compare fixes**. Review the 12 fixed checks and choose whether to allow one revision for each failing worker. The original and both submissions use the same case inputs. Expand a result to inspect expected and actual IDs.

Two built-in strategies illustrate the difference between returning text and passing a test. A uses the current page size and passes all 12. B deliberately hard-codes the example size and passes 8. If allowed, B receives only the names of failing cases and passes all 12 on the next attempt. Otherwise the failure stays visible.

The desktop checker only handles the built-in edits. The optional [developer check](CONTRIBUTING.md) also compiles those edits independently. These results do not measure real providers. Evidence follows the session's storage mode and is rechecked when reopened. The full export includes verified results. Answer-only exports exclude them.

## Coordinator

Enter a brief and select two to six configured agents. New multi-agent tasks default to **Coordinator**. Choose the planner in the workspace, then use **Start session** to review the scope and revision limit. The planner sees candidate names. Select **Share existing role preferences** to include the listed role text. Each worker sees its assignment and the specified inputs. The coordinator reviews results, may request one correction per selected worker, then synthesizes the replies. With two agents, one is the coordinator and one is the available worker.

Select **Manual roles** for parallel, peer review or relay. Loading a saved manual team retains its workflow. A final synthesizer in a manual workflow only combines completed contributions.

New coordinator tasks default to automatic handoffs. Nothing is sent until you authorize the run. The limit is three coordinator calls plus the candidate count and revision limit. For one coordinator and one worker, that means four calls with up to one additional revision at the default limit. Separately approved retries are extra.

Clear **Run assignments, review and synthesize automatically** and choose **Send plan request** for one planning call followed by a pause before each handoff. This lets you edit assignments before a wave starts. **Take over** holds new work and lets active calls finish. Large inputs, suspected credentials, unusable plans and save failures block subsequent automatic handoffs. Reopening or retrying never restores that approval. Verify the final claims independently.

![Completed coordinator session and revision count](docs/coordinator.en.png)

## Project check

Enter a goal, select agents and choose **Project check**. Pick a project folder, then editable files and read-only references. Agents receive both. Expand the files and check for secrets. Only selected UTF-8 files are included, up to 32 files, 120,000 characters and 512 KiB. Links, outside paths and some special files are rejected.

1. Add up to 24 local tests. Exact text includes case and line endings. A JSON pointer such as `/items/0/amount` distinguishes `120` from `"120"`. Check the baseline first.
2. The default workflow compares independent proposals. Each worker gets the same brief, inputs and fixed per-call budget, with a separate working copy. Literal replacements must match once. A fresh copy is checked against the same rules. Optionally allow one revision per failed proposal. Only that worker's own prior response, error type and number of failed checks are added.
3. **Inspect** shows outcomes, changes and hashes. A pass covers only the listed checks. Review the code separately. Temporary sessions only support preview. Encrypted sessions allow a separate confirmation to apply a passing proposal if the original files still match.
4. **Undo changes** restores the encrypted originals after verifying the current files. Each replacement is separate. If a write fails, TaskChoir attempts rollback. After interruption use **Review recovery**. Keep the encrypted record and regular backups.

![Original checks and passing proposals](docs/project-outcome-en.png)

### Assign files to a team

Choose two to six members and select a **Lead** under **Project workflow**. The lead receives the brief, candidate names and selected files. Every recipient sees the full files including references. Assignments restrict the patch each worker can submit. Native tools retain their own permissions.

1. Review the plan or choose **Edit assignments** before the first worker starts. Assign each editable file to exactly one worker. Unassigned workers receive no request. Saving a plan prepares the handoff for approval.
2. Workers receive their own assignments and get checks scoped to their files. Without a matching assertion only patch format and scope are checked. The lead integrates the latest contributions, including their roles, failure categories and counts. The complete proposal must pass the full test suite including any authorized verifier.
3. Each handoff needs approval by default. Automatic sharing expires after this run. **Take over** holds future steps. Optionally allow one revision per worker and one for the integration, up to thirteen calls plus explicit retries. Potential credentials, oversized material and unusable contributions can pause the workflow.
4. In the integrated proposal, compare the individual changes against the final files. Applying a passing integration requires separate approval. Assigned work stays outside independent ranking and historical team selection.

### Compare results

After a project check, open **Compare results**. Inspect the hashes for the first prompt, files, editable scope, checks and time budget. A single model API protocol with one first submission per member, complete evidence and at least two scorable proposals can be ordered by checks passed, then call time, then comparable cost. Exact ties share a rank. Local clients, mixed protocols, agent APIs, manual retries and missing evidence keep roster order. Backend capabilities and service conditions may differ. Results apply only to this project.

Rejected submissions count as failures without a fabricated file score. Missing replies, interrupted checks and retried first calls appear separately. A verifier contributes one check. Revision results keep their own denominator. Times include temporary copy handling and exclude queue time and local acceptance. Cumulative times add across concurrent calls and include retries.

Use **Trial rates** to supply optional project-specific input and output rates per million tokens. Leave unknown rows blank. An explicit numeric `total_cost_usd` takes precedence. Estimates multiply reported input and output counts by the respective rates and divide the sum by one million. Cache, reasoning, tools and subscription fees have no separate charge in this estimate. Missing or incompatible amounts show “—”. Full reports include amounts. Consult the provider for actual billing.

![Example using three offline API fixtures and synthetic prices](docs/arena-en.png)

The example uses simulated models, rates and usage. Five mock calls total 5,000 input and 2,500 output tokens. The example estimate of CNY 0.1333125 incurred no actual charge.

### Team advice

Start with 2–6 distinct model API members on the same protocol. Choose files, checks and a time limit. Select **Team advice**, set the desired team size and choose **Compare equal teams**. The fixed team uses the first seats on the original roster. A task counts as covered if at least one member passes every check on the first submission.

The comparison uses saved, complete projects matching the folder, inferred topic, language, ordered roster, routes, requested models, application version, file paths, edit permissions, checks, concurrency, time and repair budget. It requires distinct, stable reported models and versions. Duplicate prompts, the current prompt, later project revisions, prior reduced teams and missing or retried evidence are excluded. Rejected edits count as failures, including trials with no usable proposal.

The earlier trials choose a team. The later half validates that choice. Earlier checks must finish before validation starts. Both portions need at least eight distinct tasks. The fixed team wins training ties. **Use selected team** requires more later successes than the fixed team and more than half the later trials. Choosing the team changes only this project. Undo or confirm the recipients before sending. This historical comparison does not guarantee a future outcome. Trying multiple team sizes and picking the best result can bias interpretation.

Member profiles show initial and revised project passes, actual rework, applied changes and undos separately from retries and human ratings. Use `--check-teams` for a synthetic run. Packaging with `-CheckCollaboration` independently replays all 48 fixture edits with `tools/Test-TeamEvidence.ps1`.

### Independent verifier

In **Define checks**, choose a trusted EXE outside the project. Use it on its own or alongside local checks. A standalone EXE runs from a copy. Installed tools run from their original path and must be readable by Windows AppContainer. Enter one literal argument per line. Use only offline, unattended checks.

The same executable hash, arguments and timeout apply to copies of the baseline and every valid proposal. Exit 0 passes, 1 fails and other exit codes signal a tool error. A baseline tool error prevents dispatch. The verifier counts as one check. Its exit code is only as reliable as the selected program.

The verifier can compile and execute proposed code. Each launch uses a fresh Windows AppContainer with no added capabilities, process and memory limits and no unrestricted fallback. This isolation only covers verification. Native agent connections keep their own permissions. **Check details** and **Inspect** show the original and proposed results. Up to 8 KiB of output stays local, with a hash of the full output. Input changes, cancellation and timeouts do not pass. **Recheck** can finish an interrupted local check without contacting an agent.

### Revise a project

Open a saved encrypted project check and choose **Revise project**. Confirm the manifest, then compare the current files against the last applied proposal or the original inputs. Unapplied suggestions remain in the earlier session. Unlisted files stay out.

Select the writable subset and participants. All listed files are still shared. Original references remain read-only and checks on locked files are retained. A previous verifier must remain enabled. Changed checks are disclosed. Each new proposal uses a fresh snapshot. The audit checks the parent records and the bytes of locked files. Keep previous sessions and undo changes in reverse order.

## Manual workflows

| Workflow | What each agent sees | Example with three agents |
| --- | --- | --- |
| Parallel | The shared brief and its own role | Three independent analyses |
| Peer review | Independent first pass, then every first-round answer | Three answers plus three reviews |
| Relay | The brief and all earlier contributions, in order | Define an interface → propose a patch → write tests |

An optional synthesis adds one call. You choose the member, including someone who already worked on the task. Review and synthesis wait for their inputs. If a dependency fails, its downstream steps are skipped. Retry that step to resume eligible work without repeating successful calls. You can also stop one member or the entire run.

**Try a concrete task.** Ask a developer for a minimal fix and a tester for a regression case. Choose **Peer review**, set concurrency to two, and assign the developer to synthesize. That makes five calls. Inspect each one before using the conclusion.

**Suggest roles** uses local rules to match task keywords with the selected members' names and default roles. Preview the proposed assignments, keep manual edits or pick a different task type. No model receives the brief during planning.

**Pause before sharing** lets you inspect prior answers before review, relay or synthesis. Approve one recipient with **Review this step**, or approve the available group with **Review handoff**. Cancelling keeps the step on hold. You can resume a saved handoff from History.

**Export** opens an editable plain-text preview. Choose the full report, completed answers, selected answers or the final synthesis when available. Each scope keeps its own edits until you close the preview. Editing this text leaves the original answers intact.

## Bring your own agents

Open **Connections → Add agent** to search 56 connection options, including regional and protocol variants.

Use **Browse local app** for an installed client. The file name can suggest one of ten known clients. Other EXEs must implement ACP v1 over standard input and output. Run model weights in a local server first. Save as many connections as you need and choose up to six members per task.

| Category | Examples |
| --- | --- |
| Coding clients | Codex, Claude Code, DeepSeek Harness, Gemini CLI, GitHub Copilot CLI, Cursor, OpenCode, Kimi Code, Qwen Code, Kilo Code |
| Model APIs | OpenAI GPT, Anthropic Claude, Gemini, Grok, Perplexity, Mistral, Cohere, DeepSeek, Qwen, Doubao, Kimi, GLM, MiniMax, MiMo |
| Hosting platforms | OpenRouter, SiliconFlow, Azure OpenAI, Amazon Bedrock, Groq, Hugging Face, NVIDIA NIM |
| Local servers | Ollama, LM Studio, llama.cpp, vLLM |
| Custom endpoints | Chat Completions, Responses, Messages and local ACP v1 servers |

![Search the connection catalog by name or category](docs/providers.png)

See the [adapter guide and testing boundaries](docs/connections.md). A configured profile is not proof of successful authentication or remaining quota. Model providers can charge for live requests.

## Blind review and member profiles

Select two to six parallel members with identical assignments, including all blank assignments. Keep individual results. Opt into **Blind review in random order** before sending. The app shuffles once and preserves the order across restarts. When all first attempts have matching receipts, choose a reply, a tie or none. Revealing names closes voting. You can remove a vote later. A reply can identify its author, and timing or external clients may give clues.

Use **Rate reply** to mark adoption, revision or rejection separately. You can change or clear assessments. Votes and assessments follow the session's storage mode. A full report includes them. Selected-answer exports omit them. No feedback action sends a new request.

Open **Call log → Member profiles** for an on-demand scan of saved sessions in this folder. Leaving the page cancels the scan. Temporary, test, demo, active, queued, unsaved and older sessions without receipts are excluded. Keyword-based task types can be wrong. Groups separate steps, connections, requested models, observed models, versions and clients. Missing evidence remains unknown.

- Reply rate counts complete receipts among attempts. This measures delivery. Verify the content separately.
- Retried steps count initial steps that needed another call, grouped under the first attempt. Adoption and revision use rated final replies, excluding unrated work.
- Preference counts decisive votes among the comparisons a member entered. Ties and unsuitable outcomes are separate.

The fixed baseline uses two-way decisions with one matching prompt, one attempt each, the same API protocol, unchanged equal fixed deadlines and reported model versions. Within a task type, ordered pair, versions and budget, only the first occurrence of a prompt counts. Once eight distinct prior decisions are available, compare the earlier majority with always choosing the first member on the same later votes. A tied majority keeps the first member. This describes personal preferences. Server settings, costs and selection effects remain uncontrolled. No model ranking or automatic changes follow.

### History advice

For two parallel API members with the same protocol and assignment, no synthesis and a fixed default deadline, choose **History advice** under Assignments. The comparison separates folders, prompt languages and roles. Advice also checks the requested models, API paths, ordered members, app version and time budget. Earlier receipts without a path digest are ineligible.

The preview excludes the current prompt and uses only earlier votes. A suggestion needs eight prior votes and at least eight later decisions. The prior majority must match more than half the later decisions, outperform the fixed first member and favor the second member overall. If evidence conflicts across versions, keep the pair. These rules cannot guarantee future quality or savings.

**Use one for this draft** changes the draft only. **Restore pair** preserves subsequent edits to the brief and the remaining assignment. Sending requires normal confirmation. Both members return after submission. Loading a team or manually changing membership ends this temporary selection.

## Project correction rules

1. Under a saved reply with a matching receipt, choose **Rules → New rule**. Write a correction such as “Shows the other language → Show the selected language.” Choose **Suggest wording** and edit the requirement. Temporary sessions, probes and offline examples cannot create rules.
2. Choose manual review or a case-sensitive phrase. Preview the scope and any reproduction on the original reply, then save. Rules match the working folder, step and optionally the task type inferred from keywords. Subfolders are separate. Changing models preserves the rule.
3. In the workspace, choose **Project rules** to preview a requirement before copying it into a draft. It becomes ordinary editable text visible to every recipient if you send the brief.
4. On a later answer, choose **Rules → Review rule**. Exact text is a hint. You decide whether the answer passed, repeated the issue or was inapplicable. You can clear the finding.

**Review hints** shows up to six matches for this folder, type and step. The local matcher uses a small bilingual concept list and shared terms. It can miss relevant rules or suggest unrelated ones. Select the requirements to copy. Use **Undo addition** before further edits. Corrections, test phrases and old answers stay out of the brief.

**Settings → Manage rules → Suggestions & checks** lets you disable suggestions or enter trigger phrases and exclusions, up to eight per list. Exclusions take priority. Matching ignores case and considers the first 4,096 characters before an attachment or appended requirement. With text checks enabled, reopening results rechecks saved replies in scope against current settings. Leaving triggers blank includes all eligible replies except exclusions. Blind responses wait for reveal. Temporary sessions, probes and demos are excluded. Select **Inspect checks** to review the flags. Changing triggers preserves human decisions.

For a file project, choose an editable file under **Set checks → Add from rules**. Review the baseline and choose **Use for file**. The condition checks each resulting file, since a patch can still mention obsolete text. The copied condition stays with the project even after deleting the rule. Check export previews for sensitive text.

**Settings → Manage rules → Recurrence** uses later answers in the selected history folder. The rate is confirmed recurrences divided by passes plus confirmed recurrences. The original answer is excluded. Unchecked and inapplicable items appear separately. An empty denominator displays “—”. Pausing stops new reviews while keeping earlier findings and showing unreviewed replies in scope.

Windows protects `%LOCALAPPDATA%\TaskChoir\corrections-v1.dat` for the current user. The rule book stays local when changing history folders or deleting a source session. Deleting a rule leaves existing findings and copied text in place. To remove them, clear findings and check drafts and history before deleting the rule.

## Requirement versions and selective reruns

Open a completed, saved session and choose **Revise brief**. This creates a separate record with the same working folder, workflow, prompt language and storage mode. The source needs verifiable prompts and complete receipts. Temporary sessions, offline examples, probes, pending blind reviews and manually recovered replies cannot serve as baselines.

1. Editing the shared brief affects every step. Editing one role affects that step and the steps that used its answer, including indirect dependencies. Use **Rerun** for additional changes to files or external conditions.
2. Optionally set one case-sensitive text check per step. Both reused and new answers are checked. The phrases are included in the full export and excluded from model requests.
3. Choose **Preview impact** to compare versions and inspect dependency numbers. Excerpts depend only on sources actually shared. Changing any selected source triggers a rerun even when only part of it was shared.
4. Choose **Review recipients** to check the current connections, models, content and cost. Only independent steps can start immediately. Every relay, review or synthesis requires a separate handoff approval. If all steps require inputs, **Save for review** saves the version without making a request.
5. Use **Check version** for source comparison, reused answer hashes, new receipt checks and text results. **Open parent** opens the earlier record. Branches can share the same version number. Check the time and parent ID to distinguish them.

In the offline test three items cost 40 each. Changing delivery from 6 to 0 preserves the subtotal of 120 and changes the total from 126 to 120. Two new calls reproduce the full three-call calculation. This is a simulated example. Regular session revisions check text and receipts. Use Project check to compare files on disk or run a separate verifier. A completed call can still fail a text check.

Reused answers are copied with source references. They create no extra calls or assessments. Deleting a version leaves the other copies intact. If the parent is missing or changed, the app reports that limitation.

## Share a workflow

Search and filter by agent, model or protocol. A star moves a configured agent up the list. Select participants separately. **Models** in the workspace lets you review and apply all model and effort choices together. Use **Model** beside an agent for client model discovery.

Choose **Save team** in coordinator or manual mode. You can save local model choices and roles, update a preset or make a copy. **Teams** and `Ctrl+K` can load a preset while preserving the task, folder and storage mode. Pinned choices replace task overrides. Otherwise, existing overrides for the same agents remain. Replacements for unavailable members use their own defaults. Share role hints and authorize automatic dispatch separately for each run.

Export a `.choir.json` from **Teams**. Manual templates use v1 and coordinator templates use v2. They contain the team name, workflow, role instructions, concurrency and optional coordinator or synthesizer position. Reassign external synthesizers separately. Local IDs, connection data, model overrides, execution grants, session text and paths are excluded. Check role text before sharing.

Import a [bug fix](examples/bug-fix.choir.json), [code review](examples/code-audit.choir.json) or [feature development relay](examples/feature-relay.choir.json). Assign each role to a different configured profile. Importing never sends a prompt.

## Data and limits

- In **Settings → Folders and history → Change working folder**, choose an existing project folder. Apply it to the current draft if desired. The default survives restarts. Use **Folder** in the workspace to override it for a single draft. Local CLI and ACP processes start there, and ACP receives the path as its session `cwd`. Queued jobs and existing sessions retain their original paths. Reconnect an unavailable drive or choose another folder.
- File checks use isolated copies and connection tests use the built-in workspace. Client installations, profiles and native logs stay in their own locations. Keep history outside folders that local agents can read.
- Use **Settings → Folders and history → Change history folder** to choose an existing folder. History lists only the sessions there. Copying current sessions is optional and preserves the originals. Select **Restore default** to return to `%LOCALAPPDATA%\TaskChoir\History`.
- The **History** selector offers plain text (initial default), encryption for the current Windows account, and temporary sessions. Change the default for new tasks in Settings. Existing records keep their protection when copied. Encrypted history may be inaccessible on another PC. Temporary sessions stay in memory until cleared or the app exits. Providers may keep independent records.
- History and call lists show 25 rows per page. The first scan builds a Windows SQLite index under `.taskchoir-cache` in the selected folder. Later scans use file size and modification time. Opening a session or searching its contents reads the source JSON. The index is optional. To rebuild it, close TaskChoir and move the `history-v1-*.sqlite` file aside. Back up the original JSON files before using an older build that may discard new fields on write.
- The index supplies order on demand. If it is unavailable, a fallback stores at most 65,536 IDs and timestamps, a 1.5 MiB payload. Larger folders use repeated, bounded scans and later pages may load slowly. Active, unsaved or open work, query allocations and disk files are outside the ordering cache.
- **Settings → Local diagnostics** shows the latest 12 failure summaries. Three rotating, Windows-protected files of up to 256 KiB each contain timestamps and counts. Temporary sessions skip this log and the index.
- **History → Needs action** groups pending handoffs, assignments, reviews, recovery and interrupted work. **No pass** covers completed checks without a passing solution. **Pass available** includes applied and restored projects. Choose **Applied** or **Restored** to see just those records. The first upgrade refreshes ambiguous cached summaries while preserving the original sessions. Filtering makes no calls.
- Combine these filters with search for briefs, members, assignments, models and answers. Settings and team presets stay on this PC. Saved API keys are encrypted for the current Windows user. Keep secrets out of role text and launch arguments.
- Local rules flag common credential formats. Potential secrets in answers pause automatic forwarding. Review all content yourself as detection can miss values or flag harmless text. Exports are unencrypted in every mode.
- Text attachments are inserted into the brief. Every selected member receives the shared text. Reviews, relays and synthesis also forward earlier answers. Local tools can have their own file, tool and network permissions.
- Only one session runs at a time, with up to six concurrent calls. Each step receives a fresh request. There is no permanent group chat or unattended retry.
- Regular and coordinator sessions return text. Project changes require an explicit confirmation after review. Native tools retain their own permissions.
- Removing local history does not delete provider records. Stopping a request may not stop a remote job or its billing.

## Build on Windows

Use the .NET 10 SDK. The app and its test runner have no external NuGet library dependencies. The tests create isolated local fixtures and never need paid model calls.

```powershell
dotnet run --project TaskChoir.Tests -c Release
dotnet run --project TaskChoir -c Release
```

Run `pwsh -File tools/release.ps1` to build a local Windows x64 bundle in `artifacts`, verify the unpacked executable and write a SHA-256 file. Use `-OutputDirectory` to isolate the output. The project-root executable is preserved by default. Running `TaskChoir.exe --verify` performs a hidden offline check with temporary data. Exit code zero indicates success.

See [contribution notes](CONTRIBUTING.md), [release history](CHANGELOG.md) and [responsible reporting](SECURITY.md). TaskChoir is an independent project built with AI assistance. Provider names identify integrations and do not imply endorsement.

## License

TaskChoir is available under the [MIT License](LICENSE). Windows bundles include separate .NET runtime licenses and third-party notices.
