# Call Centre Module Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Replace the Management tab with a Call Centre module for the private-sales call centre. It shows, by
company, province and agent:
- sales against target
- clients and leads, follow-ups
- calls, emails, WhatsApp
- the slow-mover catalogue
- attendance and leave
- training and knowledge

**Architecture:**
- **Backend:** new EF entities in one idempotent raw-SQL migration (house style). Pure rules sit in a static
  `CallCentreRules` class, unit-tested in a new xUnit project. Thin controllers live under `api/call-centre/*` and
  `api/whatsapp/*`, with two hosted workers (AI follow-ups, sent-email counts).
- **Reused:** existing tables are joined live, never copied (CallRecords, CallTranscripts, ImportedInvoices,
  stock-on-hand, attendance, LeaveRequests).
- **Frontend:** one standalone Angular shell `/call-centre`, with a filter rail and a tab per area. Each tab is its
  own standalone component.

**Tech Stack:** ASP.NET Core, EF Core, SQL Server, SignalR, MailKit (IMAP), xUnit; Angular standalone, Angular
Material, Chart.js.

**Spec:** `docs/superpowers/specs/2026-12-11-call-centre-design.md`

## Global Constraints

- Route `/call-centre`, permission key `call_centre`, navbar icon `support_agent`, label "Call Centre", in the
  "Oversight" group where Management was.
- Remove the Management **page** only. `ManagementController` and `management.service.ts` stay (Home uses
  `getApprovals()`). `/management` redirects to `/call-centre`.
- Net sales = `SalesAmount - SalesReturns` from `ImportedInvoice`, by `TransactionDate`.
- Government = customer code contains `-DEP-` (case-insensitive) or `CustomerMaster.Type == "Government"`.
  Government sales never credit an agent.
- (company, ERP code) is unique across agent clients.
- Linking a code with private sales in the last 12 months creates a **pending** link that needs supervisor
  approval. Credit starts at the approval date (otherwise at the link date).
- Credit goes to the agent who owned the client on the invoice's `TransactionDate` (`CallCentreClientOwnership`).
- Slow mover: stock on hand > 0 **and** (no government quantity sold in 90 days, or cover > 6 months). Both numbers
  are settings, defaults 90 and 6. Ranked by stock value at cost.
- Agents never receive cost prices. The catalogue shows the median `SalesHistoryRecord.UnitPrice` over 12 months,
  private customers first.
- Agents see only their own clients, calls, emails and assigned WhatsApp chats, plus the Unassigned WhatsApp pool.
  Supervisors (`IsSupervisor`, or role Manager or Director) see all within `CompanyAccess`. Admin and Super Admin
  see everything.
- Migrations: hand-written `[Migration("20261211120000_CallCentre")]` with `IF OBJECT_ID(...) IS NULL` guards, as in
  `Migrations/20261210200000_CallTranscripts.cs`.
- Keep CRLF in files that already use it (check with `file <path>` before editing).
- `dotnet build`, `dotnet test` and `npm run build:prod` must pass. Commit on `feature/call-centre`. No push, no
  deploy.
- WhatsApp: Meta Cloud API. The webhook verifies `X-Hub-Signature-256` with the App Secret. Credentials go through
  the existing `IntegrationCatalog` entry, extended with WabaId, AppSecret and VerifyToken.

## Review Focus

1. **A phone number in a different format** (`082 123 4567`, `+27 82…`, `0027…`, `27821234567`) must match the same
   client. Pinned in Task 1, `NormalisePhone_matches_all_SA_formats`.
2. **An invoice dated before the link, or before approval** must not credit the agent. An invoice dated after a
   reassignment credits the new owner. Pinned in Task 1, `CreditedAgent_*`.
3. **A webhook POST with a wrong or missing signature** must be rejected with 401 and nothing stored. Pinned in
   Task 1, `WhatsAppSignature_rejects_tampered_body`.
4. **An agent requesting another agent's client id** directly must get 404, not the data. Pinned in Task 4 by the
   `ClientAccess.CanSee` unit test.
5. **An item with zero stock, or a government-only item still selling**, must not appear in "push these". Pinned in
   Task 1, `ClassifySlowMover_*`.

---

### Task 1: Pure rules and the test project

**Files:**
- Create: `Backend/Services/CallCentre/CallCentreRules.cs`
- Create: `Backend/Services/WhatsApp/WhatsAppSignature.cs`
- Create: `Tests/CallCentre.Tests/CallCentre.Tests.csproj` (xUnit, net target the same as the Backend, project
  reference to `Backend/ProjectTracker.API.csproj`)
- Create: `Tests/CallCentre.Tests/CallCentreRulesTests.cs`, `WhatsAppSignatureTests.cs`
- Modify: `ProjectTracker.sln` (add the test project)

**Interfaces (Produces):**
- `static bool CallCentreRules.IsGovernment(string? customerCode, string? masterType)`
- `static string? CallCentreRules.NormalisePhone(string? raw)` returns the `27XXXXXXXXX` form, or null for blanks
  and internal extensions (2–5 digits).
- `record OwnershipPeriod(int AgentUserId, DateTime From, DateTime? To)`
- `static int? CallCentreRules.CreditedAgent(IReadOnlyList<OwnershipPeriod> periods, DateTime? creditFrom, DateTime txDate)`
  returns null when creditFrom is null or txDate is before creditFrom.
- `record SlowMover(bool IsSlow, decimal? CoverMonths)`
- `static SlowMover CallCentreRules.ClassifySlowMover(decimal qtyOnHand, decimal qtySoldWindow, decimal govQtySoldWindow, int windowDays, int coverMonthsThreshold)`
  - cover = qtyOnHand / (qtySoldWindow / windowDays × 30.4)
  - When qtySoldWindow is 0, cover is null and counts as infinite.
- `static decimal? CallCentreRules.Median(IEnumerable<decimal> values)`
- `static double CallCentreRules.NameSimilarity(string a, string b)` returns 0..1, comparing normalised tokens after
  dropping `PTY`, `LTD`, `CC`, `THE` and `PHARMACY`.
- `static bool WhatsAppSignature.IsValid(string appSecret, byte[] body, string? header)` checks the header is
  `sha256=<hex HMAC-SHA256>` with a constant-time compare.

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData("082 123 4567")] [InlineData("+27 82 123 4567")] [InlineData("0027821234567")] [InlineData("27821234567")]
public void NormalisePhone_matches_all_SA_formats(string raw) => Assert.Equal("27821234567", CallCentreRules.NormalisePhone(raw));
[Fact] public void NormalisePhone_extension_is_null() => Assert.Null(CallCentreRules.NormalisePhone("706"));
[Fact] public void IsGovernment_by_code() => Assert.True(CallCentreRules.IsGovernment("02-DEP-004", null));
[Fact] public void IsGovernment_by_type() => Assert.True(CallCentreRules.IsGovernment("08-ABC-1", "Government"));
[Fact] public void IsGovernment_private() => Assert.False(CallCentreRules.IsGovernment("08-PHA-12", "Pharmacy"));
// periods: agent 1 from 2026-01-01 to 2026-06-01, agent 2 from 2026-06-01 open
[Fact] public void CreditedAgent_before_creditFrom_is_null() => Assert.Null(CallCentreRules.CreditedAgent(P, new(2026,3,1), new(2026,2,1)));
[Fact] public void CreditedAgent_owner_on_date() => Assert.Equal(1, CallCentreRules.CreditedAgent(P, new(2026,1,1), new(2026,5,31)));
[Fact] public void CreditedAgent_after_reassign_goes_to_new_owner() => Assert.Equal(2, CallCentreRules.CreditedAgent(P, new(2026,1,1), new(2026,6,2)));
[Fact] public void CreditedAgent_no_creditFrom_is_null() => Assert.Null(CallCentreRules.CreditedAgent(P, null, new(2026,6,2)));
[Fact] public void ClassifySlowMover_zero_stock_not_slow() => Assert.False(CallCentreRules.ClassifySlowMover(0, 0, 0, 90, 6).IsSlow);
[Fact] public void ClassifySlowMover_no_gov_sales_is_slow() => Assert.True(CallCentreRules.ClassifySlowMover(100, 50, 0, 90, 6).IsSlow);
[Fact] public void ClassifySlowMover_gov_selling_fast_not_slow() => Assert.False(CallCentreRules.ClassifySlowMover(100, 300, 300, 90, 6).IsSlow);
[Fact] public void ClassifySlowMover_long_cover_is_slow() => Assert.True(CallCentreRules.ClassifySlowMover(1000, 30, 30, 90, 6).IsSlow); // cover ≈ 98 months
[Fact] public void Median_even() => Assert.Equal(15m, CallCentreRules.Median(new[] { 10m, 20m }));
[Fact] public void NameSimilarity_ignores_suffixes() => Assert.True(CallCentreRules.NameSimilarity("Moyo Pharmacy (Pty) Ltd", "MOYO PHARMACY") > 0.9);
[Fact] public void WhatsAppSignature_accepts_valid() { /* HMAC of "{}" with "s3cret" */ }
[Fact] public void WhatsAppSignature_rejects_tampered_body() => Assert.False(WhatsAppSignature.IsValid("s3cret", "{\"a\":1}"u8.ToArray(), Sig("s3cret", "{}")));
[Fact] public void WhatsAppSignature_rejects_missing_header() => Assert.False(WhatsAppSignature.IsValid("s3cret", "{}"u8.ToArray(), null));
```

- [ ] **Step 2:** Run `dotnet test Tests/CallCentre.Tests`. Expected: compile FAIL (types missing).
- [ ] **Step 3:** Implement both static classes as specified.
- [ ] **Step 4:** Run `dotnet test Tests/CallCentre.Tests`. Expected: all PASS.
- [ ] **Step 5:** Commit: "Call Centre: rules and tests".

### Task 2: Entities, DbContext and migration

**Files:**
- Create: `Backend/Models/CallCentre/CallCentreModels.cs`
- Create: `Backend/Models/WhatsApp/WhatsAppModels.cs`
- Modify: `Backend/Data/ApplicationDbContext.cs` (DbSets next to `CallTranscripts`, ~line 317)
- Modify: `Backend/Models/Logistics/ImportedInvoice.cs` (add `[MaxLength(50)] public string? SalesRepCode`)
- Modify: `Backend/Services/SalesReportImportService.cs:1139-1162` (copy `Salesperson?.ToString()` to
  `SalesRepCode` on commit)
- Create: `Backend/Migrations/20261211120000_CallCentre.cs`

**Interfaces (Produces):** entity classes and DbSet names, used by every later task. The fields are as in the spec
§ "New data", plus the following.

| Entity | DbSet |
|---|---|
| `CallCentreAgent` | `CallCentreAgents` |
| `CallCentreClient` | `CallCentreClients` |
| `CallCentreClientCode` | `CallCentreClientCodes` |
| `CallCentreClientOwnership` | `CallCentreClientOwnerships` |
| `CallCentreFollowUp` | `CallCentreFollowUps` |
| `CallCentreActivity` | `CallCentreActivities` |
| `CatalogueItemImage` | `CatalogueItemImages` |
| `CatalogueItemNote` | `CatalogueItemNotes` |
| `TrainingItem` | `TrainingItems` |
| `TrainingCompletion` | `TrainingCompletions` |
| `KbArticle` | `KbArticles` |
| `EmailSentDaily` | `EmailSentDailies` |
| `CallCentreSetting` (Key, Value) | `CallCentreSettings` |
| `WhatsAppConversation` | `WhatsAppConversations` |
| `WhatsAppMessage` | `WhatsAppMessages` |

- `CallCentreAgent.Companies` and `.Provinces`: comma-separated strings.
- `CallCentreClient`:
  - `Status`: string, one of `Lead|Contacted|Interested|Customer|NotInterested|DoNotCall`.
  - Also holds `PhoneKey`, `MobileKey` and `WhatsAppKey`: indexed, the `NormalisePhone` output, set on save.
- `CallCentreClientCode`:
  - Fields: Id, ClientId, Company, ErpCode, `Status` (`Linked|Pending|Rejected`), `CreditFrom` (DateTime?),
    RequestedByUserId, ApprovedByUserId, CreatedAt.
  - Unique filtered index on (Company, ErpCode) `WHERE Status <> 'Rejected'`.
- `CallCentreFollowUp`: has a unique filtered index on `CallRecordId WHERE CallRecordId IS NOT NULL`, so the worker
  never creates a follow-up twice.
- `EmailSentDaily`: unique on (UserId, Day).
- `CatalogueItemImage`: stores `byte[] Data` and `ContentType`, as `CompanyBranding` does.

- [ ] **Step 1:** Add the entities and DbSets. Run `dotnet build Backend`. Expected: success.
- [ ] **Step 2:** Write the migration with guarded `CREATE TABLE` / `CREATE INDEX` and a guarded
  `ALTER TABLE ImportedInvoices ADD SalesRepCode nvarchar(50) NULL`. `Down` drops them.
- [ ] **Step 3:** Run `dotnet build Backend`. Expected: success. Commit: "Call Centre: tables".

### Task 3: Access helper, agents and settings API, module key

**Files:**
- Create: `Backend/Services/CallCentre/CallCentreAccess.cs` (scoped service)
- Create: `Backend/Controllers/CallCentre/CallCentreAgentsController.cs`
- Modify: `Backend/Controllers/UsersController.cs:355` (add `call_centre` to the module list)
- Modify: `Backend/Extensions/ServiceCollectionExtensions.cs` (register the services)
- Test: `Tests/CallCentre.Tests/ClientAccessTests.cs`

**Interfaces (Produces):**
- `record CallCentreViewer(int UserId, bool IsSupervisor, bool IsAdmin, CompanyScope Scope, CallCentreAgent? Agent)`
- `Task<CallCentreViewer> CallCentreAccess.ForAsync(ClaimsPrincipal user)`
- `static bool ClientAccess.CanSee(CallCentreViewer v, int ownerUserId, string company)`: admin → true; supervisor →
  `Scope.Allows(company)`; otherwise owner == v.UserId.
- `Task<IReadOnlyList<int>> CallCentreAccess.VisibleAgentIdsAsync(CallCentreViewer v, int? agentFilter)`
- Endpoints, all `[RequireModule("call_centre")]`:
  - `GET api/call-centre/me` returns `{ userId, name, isSupervisor, isAdmin, companies[], provinces[], target }`
  - `GET/PUT/DELETE api/call-centre/agents[/{userId}]` (supervisor/admin)
  - `GET/PUT api/call-centre/settings` returns `{ slowWindowDays, slowCoverMonths }` (admin)

- [ ] **Step 1:** Write `ClientAccessTests`: an agent can't see another owner's client; a supervisor sees an in-scope
  company and not an out-of-scope one; an admin sees all.
- [ ] **Step 2:** Run it. FAIL. Implement. Run it. PASS.
- [ ] **Step 3:** Run `dotnet build Backend`. Commit: "Call Centre: agents and access".

### Task 4: Clients, ERP links, follow-ups, timeline

**Files:**
- Create: `Backend/Controllers/CallCentre/CallCentreClientsController.cs`
- Create: `Backend/Services/CallCentre/CallCentreSalesService.cs`
- Create: `Backend/Services/CallCentre/FollowUpFromCallsWorker.cs` (hosted, every 10 min)

**Interfaces:**
- Consumes: Task 1 rules, Task 3 `CallCentreAccess`.
- Produces `CallCentreSalesService`:
  - `Task<Dictionary<int, decimal>> NetPrivateSalesByAgentAsync(DateTime from, DateTime to, IReadOnlyList<int>? agentIds)`
  - `Task<Dictionary<int, decimal>> NetSalesByClientAsync(DateTime from, DateTime to, IEnumerable<int> clientIds)`
  - Both join `CallCentreClientCodes` (Status Linked) to `ImportedInvoices` on (SourceCompany via
    `CompanyAccess.Normalize` aliases, CustomerNumber == ErpCode). They skip `IsGovernment` and attribute with
    `CreditedAgent`.
- Endpoints under `api/call-centre/clients`:
  - `GET ?q&status&province&company&agentId` returns the list with `salesThisMonth`
  - `GET {id}`, `POST`, `PUT {id}` (writes a status-change activity), `POST {id}/notes`
  - `POST {id}/reassign {agentUserId}` (supervisor): closes the ownership period and opens a new one
  - `POST import` (multipart xlsx/csv; columns Name, Contact, Phone, Mobile, Email, Province, Town, Company, Type),
    using the existing ClosedXML/CSV helper the Customers import uses
  - `GET {id}/timeline` merges, newest first:
    - activities
    - calls (CallRecords where the outside number's `NormalisePhone` is in the client's keys, with transcript
      summary, mood, followUp, recordingId)
    - invoices (linked codes)
    - WhatsApp messages
  - `GET erp-suggestions`: private customer codes from invoices in 90 days, not linked to anyone, scored against
    the viewer's clients by phone, email or `NameSimilarity` ≥ 0.8
  - `POST {id}/codes {company, erpCode}`: Pending if that code has private sales in the last 12 months, else Linked
    with CreditFrom = now. Returns 409 if already taken.
  - `GET codes/pending`, `POST codes/{codeId}/approve` (CreditFrom = now), `POST codes/{codeId}/reject`
    (supervisor)
- Follow-ups under `api/call-centre/follow-ups`:
  - `GET ?due=today|overdue|all&agentId`, `POST`, `PUT {id}` (done, dueAt, note), `DELETE {id}`
- Every `{id}` endpoint returns 404 when `ClientAccess.CanSee` is false.
- `FollowUpFromCallsWorker`:
  - Looks at transcripts with `FollowUp = true` from the last 3 days whose call belongs to an agent extension
    (`Extension.UserId` is in `CallCentreAgents`).
  - Inserts a follow-up due the next working day at 09:00 SAST, with Source "call", Note = Summary, CallRecordId
    set, ClientId = phone match or null.

- [ ] **Step 1:** Add a test `CreditedAgent`-based attribution case to `CallCentreRulesTests` if any helper is
  extracted (a pure `Attribute(rows, codes, ownerships)` function is preferred, so it can be unit-tested). Then run
  it, see it FAIL, implement, and see it PASS.
- [ ] **Step 2:** Implement the controller, service and worker. Register the worker.
- [ ] **Step 3:** Run `dotnet build Backend && dotnet test Tests/CallCentre.Tests`. Commit: "Call Centre: clients,
  links, follow-ups".

### Task 5: Dashboard API (My day, Team)

**Files:** Create `Backend/Controllers/CallCentre/CallCentreDashboardController.cs`

- `GET api/call-centre/my-day?agentId` returns:
  - `{ target, salesMonth, salesToday, callsToday, missedToday, talkSecondsToday, emailsToday, whatsappUnread, followUpsDue[], overdueCount, hotLeads[], pushItems[5], recentCalls[8] }`
  - Hot leads: Status Interested and LastContactAt older than 7 days.
- `GET api/call-centre/team?company&province&month=yyyy-MM` returns:
  - `{ agents:[{ userId, name, extension, companies, target, sales, calls, talkSeconds, missed, emails, leadsAdded, conversions, clockIn, late, onLeave }], provinceGrid:[{ province, company, privateSales }], split:[{ company, government, private }], unlinkedPrivate }`
  - The province grid and split are whole-company: province from `DeliveryProvince`, falling back to the
    customer-code prefix via `CustomerProvinceMapperService`.
  - Conversions are Lead → Customer status activities this month.
- Agent calls rule: outbound where `CallerNumber` is one of the agent's extensions; inbound where `AnsweredBy` or
  `CalleeNumber` is one of them. Times are SAST (`UtcNow + 2h`), as `PbxController` does.

- [ ] **Step 1:** Implement, and run `dotnet build Backend`.
- [ ] **Step 2:** Commit: "Call Centre: my day and team".

### Task 6: Calls and email

**Files:**
- Create: `Backend/Controllers/CallCentre/CallCentreCommsController.cs`
- Create: `Backend/Services/CallCentre/EmailSentCounterService.cs` (hosted, hourly)

- `GET api/call-centre/calls?agentId&from&to&direction&q` returns rows
  `{ id, start, direction, outsideNumber, clientId, clientName, durationSec, talkSec, status, summary, mood, tags, followUp, hasRecording }`.
  The player reuses `api/pbx/recordings/{id}`. If that is admin-only, add `GET api/call-centre/calls/{id}/recording`,
  which checks `CanSee` and streams through the same code path.
- `GET api/call-centre/emails/daily?agentId&days=30` returns `[{ day, sent }]`.
- `GET api/call-centre/emails/recent?agentId&folder=sent|inbox&take=30` does a live IMAP read through the existing
  inbox helper used by `EmailSearchController`. Each row is matched to a client by email.
- `EmailSentCounterService`: for each agent with an `EmailAccount` (by email), count today's and yesterday's Sent
  folder messages and upsert `EmailSentDaily`. A login failure logs once and skips.

- [ ] **Step 1:** Implement, build, and commit: "Call Centre: calls and email".

### Task 7: Catalogue

**Files:** Create `Backend/Controllers/CallCentre/CallCentreCatalogueController.cs`

- `GET api/call-centre/catalogue?company&q&slowOnly&page`:
  - Items come from the latest stock on hand per company (`BuildingInventory` / `WarehouseInventory`, the same
    source the Stock page uses).
  - Returns `{ itemCode, description, company, qtyAvailable, typicalPrice, isSlow, coverMonths, hasImage, note, stockValueAtCost? }`.
    `stockValueAtCost` is for supervisors and admins only.
  - Ranked by slow first, then stock value.
- `GET catalogue/{itemCode}/image?company&n` is `[AllowAnonymous]`, as the branding logo is. `POST`/`DELETE` for
  images, and `PUT` for the note (supervisor/admin, max 5 MB, jpeg/png/webp).
- Uses `ClassifySlowMover` with the settings from Task 3, and `Median` for typical price.

- [ ] **Step 1:** Implement, build, and commit: "Call Centre: catalogue".

### Task 8: Attendance, leave, training and knowledge

**Files:**
- Create: `Backend/Controllers/CallCentre/CallCentrePeopleController.cs`
- Create: `Backend/Controllers/CallCentre/CallCentreLearningController.cs`

- `GET api/call-centre/attendance?date&month` returns:
  - Per agent: today's in, out, late, and present days in the month, via `User.LinkedEmpId` → `attendance`. Late
    comes from the existing late rule (`AttendanceController` ~line 322; extract it into a shared static helper if
    it's inline).
  - `notLinked` for agents with no EmpId.
- `GET api/call-centre/leave?from&to` returns agents' rows from `LeaveRequests` (raw SQL as `LeaveRequestsController`
  does), status Approved or Pending.
- Training: `GET/POST/PUT/DELETE api/call-centre/training`, file upload (stored under `uploads/call-centre/training`),
  `POST training/{id}/complete`.
- KB: `GET/POST/PUT/DELETE api/call-centre/kb?q&category`. On save, push the article into `KnowledgeBaseService`
  (category "Call Centre"), so the AI assistants can use it.

- [ ] **Step 1:** Implement, build, and commit: "Call Centre: people and learning".

### Task 9: WhatsApp

**Files:**
- Create: `Backend/Services/WhatsApp/WhatsAppClient.cs`
- Create: `Backend/Controllers/WhatsAppController.cs`
- Create: `Backend/Hubs/CallCentreHub.cs`
- Modify: `Backend/Program.cs` (`app.MapHub<CallCentreHub>("/hubs/call-centre")`)
- Modify: `Backend/Services/Integrations/IntegrationCatalog.cs:96` (add WabaId, AppSecret, VerifyToken)

- `GET api/whatsapp/webhook` is `[AllowAnonymous]`. It checks `hub.mode=subscribe` and `hub.verify_token`, and echoes
  `hub.challenge`.
- `POST api/whatsapp/webhook` is `[AllowAnonymous]`:
  - It reads the raw body and returns 401 unless `WhatsAppSignature.IsValid`.
  - It upserts the conversation by customer number (and links a client by `WhatsAppKey`), stores the message or
    status update, and pushes `"wa"` events on `CallCentreHub`.
  - It always returns 200 quickly once the signature is valid.
- Media: `GET api/whatsapp/media/{messageId}` fetches from Graph once, then caches bytes in the message row's media
  column.
- `GET api/whatsapp/conversations?filter=mine|unassigned|all`, `GET {id}/messages`, `POST {id}/claim`,
  `POST {id}/assign {userId}` (supervisor), `POST {id}/link {clientId}`, `POST {id}/send {text}` (400 with
  `"outside24h"` if the last inbound is older than 24h), `POST {id}/template {name, language, params[]}`,
  `GET templates`.
- `GET api/whatsapp/status` returns `{ configured, missing[] , webhookUrlPath:"/api/whatsapp/webhook", verifyToken }`.
  The verify token is generated and stored on first call if empty.
- The Graph API version is a constant `v21.0` in `WhatsAppClient`.

- [ ] **Step 1:** Implement, build, and run `dotnet test`. Commit: "Call Centre: WhatsApp shared inbox".

### Task 10: Frontend shell, nav swap, My day, Team

**Files:**
- Create: `Frontend/src/app/services/call-centre.service.ts` (typed methods for every endpoint above)
- Create: `Frontend/src/app/components/call-centre/call-centre.component.ts` (shell)
- Create: `Frontend/src/app/components/call-centre/my-day.component.ts`
- Create: `Frontend/src/app/components/call-centre/team.component.ts`
- Delete: `Frontend/src/app/components/management/management.component.ts`
- Modify:
  - `core/modules.config.ts` (module entry ~224 and route ~643; `/management` becomes
    `redirectTo: 'call-centre'`)
  - `components/shared/navbar/navbar.component.ts:915`
  - `ui/module-accent.ts:18`
  - `ui/page-header/page-header.component.ts:18,26`
  - `components/flows/cortex-model.ts:123`

**Shell:**
- `app-navbar` plus `app-page-header` (crumbs `['Oversight','Call Centre']`).
- Left rail:
  - company chips with round logos from `core/company-logos.ts`, for the PMT, ACM, PHT, SBT and LIA codes
  - province select (the nine provinces)
  - agent select, hidden for plain agents
- `mat-tab-group` with: My day, Team (supervisor/admin), Clients, Catalogue, Calls & messages, Attendance & leave,
  Training & knowledge, Settings (supervisor/admin).
- The filters are a signal `CallCentreFilters { company?: string; province?: string; agentId?: number }` passed as
  an input to each tab.
- The selected tab is kept in `?tab=` query param.
- Supervisors open on Team.

**My day:** the layout from the spec:
- target progress bar
- tally tiles
- follow-ups list with done ticks
- hot leads
- "push these" cards (picture, code, typical price)
- recent calls with summary
- An agent without a `CallCentreAgent` row sees "Ask the admin to add you as an agent".

**Team:**
- leaderboard table (sortable)
- Chart.js stacked bar of government vs private per company
- province × company grid with heat shading
- unlinked private sales line

- [ ] **Step 1:** Implement. Run `npm run build:prod` in `Frontend`. Expected: success.
- [ ] **Step 2:** Commit: "Call Centre: page, navbar, my day, team".

### Task 11: Clients tab

**Files:** Create `components/call-centre/clients.component.ts` and `client-panel.component.ts`

- Table and kanban toggle; filters from the shell; "New lead"; Import button.
- The side panel shows:
  - contact buttons: call via the existing `SoftphoneService.dial`, `mailto:`, and WhatsApp (opens the
    conversation)
  - status select, notes, follow-ups, ERP codes (add, pending badge)
  - the timeline, with an inline recording player
- "Suggested ERP links" banner; supervisors also get "Pending approvals" and "Reassign".

- [ ] **Step 1:** Implement, run `npm run build:prod`, and commit: "Call Centre: clients".

### Task 12: Catalogue, Calls & messages (incl. WhatsApp), Attendance & leave, Training & knowledge, Settings

**Files:** Create in `components/call-centre/`:
- `catalogue.component.ts`
- `comms.component.ts` (sub-tabs Calls / Email / WhatsApp)
- `whatsapp-inbox.component.ts` (SignalR `/hubs/call-centre`, using the same connection pattern as the existing hubs)
- `attendance.component.ts` (reuses `shared/leave-request-dialog` for "Apply for leave")
- `learning.component.ts`
- `settings.component.ts` (agents table, thresholds, WhatsApp status checklist with the 6 items from the spec and
  the generated verify token)

What each shows:
- **Catalogue:** a card grid with an image, or a placeholder icon when none.
- **WhatsApp:** when it isn't configured, the inbox shows the checklist instead of the chat. The reply box is
  disabled with a "send a template" option when outside the 24h window.

- [ ] **Step 1:** Implement, run `npm run build:prod`, and commit: "Call Centre: catalogue, comms, people,
  learning, settings".

### Task 13: Final verification

- [ ] **Step 1:** Run `dotnet build Backend`, `dotnet test Tests/CallCentre.Tests` and, in Frontend,
  `npm run build:prod`. All must pass.
- [ ] **Step 2:** Check that `Backend/Dockerfile` still builds only the Backend project (the test project lives
  outside `Backend/`).
- [ ] **Step 3:** Whole-branch review (a fresh reviewer). Fix what it finds, re-run Step 1, and commit.
