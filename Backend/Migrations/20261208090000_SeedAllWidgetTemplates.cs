using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTracker.API.Data;

#nullable disable

namespace ProjectTracker.API.Migrations
{
    /// <summary>
    /// Every built-in Home widget gets a template in the Flows library, so designers can see and share them
    /// from Flows → Templates. Idempotent: one template per widget type (skips types that already have one).
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261208090000_SeedAllWidgetTemplates")]
    public partial class SeedAllWidgetTemplates : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF OBJECT_ID('FlowWidgets','U') IS NOT NULL
BEGIN
    DECLARE @t TABLE ([Name] nvarchar(120), [Description] nvarchar(400), [Icon] nvarchar(60), [Type] nvarchar(40), [Size] nvarchar(4), [Category] nvarchar(40));
    INSERT INTO @t VALUES
    -- Work
    (N'Waiting for you', N'Documents to sign, approvals, leave requests and task requests.', N'pending_actions', N'waiting', N'lg', N'General'),
    (N'Your tasks', N'Open to-do items with one-click done.', N'task_alt', N'tasks', N'lg', N'General'),
    (N'Today', N'Meetings and birthdays today.', N'event', N'today', N'md', N'General'),
    (N'Announcements', N'The latest company announcements.', N'campaign', N'announcements', N'md', N'General'),
    (N'Deliveries today', N'Today''s loads: delivered, on the road, not left yet.', N'local_shipping', N'deliveries', N'md', N'Logistics'),
    (N'Around the company', N'Upcoming birthdays and new starters.', N'cake', N'around', N'md', N'HR'),
    -- Questions
    (N'Which invoices are not on a trip sheet?', N'Pending invoices with no load yet, by company, oldest first.', N'receipt_long', N'act-invoices-unplanned', N'md', N'Sales'),
    (N'Which loads need a POD?', N'Delivered loads with no proof of delivery: what can''t be billed and how long it has waited.', N'assignment_late', N'act-pod-missing', N'md', N'Logistics'),
    (N'Which vehicles need attention?', N'Maintenance past its date and tracked vehicles that have gone quiet for a day.', N'car_repair', N'act-fleet', N'md', N'Logistics'),
    (N'What stock is between warehouses?', N'Internal transfers waiting to leave or on the road, oldest first.', N'swap_horiz', N'act-transfers', N'md', N'Operations'),
    (N'Which debtors are 60+ days late?', N'Customers with invoices over 60 days, split by whether we have the POD to chase with.', N'running_with_errors', N'act-debtors-risk', N'md', N'Finance'),
    (N'Which remittances need allocating?', N'Remittance advices not yet allocated, including short-payments.', N'price_check', N'act-remittances', N'md', N'Finance'),
    (N'Which tenders close soon?', N'Open tenders closing in the next 14 days with a countdown. Yours first.', N'gavel', N'act-tenders-closing', N'md', N'Compliance'),
    (N'Which compliance documents expire soon?', N'CSD, tax clearance, B-BBEE and other documents expiring in 60 days (or already expired).', N'verified_user', N'act-compliance', N'md', N'Compliance'),
    (N'Whose contracts end soon?', N'Employee contracts ending in the next 60 days, and any that ended but are still active.', N'event_busy', N'act-contracts', N'md', N'HR'),
    (N'Which disciplinary cases are open?', N'Active warnings and suspensions, next review date first.', N'policy', N'act-cases', N'md', N'HR'),
    (N'Which tickets are open?', N'Open support tickets by priority and age. Yours first.', N'support_agent', N'act-tickets', N'md', N'IT'),
    (N'Where did Welly need help?', N'Recorded-task runs in the last two weeks where Welly stopped or a person had to finish steps.', N'smart_toy', N'act-welly-help', N'md', N'IT'),
    -- Business
    (N'Payment tracker', N'Creditors pipeline as a stepper: received → auto-matched → approval queue → payment schedule → paid.', N'account_balance_wallet', N'payment-tracker', N'lg', N'Finance'),
    (N'Currency', N'What the rand is doing against the dollar, euro and pound today vs yesterday.', N'currency_exchange', N'currency', N'sm', N'Finance'),
    (N'Sales graph', N'Daily sales for every company on one line graph (last 7 days).', N'show_chart', N'sales-graph', N'lg', N'Sales'),
    (N'Sales vs stock', N'30-day sales against stock on hand, with stock cover in days.', N'inventory_2', N'sales-vs-stock', N'lg', N'Sales'),
    (N'Early birds', N'The first people to clock in at the main office today.', N'wb_twilight', N'early-birds', N'sm', N'HR'),
    (N'Late birds', N'The last people to clock in at the main office today.', N'schedule', N'late-birds', N'sm', N'HR'),
    -- Personal
    (N'Sticky note', N'A note only the person can see.', N'sticky_note_2', N'note', N'sm', N'Personal');

    INSERT INTO [FlowWidgets] ([Name],[Description],[Icon],[Type],[Size],[ConfigJson],[Category],[IsTemplate],[IsPublished])
    SELECT s.[Name], s.[Description], s.[Icon], s.[Type], s.[Size], N'{}', s.[Category], 1, 1
    FROM @t s
    WHERE NOT EXISTS (SELECT 1 FROM [FlowWidgets] w WHERE w.[IsTemplate] = 1 AND w.[Type] = s.[Type]);
END");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Seed data only; leave rows in place.
        }
    }
}
