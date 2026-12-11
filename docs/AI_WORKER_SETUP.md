# Connecting a second AI model (the "night worker" PC)

This guide takes the spare i5 PC from a clean Windows install to a working overnight AI worker
that Welly uses for background jobs. Read it top to bottom once; the actual work is about 30 minutes
plus the model download.

What you end up with:

- A PC on the LAN running **Ollama** with **Qwen2.5 14B** (or 7B on 8 GB) that answers at
  `http://<pc-ip>:11434`.
- It registered in the intranet as a named model (e.g. **"Qwen Night Worker"**) with a working window
  of 00:00–06:00.
- Overnight tasks (flows, "Ask Welly tonight", Welly chat "tonight, …") queued and run on it, with
  results in the **Overnight findings** widget and a notification to whoever asked.

Everything in the intranet is already built and deployed — the only things left are on the PC itself
and three clicks in Admin settings.

---

## 1. Prepare the PC

| Item | Do this |
|---|---|
| RAM | Fit the 16 GB. With 8 GB you must use the 7B model (see step 3). |
| Windows | Windows 10/11 64-bit, all updates installed, then **turn updates' auto-restart off** (Settings → Windows Update → Advanced → Active hours 00:00–08:00 is not enough; also set *Restart this device as soon as possible* off). |
| Power | Settings → System → Power: **Sleep = Never**, **Screen off** is fine. Control Panel → Power Options → *High performance*. If it is a laptop, plug it in and set *lid close = do nothing*. |
| Network | Plug it into the same switch as the server (wired, not Wi-Fi). Give it a **static IP** on the 192.168.10.x range, e.g. `192.168.10.60` (Settings → Network → Ethernet → IP assignment → Manual; gateway/DNS same as the server). Write the IP down — you type it into the intranet later. |
| Name | Rename the PC to something obvious, e.g. `AI-NIGHT-01` (Settings → System → About → Rename). |
| Sign-in | Make it auto sign-in (`netplwiz`, untick *Users must enter a user name and password*) so Ollama's service is up after any reboot. |
| Antivirus | If a third-party AV is installed, add `C:\Users\<you>\AppData\Local\Programs\Ollama` and `C:\Users\<you>\.ollama` as exclusions — the model files are big and scanning them slows every start. |

## 2. Install Ollama

1. Download the Windows installer from <https://ollama.com/download> and run it. It installs per-user and
   starts automatically (tray icon).
2. Ollama only listens on `localhost` by default. Make it listen on the LAN and keep the model loaded:
   - Press **Win + R**, type `sysdm.cpl`, Enter → *Advanced* → **Environment Variables**.
   - Under *User variables* click **New** three times and add:

     | Variable | Value | Why |
     |---|---|---|
     | `OLLAMA_HOST` | `0.0.0.0:11434` | accept connections from the server |
     | `OLLAMA_KEEP_ALIVE` | `-1` | keep the model in RAM (no 30-second cold start per job) |
     | `OLLAMA_NUM_PARALLEL` | `1` | one job at a time — the intranet queue already serialises work |

   - Optional, if you ever get out-of-memory errors: `OLLAMA_MAX_LOADED_MODELS` = `1`.
3. Quit Ollama from the tray icon and start it again (Start menu → Ollama) so the variables take effect.
4. Allow it through the Windows firewall. Open **PowerShell as Administrator** and run:

   ```powershell
   New-NetFirewallRule -DisplayName "Ollama from intranet server" -Direction Inbound -Protocol TCP -LocalPort 11434 -RemoteAddress 192.168.10.151 -Action Allow
   ```

   (`192.168.10.151` is the intranet server. Only it may talk to the model.)

## 3. Pull the model

Open a normal PowerShell window on the PC:

```powershell
# 16 GB RAM — recommended (about 9 GB download)
ollama pull qwen2.5:14b-instruct-q4_K_M

# 8 GB RAM only — use this instead (about 4.7 GB)
ollama pull qwen2.5:7b-instruct-q4_K_M
```

Then a quick sanity check on the PC itself:

```powershell
ollama run qwen2.5:14b-instruct-q4_K_M "Reply with the single word OK"
```

The first answer takes a while (model loading); type `/bye` to exit. `ollama list` shows what is installed.

> Speed to expect on an i5 12th-gen CPU: roughly **4–7 tokens/second** for the 14B model, **10–14** for the
> 7B. A one-page report is 400–700 tokens, so 1–3 minutes per job. That is why it runs at night and why the
> intranet gives it a 10-minute timeout per request.

## 4. Check the server can reach it

On the **intranet server** (192.168.10.151) open PowerShell:

```powershell
curl.exe http://192.168.10.60:11434/v1/models
```

You must get JSON back that lists `qwen2.5:14b-instruct-q4_K_M`. If it hangs or refuses:

- `Test-NetConnection 192.168.10.60 -Port 11434` → *TcpTestSucceeded: False* means firewall or Ollama not
  listening on 0.0.0.0 (re-check step 2.2–2.4; `netstat -an | findstr 11434` on the PC must show `0.0.0.0:11434`).
- Wrong IP → `ipconfig` on the PC.

The backend runs in Docker and reaches LAN addresses directly, so if the host can reach it, the container can.

## 5. Register it in the intranet

1. Sign in as an admin → **Admin settings → Automation → AI models & tasks**.
2. You will already see two built-in rows: *Server model (Gemma)* and *Claude (Anthropic)*. Click **Add a model**:

   | Field | Value |
   |---|---|
   | Name | `Qwen Night Worker` (this is what Welly signs its work with — pick something people recognise) |
   | Provider | Ollama |
   | Server URL | `http://192.168.10.60:11434` → click the 🔍 button; it lists the models on that PC |
   | Model id | pick `qwen2.5:14b-instruct-q4_K_M` from the list |
   | API key | leave blank |
   | Roles | worker (tick *extract* too if you want it to read documents at night) |
   | Working window | `00:00-06:00` — server local time. Leave blank to allow any time. |
   | Timeout | 600 (CPU-only; raise to 900 if long reports time out) |
   | Context tokens | 8192 (16 GB) or 4096 (8 GB) |
   | Max answer tokens | 2048 |
   | Parallel requests | 1 |
   | Notes | where the PC is and who to ask before rebooting it |

3. **Save**. The page runs a full test straight away (connects, generates a short reply, measures tok/s)
   and shows **Online** with the speed. If it says offline, the message tells you why; go back to step 4.
4. **Tasks** tab. Each kind of work has a *Model*, a *Fallback* and an *Overnight* switch:

   | Task | Suggested model | Overnight |
   |---|---|---|
   | Welly chat | Server model (Gemma) or Claude | — (must answer live) |
   | Document extraction | Claude | off |
   | Flow "Welly analyses" step (default) | Server model (Gemma) | off |
   | Ad-hoc jobs (widgets / "tonight, …") | **Qwen Night Worker** | on |
   | Logistics daily ops log | **Qwen Night Worker** | on |
   | Finance pack review | **Qwen Night Worker**, fallback Claude | on |
   | Bank recon notes | **Qwen Night Worker** | on |
   | Knowledge-base refresh | **Qwen Night Worker** | on |
   | Company daily digest | **Qwen Night Worker** | on |

   Every flow that contains a *Welly analyses* step is listed too, so you can pin a single heavy flow to the night box
   while the rest stay on the server model. Changes apply immediately — no restart.

5. **Jobs** tab shows the queue. Nothing will be there yet.

## 6. Try it

- On **Home**, click *Customise* and add the widgets **Ask Welly tonight**, **Overnight findings** and (admins)
  **AI worker status**.
- In *Ask Welly tonight*, type something like
  *"List every delivery this week whose POD is missing or whose delivered quantity differs from the invoice, grouped by driver."*
  Choose **Now** the first time so you don't have to wait for midnight, then **Queue**.
- Watch *AI worker status* (or the Jobs tab) — the job goes queued → running → done. You get a notification; the
  answer is in *Overnight findings* and in the notification link.
- Try the same through Welly chat: *"Welly, tonight go through the open tickets and group them by root cause."*
  Welly replies that it queued the job and when it will run. *"Welly, what did you do overnight?"* lists results.

## 7. Using it from flows

In the Flow designer there is a new step **Queue for AI** (`ai_job`). It takes the same prompt/fields as *Welly analyses*
but doesn't block the run: the job is queued for the assigned model's window, and when it finishes the flow event
**`ai.job.completed`** fires with the result, so a second flow (or the same one, branching on the event) can post it to
a channel, email it, or create tasks. Config keys: `prompt`, `title`, `fields`, `when` (`overnight`/`now`), `priority`,
`modelId`, `taskKey`, `department`, `notifyUserId`, `completionEvent`, `outputKey`.

A good first scheduled flow: trigger *schedule 23:30 daily* → *Queue for AI* with the logistics ops-log prompt →
done. The finding is waiting for the ops team at 07:00.

## 8. Day-to-day

- **Is it alive?** The *AI worker status* widget and the Models page show Online/Offline (probed every 10 minutes)
  and whether the window is open. The *Test* button on a model is a full round trip.
- **It's slow.** Normal on CPU. Keep one job at a time (`OLLAMA_NUM_PARALLEL=1`), keep the window at night,
  don't run anything else on that PC.
- **A job failed.** Jobs tab → the error is on the row → *Run now* retries it. Jobs retry up to 3 times automatically.
  Stuck "running" jobs (PC rebooted mid-job) are recovered by the runner within a few minutes.
- **Windows Update rebooted it.** Ollama starts with sign-in, the model reloads on first request — nothing to do,
  but check Active hours / auto sign-in again.
- **Swapping the model.** Pull the new one on the PC, then edit the model row and pick it from the list. Nothing
  else changes — tasks are assigned to the *name*, not the file.
- **Adding a GPU later.** Install the NVIDIA driver, restart Ollama — it uses the GPU automatically and the same
  registration keeps working, just 10–20× faster. Then shorten the window or clear it.

## 9. Quick reference

| Thing | Where |
|---|---|
| Ollama models on the PC | `C:\Users\<you>\.ollama\models` |
| Ollama log on the PC | `%LOCALAPPDATA%\Ollama\server.log` |
| Intranet admin page | Admin settings → Automation → **AI models & tasks** |
| API | `GET /api/ai/models`, `GET /api/ai/tasks`, `POST /api/ai/jobs`, `GET /api/ai/jobs`, `GET /api/ai/status` |
| Tables | `AiModels`, `AiTaskAssignments`, `AiJobs` |
| Backend code | `Backend/Services/AI/AiModelRouter.cs` (which model for which task), `AiJobService.cs` (queue + night runner) |
| Flow event | `ai.job.completed` (payload: jobId, taskKey, title, summary, resultText, result, department, entityType/Key) |

Still to do on the server side (unrelated reminders from earlier): add `.151` to the PBX permitted-IP list, and rotate
the Claude API key that was pasted in chat.
