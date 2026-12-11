# Call Centre module — design

Date: 2026-12-11 · Status: draft for approval

## Why

The intranet's **Management** tab (a whole-business summary page) is not used. It is replaced by a **Call Centre**
module for the group's **private-sales call centre**.

The call centre sells to **private** customers. Agents find their own customers, much of it by cold calling. They
sell the same products as the government side, but the point is to **move slow-moving stock that government is not
ordering**.

When an agent (or their manager, or the admin) opens the module, they should see everything relevant at a glance:
- their numbers
- what to do next
- what to sell

Companies: PMT Promed Technologies, ACM Access Medical, PHT Pharmatech, SBT Sebenzani Trading, LIA Liamed Supplies.

## Goals

- One **Call Centre** page in the navbar where Management was. It is organised by **province, company and agent**,
  with filters for all three on every tab.
- **Live tracker** per agent and for the team:
  - private sales this month against target
  - the company-wide split of government vs private sales, as context
  - leads and follow-ups due
  - calls made and received, missed calls
  - emails sent
  - WhatsApp messages
- **Clients:** each agent's own list of leads and customers, with a status pipeline, contact details, history,
  notes and follow-ups.
- **Catalogue:** item pictures, item codes, descriptions and stock available. It leads with a **"push these"** list
  of slow movers.
- **Agent performance:** a leaderboard, **attendance** (clock-ins) and **leave** (requests and who is off today).
- **Training materials** and a **knowledge base** (scripts, product notes, objection handling, FAQs).
- **How calls are shown:** each call with time, direction, duration, matched client, AI summary, mood, a follow-up
  flag and a recording player.
- **How emails are shown:** per agent, the count sent per day, plus recent sent and received mail matched to
  clients.
- **WhatsApp:** one shared WhatsApp Business number, with a shared inbox inside the module.

## Non-goals (for now)

- **Campaigns.** Parked until the user knows what a campaign should be. Leave room for them: a client list filtered
  by a slow-moving item is the obvious seed.
- **Capturing orders in the intranet.** Orders go into the ERP and come back through the existing invoice uploads
  (user's decision).
- Replacing the existing Customers, Sales, Leave or Phone admin pages. The module reads from them; it does not
  duplicate them.
- Signing up for any Meta or WhatsApp account. The admin supplies the credentials.

## Anti-goals (a failure even if it works)

- A page of links to other modules. Everything that matters shows on the page itself.
- Agents seeing each other's client lists or calls. Agents see their own; supervisors and admins see everyone.
- Government accounts appearing in agents' client lists, or agents getting credit for government sales.
- Numbers that don't match the Sales dashboard for the same company, month and customer.

## Who uses it

| Who | How they are recognised | What they see |
|---|---|---|
| Agent | A user with the `call_centre` module permission and a `CallCentreAgent` row | My day, their own clients, calls, emails and WhatsApp conversations assigned to them, catalogue, training |
| Supervisor | An agent row with `IsSupervisor = true`, or role Manager/Director | Everything, for all agents, plus Team, and assigning clients and WhatsApp chats |
| Admin / Super Admin | Role (they bypass module permissions as today) | As supervisor, plus Settings (agents, targets, WhatsApp connection) |

Company scoping uses the existing `CompanyAccess` helper. An agent is tied to one or more companies.

## Data already there (reused, not copied)

- **Calls:**
  - `CallRecords` is synced from the Grandstream UCM every 5 minutes.
  - `CallTranscript` holds the AI summary, tags, follow-up flag and mood.
  - `Extension` links an extension to a `User`.
  - Recordings are served by `api/pbx/recordings/{id}`.
- **Invoices:** `ImportedInvoice` has CustomerNumber, CustomerName, ProductCode, Quantity, SalesAmount,
  SalesReturns, DeliveryProvince and SourceCompany. `SalesHistoryRecord` has lines with quantity and price.
- **Customers:** `Customer` (logistics, ERP-imported, with Province) and `CustomerMaster` with `CustomerAlias`
  (one customer across companies, with Type and Province). The province mapper uses the customer-code prefix
  (01-KZN … 09-MP).
- **Government vs private:**
  - Not stored anywhere today.
  - Rule: a customer is **government** when its ERP code contains `-DEP-`, or its `CustomerMaster.Type` is
    `Government`.
  - Everything else is private.
  - The rule lives in one backend helper, so it can be tuned later.
- **Stock:** stock-on-hand uploads per company and warehouse (`WarehouseInventory`, `BuildingInventory`) with item
  codes, quantity on hand and unit price. Items have **no pictures** today.
- **Attendance:** clocking-device pushes go into `attendance` (`AttendanceRecord`), linked by
  `User.LinkedEmpId` → `EmpRegistration`.
- **Leave:** the `LeaveRequests` table (raw SQL in `LeaveRequestsController`). The existing leave-request dialog is
  reused for applying.
- **Email:**
  - `EmailAccount` (IMAP credentials, matched to a user by email address).
  - Nothing logs sent mail today.
- **Knowledge base:** `KnowledgeBaseDocument` and chunks feed the AI assistants. There is no page for it.
- **WhatsApp:** only an empty integration entry in `IntegrationCatalog` (Meta Cloud API: PhoneNumberId,
  AccessToken).
- **Branding:** `/api/company-branding/{code}/logo-round` and `core/company-logos.ts`.

## New data

All new tables are added through one EF Core migration.

- **`CallCentreAgent`**
  - UserId, Companies (company codes), Provinces (the agent's patch, optional), MonthlyTarget (Rand)
  - IsSupervisor, IsActive
  - Optional `ErpRepCode`, for the backup rep-number match below
- **`CallCentreClient`**: a lead or customer owned by an agent.
  - Identity: Name, ContactPerson, Phone, Mobile, Email, WhatsApp number, Province, Town
  - Business: Company (the group company selling to them), Type (pharmacy, GP practice, clinic, private
    hospital, other)
  - Ownership: OwnerUserId
  - Status: `Lead → Contacted → Interested → Customer`, or `Not interested`, or `Do not call`
  - Source: cold call, referral, inbound call, WhatsApp, import
  - **ErpCustomerCodes**: a list of codes per company. This links the client to invoices.
  - Notes, CreatedAt, LastContactAt
- **`CallCentreFollowUp`**
  - ClientId (optional), AgentUserId, DueAt, Note, Done/DoneAt
  - Source: manual, or AI from a call (`CallTranscript.FollowUp`)
  - Link to the call record, if there is one
- **`CallCentreActivity`**: a timeline row on a client for things the module records itself (note added, status
  changed, email logged, WhatsApp). Calls and invoices are joined live, not copied.
- **`CatalogueItemImage`**
  - ItemCode, Company (optional; blank means all companies), image bytes or file path, content type
  - UploadedBy, UploadedAt
  - Several images per item, one marked as main
- **`CatalogueItemNote`**: an optional selling blurb per item code (what it is, who buys it).
- **`TrainingItem`**
  - Title, Category (product, process, system, sales skills), Company (optional)
  - Kind: file, link or video
  - File or URL, Description, CreatedBy, CreatedAt
  - Optional "required reading" flag, with **`TrainingCompletion`** (UserId, ItemId, CompletedAt)
- **`KbArticle`**
  - Title, Category (script, objection, product FAQ, process), Company (optional), Body (rich text or markdown),
    Tags, UpdatedBy, UpdatedAt
  - On save, the article is also pushed into the existing AI knowledge base, so the assistants can answer from it.
- **`EmailSentDaily`**: per user per day, the count of sent emails. It is filled by a background job that reads
  each agent's IMAP Sent folder every hour (credentials from `EmailAccount`).
- **WhatsApp**
  - `WhatsAppConversation`: customer number, name, ClientId (optional), AssignedUserId, last message at, unread
    count, status open or closed.
  - `WhatsAppMessage`: conversation, direction, Meta message id, type (text, image, document, template), body,
    media reference, status (sent, delivered, read, failed), timestamps, sent by user.

## Key rules

- **Sales credit:**
  - An invoice counts for an agent when its `CustomerNumber` matches one of the ERP codes on a
    `CallCentreClient` that the agent owns, for the same company.
  - Net sales are SalesAmount − SalesReturns, the same as the Sales dashboard.
  - Government customers never count, even if they are linked by mistake.
  - Backup: `SalesTransactionStaging.Salesperson` is currently dropped on commit. It is now carried onto
    `ImportedInvoice.SalesRepCode` (new nullable column), so later reports can cross-check against
    `CallCentreAgent.ErpRepCode`. It is shown for information only and does not drive credit.
- **Linking a client to an ERP code:**
  - When a new private customer code appears in imported invoices, the module suggests matching agent clients,
    by phone, email or close name.
  - The agent or a supervisor confirms each link with one click. Nothing is linked silently.
- **Matching calls to clients:**
  - The outside number on a call (caller on inbound, callee on outbound), normalised to `27…` form, is matched
    against the client's phone, mobile and WhatsApp numbers.
  - A call belongs to an agent through the agent's extension: caller extension on outbound, answering extension
    on inbound.
  - Unmatched outbound calls appear as "unknown number". The agent can turn one into a lead in one click.
- **AI follow-ups:**
  - When a transcript of an agent's call has `FollowUp = true`, a follow-up is created automatically, due the
    next working day.
  - It is pre-filled with the AI summary and marked "from call", so the agent can edit or dismiss it.
- **Slow movers:**
  - For each item code with stock on hand in the latest stock-on-hand upload per company, compare quantity sold
    in the last 90 days (all customers, from invoices) against quantity on hand.
  - "Push these" is items with stock on hand and **no government sales in 90 days**, or cover of more than
    6 months, ranked by stock value.
  - The 90-day window and the 6-month cover are settings.
- **Targets:** a monthly Rand target per agent, set by a supervisor or admin. Progress is net private sales this
  month to linked clients.
- **Attendance:** today's clock-in and clock-out per agent, late flag, and days present this month, from
  `AttendanceRecord` through `LinkedEmpId`. Agents without a link show "not linked to clock".

## The page

The route is `/call-centre` and the permission key is `call_centre`.

The left rail filters by company (round logos), province and agent. Agents are locked to themselves. Tabs:

1. **My day** (home)
   - Target bar, and today's tally: calls, missed calls, emails, WhatsApp unread.
   - Follow-ups due today and overdue.
   - Hot leads (Interested, no contact for 7 days or more).
   - Top 5 "push these" items for the agent's companies.
   - Recent calls with AI summaries.
   - For supervisors it opens on Team instead.
2. **Team**
   - Leaderboard per agent: sales against target, calls, talk time, missed calls, emails, leads added,
     conversions this month, attendance today, on leave.
   - Province × company grid of private sales this month.
   - Government vs private split per company (context).
3. **Clients**
   - Searchable table: status, province, company, last contact, sales this month.
   - Kanban view by status.
   - Client panel with contact buttons (call through the existing softphone, email, WhatsApp) and one timeline:
     calls with summaries and recordings, invoices, notes, status changes, WhatsApp.
   - Import leads from Excel or CSV.
   - Supervisors can reassign clients.
4. **Catalogue**
   - Grid of item cards: picture, code, description, company logo, quantity available, unit price, "slow mover"
     badge.
   - "Push these" filter, and search by code or name.
   - Supervisors and admins upload pictures and notes.
5. **Calls & messages**, with three sub-views:
   - **Calls:** a list by day with direction, client, duration, status, AI summary, mood, follow-up flag,
     recording.
   - **Email:** sent per day chart, plus the agent's recent sent and received mail matched to clients (live IMAP
     read, as the existing inbox does).
   - **WhatsApp:** the shared inbox.
     - Conversations on the left, the chat on the right.
     - Assign a chat to an agent, link it to a client, reply.
     - Outside Meta's 24-hour window, only approved template messages can be sent.
6. **Attendance & leave**
   - Today's board: in, late, absent, on leave.
   - Month calendar per agent.
   - Upcoming leave.
   - Apply for leave with the existing dialog.
7. **Training & knowledge**
   - Training library by category, with required items and completion ticks.
   - Searchable knowledge-base articles.
   - Supervisors and admins add or edit items.
8. **Settings** (supervisors and admins)
   - Agents: user, companies, provinces, target, supervisor flag, ERP rep code.
   - Slow-mover thresholds.
   - WhatsApp connection status.

## Navbar and the Management module

- The **Management** entry is removed from the navbar, `modules.config.ts`, the Cortex map, module accent and page
  header. **Call Centre** (icon `support_agent`) takes its place.
- `/management` redirects to `/call-centre`.
- The Management page component is deleted.
- `ManagementController` and `management.service.ts` stay, because the Home page uses `getApprovals()`. Only the
  page goes.
- `call_centre` is added to the admin module list in `UsersController`. Users who had `management` are **not**
  migrated automatically; the admin grants `call_centre` to the call-centre staff.

## WhatsApp approach

Use the **WhatsApp Business Platform Cloud API** (Meta, hosted), with a webhook:

- **Inbound:**
  - Meta POSTs to `https://<public-host>/api/whatsapp/webhook`.
  - The GET handshake checks a verify token.
  - Every POST is checked against the `X-Hub-Signature-256` HMAC using the App Secret.
  - Messages and status updates are stored, and pushed live to open browsers via SignalR.
- **Outbound:** `POST graph.facebook.com/v{n}/{PhoneNumberId}/messages` with the access token. Free text inside the
  24-hour customer-service window, approved templates outside it.
- **Media:** images and documents are downloaded through the Graph media endpoint and stored, so links do not
  expire.
- Credentials are stored through the existing Integrations settings entry (extended).

**What the admin must supply** (no account is created by us):

1. A Meta Business account (verified), with a WhatsApp Business account and the shared phone number registered on
   it. The number must not be in use on the normal WhatsApp app.
2. **Phone Number ID** and **WhatsApp Business Account ID**.
3. A **permanent access token** (System User token with `whatsapp_business_messaging` and
   `whatsapp_business_management`).
4. The **App Secret** of the Meta app (for webhook signatures).
5. A **public HTTPS address** that reaches the backend's webhook route. We generate the verify token and show it
   in Settings, for pasting into Meta's webhook setup.
6. Approved **message templates** for messaging customers first, or after 24 hours.

Until the credentials are entered, the WhatsApp tab shows the setup checklist and the rest of the module works.

## Constraints

- Angular + Material standalone components, same look as the other modules (page header, module accent, company
  logos).
- ASP.NET Core + EF Core on SQL Server; one migration for the new tables and the `SalesRepCode` column.
- Keep CRLF line endings in files that use them.
- `dotnet build` and `npm run build:prod` must pass.
- Work is committed on its own branch. Do not deploy or push without asking.

## Approaches considered

1. **One Call Centre page with tabs, on existing data plus a few new tables** — chosen.
   - Everything is at a glance.
   - Calls, invoices, attendance and leave are reused live.
   - New tables only for what is missing.
2. **A hub page linking to the existing Sales, Customers and Leave pages.** Cheapest, but fails the main ask
   (everything relevant at a glance) and can't show agent-level numbers.
3. **A separate call-centre app.** Duplicates data and logins for no gain; everything it needs is already in this
   database.

Sales credit: the user chose **orders go through the ERP** (not captured in the intranet). Credit is therefore by
**agent-owned clients linked to ERP customer codes**, with the ERP rep number kept as a cross-check only.

## Decisions after the builder check

These are design calls, open to the user's correction.

- **Sales source:** `ImportedInvoice` only, by `TransactionDate`, net = SalesAmount − SalesReturns. This is what
  the Sales dashboard's company-performance view uses. `SalesHistoryRecord` is only used for typical selling
  prices.
- **One owner per ERP code:** (company, ERP code) is unique across all agent clients, so no sale is ever credited
  twice.
- **Claiming existing buyers (user's decision):**
  - An agent may link an ERP code that already has private sales in the last 12 months, but only with
    **supervisor approval**. The link stays "pending" until a supervisor approves it.
  - Credit counts only from the approval date.
  - Codes with no earlier sales link immediately, on the agent's own confirmation.
- **Credit follows ownership over time:** a `CallCentreClientOwnership` row (ClientId, AgentUserId, From, To) is
  written on create and on reassign. An invoice counts for whoever owned the client on its `TransactionDate`, and
  only from the date the ERP code was linked. Reassigning never rewrites past months.
- **Team views:**
  - The leaderboard and targets count **agent-linked** sales only.
  - The province × company grid and the government vs private split show **all** private and government sales,
    labelled "whole company", as context.
  - A line shows how much private sales are not linked to any agent.
- **WhatsApp triage:** new inbound chats land in an **Unassigned** pool that every agent can see and claim.
  Supervisors can reassign. Once a chat is assigned, only its owner and supervisors see it.
- **No cost prices for agents:** stock-upload prices are cost (`UnitCostForQOH`), so agents never see them. The
  catalogue shows a **typical selling price** instead: the median `SalesHistoryRecord.UnitPrice` for the item over
  the last 12 months, private customers first. Supervisors also see the stock value at cost.
- **Late:** reuse the existing late logic in `AttendanceController` and `ClockingDeviceController`. No new shift
  setting.
- **Company scoping:** supervisors, managers and directors are limited by `CompanyAccess` like everyone else.
  Admin and Super Admin see all companies.

## Left to the builder

- Component split, chart choices and exact layout within the tabs above.
- Whether images are stored in the database or on disk (follow what `CompanyBranding` does).
- Phone-number normalisation details, and the fuzzy-name match for ERP link suggestions.
- How the hourly email-count job handles accounts that fail to log in (skip and show "not connected").
- Endpoint shapes under `api/call-centre/...` and `api/whatsapp/...`.
- Build order. Suggested: navbar swap and agents → clients and follow-ups → My day and Team → calls → catalogue →
  attendance and leave → training and knowledge → email counts → WhatsApp.
