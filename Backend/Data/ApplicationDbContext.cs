using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Models;

namespace ProjectTracker.API.Data
{
    public class ApplicationDbContext : DbContext
    {
        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
            : base(options)
        {
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            optionsBuilder.ConfigureWarnings(warnings =>
                warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
        }

        public DbSet<User> Users { get; set; }
        public DbSet<RefreshToken> RefreshTokens { get; set; }
        public DbSet<Department> Departments { get; set; }
        public DbSet<Board> Boards { get; set; }
        public DbSet<BoardChecklistItem> BoardChecklistItems { get; set; }
        public DbSet<BoardMember> BoardMembers { get; set; }
        public DbSet<List> Lists { get; set; }
        public DbSet<Card> Cards { get; set; }
        public DbSet<CardComment> CardComments { get; set; }
        public DbSet<CardAttachment> CardAttachments { get; set; }
        public DbSet<AuditLog> AuditLogs { get; set; }
        public DbSet<DocumentShare> DocumentShares { get; set; }

        // Dashboard slideshow images (admin-uploaded)
        public DbSet<DashboardImage> DashboardImages { get; set; }

        // Attendance System Tables
        public DbSet<Employee> Employees { get; set; }
        public DbSet<Attendance> Attendances { get; set; }
        public DbSet<AttendanceAdmin> AttendanceAdmins { get; set; }

        // Biometric System Tables (Actual Database Schema)
        public DbSet<Admin> Admins { get; set; }
        public DbSet<EmpRegistration> EmpRegistrations { get; set; }
        public DbSet<AssetRegisterLocation> AssetRegisterLocations { get; set; }
        public DbSet<AssetRegisterItem> AssetRegisterItems { get; set; }
        public DbSet<AttendanceRecord> AttendanceRecords { get; set; }

        // HR — unified employee registry (all sites) + document/contract store
        public DbSet<ProjectTracker.API.Models.Hr.HrEmployee> HrEmployees { get; set; }
        public DbSet<ProjectTracker.API.Models.Hr.HrEmployeeDocument> HrEmployeeDocuments { get; set; }
        public DbSet<ProjectTracker.API.Models.Hr.HrRegisterEntry> HrRegisterEntries { get; set; }
        public DbSet<ProjectTracker.API.Models.Hr.HrDisciplinaryCase> HrDisciplinaryCases { get; set; }

        // Support Ticket System
        public DbSet<SupportTicket> SupportTickets { get; set; }
        public DbSet<TicketComment> TicketComments { get; set; }

        // Messaging System
        public DbSet<Conversation> Conversations { get; set; }
        public DbSet<ConversationParticipant> ConversationParticipants { get; set; }
        public DbSet<Message> Messages { get; set; }
        public DbSet<MessageAttachment> MessageAttachments { get; set; }
        public DbSet<MessageReadReceipt> MessageReadReceipts { get; set; }

        // Knowledge Base System
        public DbSet<KnowledgeBaseDocument> KnowledgeBaseDocuments { get; set; }
        public DbSet<KnowledgeBaseChunk> KnowledgeBaseChunks { get; set; }
        public DbSet<KnowledgeBaseIngestionLog> KnowledgeBaseIngestionLogs { get; set; }

        // Welly Memory (central task cache / long-term memory)
        public DbSet<WellyMemory> WellyMemories { get; set; }

        // Operating Companies
        public DbSet<OperatingCompany> OperatingCompanies { get; set; }
        public DbSet<StaffOperatingCompany> StaffOperatingCompanies { get; set; }

        // ToDo Task System
        public DbSet<TodoTask> TodoTasks { get; set; }
        public DbSet<TodoNotification> TodoNotifications { get; set; }

        // Meeting System
        public DbSet<Meeting> Meetings { get; set; }
        public DbSet<MeetingAttendee> MeetingAttendees { get; set; }
        public DbSet<MeetingNotification> MeetingNotifications { get; set; }

        // Announcement System
        public DbSet<Announcement> Announcements { get; set; }
        public DbSet<AnnouncementRead> AnnouncementReads { get; set; }

        // Phone Extension System
        public DbSet<Extension> Extensions { get; set; }

        // PBX Call Records
        public DbSet<CallRecord> CallRecords { get; set; }

        // Logistics System
        public DbSet<Models.Logistics.Driver> Drivers { get; set; }
        public DbSet<Models.Logistics.Vehicle> Vehicles { get; set; }
        public DbSet<Models.Logistics.VehicleType> VehicleTypes { get; set; }
        public DbSet<Models.Logistics.Customer> LogisticsCustomers { get; set; }
        public DbSet<Models.Logistics.Warehouse> Warehouses { get; set; }
        public DbSet<Models.Logistics.Commodity> Commodities { get; set; }
        public DbSet<Models.Logistics.Load> Loads { get; set; }
        public DbSet<Models.Logistics.LoadItem> LoadItems { get; set; }
        public DbSet<Models.Logistics.LoadStop> LoadStops { get; set; }
        public DbSet<Models.Logistics.StopCommodity> StopCommodities { get; set; }
        public DbSet<Models.Logistics.SalesTripSheet> SalesTripSheets { get; set; }
        public DbSet<Models.Logistics.SalesTripSheetLine> SalesTripSheetLines { get; set; }
        public DbSet<Models.Logistics.WarehouseInventory> WarehouseInventory { get; set; }
        public DbSet<Models.Logistics.StockTransfer> StockTransfers { get; set; }
        public DbSet<Models.Logistics.Backorder> Backorders { get; set; }
        public DbSet<Models.Logistics.ImportedBackorder> ImportedBackorders { get; set; }
        public DbSet<Models.Logistics.ProofOfDelivery> ProofOfDeliveries { get; set; }
        public DbSet<Models.Logistics.ScrapRecord> ScrapRecords { get; set; }
        public DbSet<Models.Logistics.StockIssue> StockIssues { get; set; }
        public DbSet<Models.Logistics.WarehouseStockMovement> WarehouseStockMovements { get; set; }
        public DbSet<Models.Logistics.UndeliveredReturn> UndeliveredReturns { get; set; }
        public DbSet<Models.Logistics.UndeliveredReturnLine> UndeliveredReturnLines { get; set; }
        public DbSet<Models.Logistics.Invoice> Invoices { get; set; }
        public DbSet<Models.Logistics.InvoiceLineItem> InvoiceLineItems { get; set; }
        public DbSet<Models.Logistics.VehicleMaintenance> VehicleMaintenance { get; set; }
        public DbSet<Models.Logistics.MaintenanceAttachment> MaintenanceAttachments { get; set; }
        public DbSet<Models.Logistics.LoadAttachment> LoadAttachments { get; set; }
        public DbSet<Models.Logistics.CustomerContract> CustomerContracts { get; set; }
        public DbSet<Models.Logistics.CustomerDeliveryAddress> CustomerDeliveryAddresses { get; set; }
        public DbSet<Models.SystemSetting> SystemSettings { get; set; }
        public DbSet<Models.Logistics.ImportedInvoice> ImportedInvoices { get; set; }
        public DbSet<Models.Logistics.ImportBatch> ImportBatches { get; set; }
        public DbSet<Models.Logistics.SalesHistoryRecord> SalesHistoryRecords { get; set; }
        public DbSet<Models.Logistics.SalesHistoryLineItem> SalesHistoryLineItems { get; set; }
        public DbSet<Models.Logistics.SleepOut> SleepOuts { get; set; }
        public DbSet<Models.Logistics.PumaGarageOrder> PumaGarageOrders { get; set; }
        public DbSet<Models.Logistics.Requisition> Requisitions { get; set; }
        public DbSet<Models.Logistics.PartDeliveryHistory> PartDeliveryHistories { get; set; }
        public DbSet<Models.Logistics.FuelTransaction> FuelTransactions { get; set; }
        public DbSet<Models.Logistics.VehicleMovementHistory> VehicleMovementHistory { get; set; }
        public DbSet<Models.Logistics.VehiclePositionLog> VehiclePositionLogs { get; set; }
        public DbSet<Models.Logistics.OrderCancellation> OrderCancellations { get; set; }
        public DbSet<Models.Logistics.PodDocument> PodDocuments { get; set; }
        public DbSet<Models.Logistics.PodDocumentInvoiceLink> PodDocumentInvoiceLinks { get; set; }
        public DbSet<Models.Logistics.Geofence> Geofences { get; set; }
        public DbSet<Models.Logistics.LogisticsIncident> LogisticsIncidents { get; set; }

        // Paperless document workflow (shared, server-side store)
        public DbSet<Models.Paperless.PaperlessDocument> PaperlessDocuments { get; set; }
        public DbSet<Models.Paperless.PaperlessNotification> PaperlessNotifications { get; set; }
        // Barcode / QR asset & consignment tracking
        public DbSet<Models.Logistics.AssetTag> AssetTags { get; set; }
        public DbSet<Models.Logistics.ScanEvent> ScanEvents { get; set; }

        // Sales Import System
        public DbSet<SalesImportBatch> SalesImportBatches { get; set; }
        public DbSet<SalesTransactionStaging> SalesTransactionStagings { get; set; }
        public DbSet<SalesImportIssue> SalesImportIssues { get; set; }

        // Government Contracts
        public DbSet<GovernmentContract> GovernmentContracts { get; set; }

        // TFN (TruckFuelNet) Integration
        public DbSet<Models.Logistics.TFN.TfnDepot> TfnDepots { get; set; }
        public DbSet<Models.Logistics.TFN.TfnOrder> TfnOrders { get; set; }
        public DbSet<Models.Logistics.TFN.TfnTransaction> TfnTransactions { get; set; }
        public DbSet<Models.Logistics.TFN.TfnAccountBalance> TfnAccountBalances { get; set; }

        // Warehouse Buildings (physical buildings within each warehouse/province)
        public DbSet<Models.Logistics.WarehouseBuilding> WarehouseBuildings { get; set; }

        // Live Inventory Management
        public DbSet<Models.Logistics.BuildingInventory> BuildingInventory { get; set; }
        public DbSet<Models.Logistics.StockMovement> StockMovements { get; set; }

        // Collaborative Documents System
        public DbSet<CollaborativeDocument> CollaborativeDocuments { get; set; }
        public DbSet<DocumentSnapshot> DocumentSnapshots { get; set; }
        public DbSet<DocumentCollaborator> DocumentCollaborators { get; set; }

        // Report Cache System
        public DbSet<ReportCache> ReportCaches { get; set; }

        // Tenders Management System
        public DbSet<Models.Tenders.Tender> Tenders { get; set; }
        public DbSet<Models.Tenders.TenderDocument> TenderDocuments { get; set; }
        public DbSet<Models.Tenders.TenderTeamMember> TenderTeamMembers { get; set; }
        public DbSet<Models.Tenders.TenderActivity> TenderActivities { get; set; }
        public DbSet<Models.Tenders.TenderBOQItem> TenderBOQItems { get; set; }
        public DbSet<Models.Tenders.ComplianceDocument> ComplianceDocuments { get; set; }
        public DbSet<Models.Tenders.ComplianceAlert> ComplianceAlerts { get; set; }
        public DbSet<Models.Tenders.TenderKnowledgeBase> TenderKnowledgeBase { get; set; }
        public DbSet<Models.Tenders.TenderReminder> TenderReminders { get; set; }
        public DbSet<Models.Tenders.ArtworkFile> ArtworkFiles { get; set; }
        public DbSet<Models.Tenders.ArtworkAnnotation> ArtworkAnnotations { get; set; }

        // Company Projects — Condom Production
        public DbSet<Models.Projects.CondomProductionSchedule> CondomProductionSchedules { get; set; }
        public DbSet<Models.Projects.CondomDeliveryRequest> CondomDeliveryRequests { get; set; }

        // Company Projects — Sanitary Pads
        public DbSet<Models.Projects.PadsStockReceived> PadsStockReceived { get; set; }
        public DbSet<Models.Projects.PadsStockDelivered> PadsStockDelivered { get; set; }
        public DbSet<Models.Projects.PadsWarehouseStock> PadsWarehouseStock { get; set; }
        public DbSet<Models.Projects.PadsCreditNote> PadsCreditNotes { get; set; }
        public DbSet<Models.Projects.PadsInvoiceProcessed> PadsInvoicesProcessed { get; set; }

        // Company Projects — Car Track (HBA1C Sales Rep Tracking)
        public DbSet<Models.Projects.CarTrackEntry> CarTrackEntries { get; set; }

        // Company Projects — Credit Note Attachments (HBA1C)
        public DbSet<Models.Projects.CreditNoteAttachment> CreditNoteAttachments { get; set; }

        // Company Projects — Training Attachments (HBA1C)
        public DbSet<Models.Projects.TrainingAttachment> TrainingAttachments { get; set; }

        // Email Accounts Management
        public DbSet<EmailAccount> EmailAccounts { get; set; }

        // Books - Paid Invoice Management
        public DbSet<BookInvoice> BookInvoices { get; set; }
        public DbSet<BookDepartmentAccess> BookDepartmentAccess { get; set; }

        // Books - Expense Tracker
        public DbSet<ExpenseCategory> ExpenseCategories { get; set; }
        public DbSet<ExpenseTrackerItem> ExpenseTrackerItems { get; set; }

        // Finance Module
        public DbSet<Models.Finance.FinanceCategory> FinanceCategories { get; set; }
        public DbSet<Models.Finance.Budget> Budgets { get; set; }
        public DbSet<Models.Finance.BudgetLineItem> BudgetLineItems { get; set; }
        public DbSet<Models.Finance.Expense> Expenses { get; set; }
        public DbSet<Models.Finance.PurchaseOrder> PurchaseOrders { get; set; }
        public DbSet<Models.Finance.PurchaseOrderItem> PurchaseOrderItems { get; set; }
        public DbSet<Models.Finance.Payment> Payments { get; set; }
        public DbSet<Models.Finance.RecurringPayment> RecurringPayments { get; set; }
        public DbSet<Models.Finance.DebtorPayment> DebtorPayments { get; set; }

        // Requisition Invoice Workflow + generic electronic signatures
        public DbSet<Models.Requisitions.RequisitionInvoice> RequisitionInvoices { get; set; }
        public DbSet<Models.Requisitions.RequisitionApprovalStep> RequisitionApprovalSteps { get; set; }
        public DbSet<Models.Signatures.ElectronicSignature> ElectronicSignatures { get; set; }

        // Logistics - client bookings & tracked shipment lifecycle
        public DbSet<Models.Logistics.Shipments.ShipmentAddress> ShipmentAddresses { get; set; }
        public DbSet<Models.Logistics.Shipments.ClientBooking> ClientBookings { get; set; }
        public DbSet<Models.Logistics.Shipments.Shipment> Shipments { get; set; }
        public DbSet<Models.Logistics.Shipments.ShipmentItem> ShipmentItems { get; set; }
        public DbSet<Models.Logistics.Shipments.ShipmentWaybill> ShipmentWaybills { get; set; }
        public DbSet<Models.Logistics.Shipments.ShipmentEvent> ShipmentEvents { get; set; }
        public DbSet<Models.Logistics.Shipments.ShipmentPod> ShipmentPods { get; set; }
        public DbSet<Models.Logistics.Shipments.ShipmentException> ShipmentExceptions { get; set; }
        public DbSet<Models.Logistics.Shipments.ShipmentDriverScan> ShipmentDriverScans { get; set; }
        public DbSet<Models.Logistics.Shipments.ShipmentNotificationLog> ShipmentNotificationLogs { get; set; }
        public DbSet<Models.Logistics.Shipments.NumberSequence> NumberSequences { get; set; }

        // Logistics - Rocket Freight client portal (sign-ins scoped to one customer)
        public DbSet<Models.Logistics.Shipments.PortalUser> PortalUsers { get; set; }
        public DbSet<Models.Logistics.Shipments.PortalNotificationPref> PortalNotificationPrefs { get; set; }
        public DbSet<Models.Logistics.Shipments.PortalSupportMessage> PortalSupportMessages { get; set; }
        public DbSet<Models.Logistics.Shipments.PortalQuote> PortalQuotes { get; set; }
        public DbSet<Models.Finance.ArAgingSnapshot> ArAgingSnapshots { get; set; }
        public DbSet<Models.Finance.ArAgingItem> ArAgingItems { get; set; }
        public DbSet<Models.Finance.RemittanceEmail> RemittanceEmails { get; set; }
        public DbSet<Models.Finance.RemittanceAttachment> RemittanceAttachments { get; set; }
        public DbSet<Models.Finance.RemittanceScan> RemittanceScans { get; set; }
        public DbSet<Models.Finance.CreditNoteDocument> CreditNoteDocuments { get; set; }
    public DbSet<Models.Finance.InvoicePack> InvoicePacks { get; set; }
    public DbSet<Models.Finance.InvoicePackFile> InvoicePackFiles { get; set; }
        public DbSet<Models.Finance.StockReturn> StockReturns { get; set; }
        public DbSet<Models.Finance.StockReturnLine> StockReturnLines { get; set; }
        public DbSet<Models.Finance.CustomerMaster> CustomerMasters { get; set; }
        public DbSet<Models.Finance.CustomerAlias> CustomerAliases { get; set; }

        // Flows (automated business processes)
        public DbSet<Models.Flows.FlowDefinition> FlowDefinitions { get; set; }
        public DbSet<Models.Flows.FlowRun> FlowRuns { get; set; }
        public DbSet<Models.Flows.FlowTask> FlowTasks { get; set; }
        public DbSet<Models.Flows.FlowAuditEvent> FlowAuditEvents { get; set; }
        public DbSet<Models.Welly.WellyFeedback> WellyFeedback { get; set; }
        public DbSet<Models.Welly.RecordedTask> RecordedTasks { get; set; }
        public DbSet<Models.Welly.RecordedTaskRun> RecordedTaskRuns { get; set; }
        public DbSet<Models.Flows.FlowWidget> FlowWidgets { get; set; }

        // Cortex: the company knowledge graph (nodes, edges, change history)
        public DbSet<Models.Cortex.CortexNodeType> CortexNodeTypes { get; set; }
        public DbSet<Models.Cortex.CortexNode> CortexNodes { get; set; }
        public DbSet<Models.Cortex.CortexEdge> CortexEdges { get; set; }
        public DbSet<Models.Cortex.CortexChange> CortexChanges { get; set; }

        // Personal Home page layouts (widgets + shortcuts)
        public DbSet<UserHomeLayout> UserHomeLayouts { get; set; }

        // Finance › Creditors payment packs
        public DbSet<Models.Finance.Creditors.CreditorCompany> CreditorCompanies { get; set; }
        public DbSet<Models.Finance.Creditors.PaymentBatch> PaymentBatches { get; set; }
        public DbSet<Models.Finance.Creditors.PaymentBatchItem> PaymentBatchItems { get; set; }
        public DbSet<Models.Finance.Creditors.PaymentBatchDocument> PaymentBatchDocuments { get; set; }
        public DbSet<Models.Finance.Creditors.PaymentBatchEvent> PaymentBatchEvents { get; set; }
        public DbSet<Models.Finance.Creditors.CreditorCashflowBalance> CreditorCashflowBalances { get; set; }
        public DbSet<Models.Finance.Creditors.CreditorCashflowLine> CreditorCashflowLines { get; set; }
        public DbSet<Models.Finance.Creditors.CreditorBankAccount> CreditorBankAccounts { get; set; }
        public DbSet<Models.Finance.Creditors.VaultFile> VaultFiles { get; set; }
        public DbSet<Models.Finance.Creditors.BankTransaction> BankTransactions { get; set; }
        public DbSet<Models.Finance.Creditors.BankMatch> BankMatches { get; set; }
        public DbSet<Models.Finance.Creditors.VaultFileDownload> VaultFileDownloads { get; set; }
        public DbSet<Models.Finance.Creditors.VaultShareLink> VaultShareLinks { get; set; }
        public DbSet<Models.Finance.Creditors.ApAgingSnapshot> ApAgingSnapshots { get; set; }
        public DbSet<Models.Finance.Creditors.ApAgingVendor> ApAgingVendors { get; set; }
        public DbSet<Models.Finance.Creditors.ApAgingDocument> ApAgingDocuments { get; set; }
        public DbSet<Models.Welly.ShadowSubject> ShadowSubjects { get; set; }
        public DbSet<Models.Welly.ShadowEvent> ShadowEvents { get; set; }
        public DbSet<Models.Welly.ShadowSegment> ShadowSegments { get; set; }
        public DbSet<Models.AI.AiModel> AiModels { get; set; }
        public DbSet<Models.AI.AiTaskAssignment> AiTaskAssignments { get; set; }
        public DbSet<Models.AI.AiJob> AiJobs { get; set; }
        public DbSet<Models.AI.AiProposal> AiProposals { get; set; }
        public DbSet<Models.Network.NetworkDevice> NetworkDevices { get; set; }
        public DbSet<Models.Network.NetworkScan> NetworkScans { get; set; }
        public DbSet<Models.Pbx.PbxCoachingSession> PbxCoachingSessions { get; set; }
        public DbSet<Models.Pbx.PbxRecordingPlay> PbxRecordingPlays { get; set; }
        public DbSet<Models.Pbx.CallTranscript> CallTranscripts { get; set; }
        // Call Centre module
        public DbSet<Models.CallCentre.CallCentreAgent> CallCentreAgents { get; set; }
        public DbSet<Models.CallCentre.CallCentreClient> CallCentreClients { get; set; }
        public DbSet<Models.CallCentre.CallCentreClientCode> CallCentreClientCodes { get; set; }
        public DbSet<Models.CallCentre.CallCentreClientOwnership> CallCentreClientOwnerships { get; set; }
        public DbSet<Models.CallCentre.CallCentreFollowUp> CallCentreFollowUps { get; set; }
        public DbSet<Models.CallCentre.CallCentreActivity> CallCentreActivities { get; set; }
        public DbSet<Models.CallCentre.CatalogueItemImage> CatalogueItemImages { get; set; }
        public DbSet<Models.CallCentre.CatalogueItemNote> CatalogueItemNotes { get; set; }
        public DbSet<Models.CallCentre.TrainingItem> TrainingItems { get; set; }
        public DbSet<Models.CallCentre.TrainingCompletion> TrainingCompletions { get; set; }
        public DbSet<Models.CallCentre.KbArticle> KbArticles { get; set; }
        public DbSet<Models.CallCentre.EmailSentDaily> EmailSentDailies { get; set; }
        public DbSet<Models.CallCentre.CallCentreSetting> CallCentreSettings { get; set; }
        public DbSet<Models.WhatsApp.WhatsAppConversation> WhatsAppConversations { get; set; }
        public DbSet<Models.WhatsApp.WhatsAppMessage> WhatsAppMessages { get; set; }
        public DbSet<Models.Network.NetworkSighting> NetworkSightings { get; set; }
        public DbSet<Models.Archives.EmailArchiveLink> EmailArchiveLinks { get; set; }
        public DbSet<Models.Archives.EmailArchiveLinkEvent> EmailArchiveLinkEvents { get; set; }
        public DbSet<QuotationRequest> QuotationRequests { get; set; }
        public DbSet<QuotationRequestFile> QuotationRequestFiles { get; set; }
        public DbSet<Models.Logistics.TripsheetVerification> TripsheetVerifications { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<UserHomeLayout>(e => e.HasIndex(l => l.UserId).IsUnique());

            // Creditors payment packs
            modelBuilder.Entity<Models.Finance.Creditors.CreditorCompany>(e => e.HasIndex(c => c.Code).IsUnique());
            modelBuilder.Entity<Models.Finance.Creditors.PaymentBatch>(e =>
            {
                e.HasIndex(b => b.BatchNumber).IsUnique();
                e.HasIndex(b => new { b.CompanyCode, b.Status });
                e.Property(b => b.TotalAmount).HasPrecision(18, 2);
                e.HasMany(b => b.Items).WithOne(i => i.Batch).HasForeignKey(i => i.BatchId).OnDelete(DeleteBehavior.Cascade);
                e.HasMany(b => b.Documents).WithOne(d => d.Batch).HasForeignKey(d => d.BatchId).OnDelete(DeleteBehavior.Cascade);
                e.HasMany(b => b.Events).WithOne(x => x.Batch).HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Cascade);
            });
            modelBuilder.Entity<Models.Finance.Creditors.PaymentBatchItem>(e =>
            {
                e.HasIndex(i => i.BatchId);
                e.HasIndex(i => i.AccountNumber);
                e.Property(i => i.Amount).HasPrecision(18, 2);
            });
            modelBuilder.Entity<Models.Finance.Creditors.PaymentBatchDocument>(e =>
            {
                e.HasIndex(d => new { d.BatchId, d.DocType });
                e.HasIndex(d => d.Sha256);
                e.Property(d => d.ExtractedAmount).HasPrecision(18, 2);
            });
            modelBuilder.Entity<Models.Finance.Creditors.PaymentBatchEvent>(e => e.HasIndex(x => x.BatchId));
            modelBuilder.Entity<Models.Finance.Creditors.CreditorCashflowBalance>(e =>
            {
                e.HasIndex(x => new { x.CompanyCode, x.AsAt });
                e.Property(x => x.Balance).HasPrecision(18, 2);
            });
            modelBuilder.Entity<Models.Finance.Creditors.BankTransaction>(e =>
            {
                e.HasIndex(x => new { x.BankAccountId, x.LineHash }).IsUnique();
                e.HasIndex(x => new { x.CompanyCode, x.TxnDate });
                e.HasIndex(x => x.VaultFileId);
                e.Property(x => x.Amount).HasPrecision(18, 2);
                e.Property(x => x.Balance).HasPrecision(18, 2);
            });
            modelBuilder.Entity<Models.AI.AiModel>(e => { e.HasIndex(x => x.Name).IsUnique(); });
            modelBuilder.Entity<Models.Logistics.TripsheetVerification>(e =>
            {
                e.HasIndex(x => new { x.LoadId, x.CreatedAt });
                e.HasIndex(x => new { x.Status, x.CreatedAt });
            });
            modelBuilder.Entity<Models.AI.AiTaskAssignment>(e =>
            {
                e.HasIndex(x => x.TaskKey).IsUnique();
                e.HasOne(x => x.Model).WithMany().HasForeignKey(x => x.ModelId).OnDelete(DeleteBehavior.SetNull);
                e.HasOne(x => x.FallbackModel).WithMany().HasForeignKey(x => x.FallbackModelId).OnDelete(DeleteBehavior.NoAction);
            });
            modelBuilder.Entity<Models.AI.AiJob>(e =>
            {
                e.HasIndex(x => new { x.Status, x.Priority, x.CreatedAt });
                e.HasIndex(x => x.TaskKey);
                e.HasIndex(x => x.FinishedAt);
                e.HasOne(x => x.Model).WithMany().HasForeignKey(x => x.ModelId).OnDelete(DeleteBehavior.SetNull);
            });
            modelBuilder.Entity<Models.Finance.Creditors.BankMatch>(e =>
            {
                e.HasIndex(x => new { x.BankTransactionId, x.RemittanceEmailId }).IsUnique();
                e.HasIndex(x => x.RemittanceEmailId);
            });
            modelBuilder.Entity<Models.Finance.Creditors.CreditorCashflowLine>(e =>
            {
                e.HasIndex(x => new { x.CompanyCode, x.Section });
                e.Property(x => x.Amount).HasPrecision(18, 2);
            });
            modelBuilder.Entity<Models.Finance.Creditors.ApAgingSnapshot>(e =>
            {
                e.HasIndex(x => new { x.CompanyCode, x.AsOfDate });
                foreach (var p in new[] { nameof(Models.Finance.Creditors.ApAgingSnapshot.TotalCurrent), nameof(Models.Finance.Creditors.ApAgingSnapshot.TotalOverdue), nameof(Models.Finance.Creditors.ApAgingSnapshot.TotalPayables) })
                    e.Property<decimal>(p).HasPrecision(18, 2);
                e.HasMany(x => x.Vendors).WithOne(v => v.Snapshot).HasForeignKey(v => v.SnapshotId).OnDelete(DeleteBehavior.Cascade);
                e.HasMany(x => x.Documents).WithOne(v => v.Snapshot).HasForeignKey(v => v.SnapshotId).OnDelete(DeleteBehavior.Cascade);
            });
            modelBuilder.Entity<Models.Finance.Creditors.ApAgingVendor>(e =>
            {
                e.HasIndex(x => new { x.SnapshotId, x.VendorCode });
                foreach (var p in new[] { "Current", "Days30", "Days60", "Days90", "Over90", "Overdue", "Total" })
                    e.Property<decimal>(p).HasPrecision(18, 2);
            });
            modelBuilder.Entity<Models.Finance.Creditors.ApAgingDocument>(e =>
            {
                e.HasIndex(x => new { x.SnapshotId, x.VendorCode });
                e.HasIndex(x => x.DocNumber);
                foreach (var p in new[] { "Current", "Days30", "Days60", "Days90", "Over90", "Overdue", "Total" })
                    e.Property<decimal>(p).HasPrecision(18, 2);
            });

            // Quotation requests (Finance › Approvals)
            modelBuilder.Entity<QuotationRequest>(e =>
            {
                e.HasIndex(x => x.Status);
                e.HasIndex(x => x.UserId);
                e.Property(x => x.EstimatedAmount).HasPrecision(18, 2);
                e.HasMany(x => x.Files).WithOne(f => f.Request).HasForeignKey(f => f.QuotationRequestId).OnDelete(DeleteBehavior.Cascade);
            });
            modelBuilder.Entity<QuotationRequestFile>(e => { e.HasIndex(x => x.QuotationRequestId); e.Property(x => x.Amount).HasPrecision(18, 2); });

            // Cortex
            modelBuilder.Entity<Models.Cortex.CortexNode>(e =>
            {
                e.HasIndex(n => n.Key).IsUnique();
                e.HasIndex(n => new { n.Type, n.IsActive });
                e.HasIndex(n => n.ParentKey);
            });
            modelBuilder.Entity<Models.Cortex.CortexEdge>(e =>
            {
                e.HasIndex(x => new { x.FromKey, x.ToKey, x.Relation }).IsUnique();
                e.HasIndex(x => x.ToKey);
            });
            modelBuilder.Entity<Models.Cortex.CortexChange>(e => e.HasIndex(c => new { c.TargetKey, c.OccurredAt }));

            // Flows
            modelBuilder.Entity<Models.Flows.FlowDefinition>(e =>
            {
                e.HasOne(d => d.CreatedByUser).WithMany().HasForeignKey(d => d.CreatedByUserId).OnDelete(DeleteBehavior.NoAction);
            });
            modelBuilder.Entity<Models.Flows.FlowRun>(e =>
            {
                e.HasOne(r => r.Definition).WithMany(d => d.Runs).HasForeignKey(r => r.FlowDefinitionId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne(r => r.StartedByUser).WithMany().HasForeignKey(r => r.StartedByUserId).OnDelete(DeleteBehavior.NoAction);
                e.HasIndex(r => r.Status);
                e.HasIndex(r => new { r.EntityType, r.EntityKey });
                e.HasIndex(r => r.RunNumber).IsUnique();
            });
            modelBuilder.Entity<Models.Flows.FlowTask>(e =>
            {
                e.HasOne(t => t.Run).WithMany(r => r.Tasks).HasForeignKey(t => t.FlowRunId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne(t => t.CompletedByUser).WithMany().HasForeignKey(t => t.CompletedByUserId).OnDelete(DeleteBehavior.NoAction);
                e.HasIndex(t => new { t.Status, t.AssignedToUserId });
                e.HasIndex(t => t.DueAt);
            });
            modelBuilder.Entity<Models.Flows.FlowAuditEvent>(e =>
            {
                e.HasOne(a => a.Run).WithMany(r => r.Events).HasForeignKey(a => a.FlowRunId).OnDelete(DeleteBehavior.Cascade);
                e.HasIndex(a => a.FlowRunId);
            });

            // Shipments: two FKs to the same address table, 1:1 waybill/pod, append-only events.
            modelBuilder.Entity<Models.Logistics.Shipments.Shipment>(e =>
            {
                e.HasOne(s => s.PickupAddress).WithMany().HasForeignKey(s => s.PickupAddressId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(s => s.DeliveryAddress).WithMany().HasForeignKey(s => s.DeliveryAddressId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(s => s.Booking).WithMany(b => b.Shipments).HasForeignKey(s => s.BookingId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne(s => s.Load).WithMany().HasForeignKey(s => s.LoadId).OnDelete(DeleteBehavior.SetNull);
                e.HasOne(s => s.Waybill).WithOne(w => w.Shipment).HasForeignKey<Models.Logistics.Shipments.ShipmentWaybill>(w => w.ShipmentId);
                e.HasOne(s => s.Pod).WithOne(p => p.Shipment).HasForeignKey<Models.Logistics.Shipments.ShipmentPod>(p => p.ShipmentId);
                e.HasIndex(s => s.Status);
                e.HasIndex(s => s.LoadId);
                e.HasIndex(s => s.CollectionDate);
                e.Property(s => s.TotalWeightKg).HasPrecision(18, 3);
            });
            modelBuilder.Entity<Models.Logistics.Shipments.ShipmentItem>(e =>
            {
                e.Property(i => i.WeightKg).HasPrecision(18, 3);
                e.Property(i => i.LengthCm).HasPrecision(18, 2);
                e.Property(i => i.WidthCm).HasPrecision(18, 2);
                e.Property(i => i.HeightCm).HasPrecision(18, 2);
            });
            modelBuilder.Entity<Models.Logistics.Shipments.ClientBooking>(e =>
            {
                e.HasIndex(b => b.BookingNo).IsUnique();
                e.HasIndex(b => new { b.CustomerId, b.Status });
            });
            modelBuilder.Entity<Models.Logistics.Shipments.ShipmentWaybill>(e =>
            {
                e.HasIndex(w => w.WaybillNo).IsUnique();
                e.HasIndex(w => w.TrackingToken).IsUnique();
            });
            modelBuilder.Entity<Models.Logistics.Shipments.ShipmentEvent>(e => e.HasIndex(x => new { x.ShipmentId, x.OccurredAt }));
            modelBuilder.Entity<Models.Logistics.Shipments.ShipmentDriverScan>(e => e.HasIndex(x => x.ScanId).IsUnique());
            modelBuilder.Entity<Models.Logistics.Shipments.ShipmentAddress>(e => e.HasIndex(a => new { a.CustomerId, a.IsSaved }));
            modelBuilder.Entity<Models.Logistics.Shipments.PortalUser>(e =>
            {
                e.HasIndex(u => u.Email).IsUnique();
                e.HasIndex(u => u.CustomerId);
                e.HasOne(u => u.Customer).WithMany().HasForeignKey(u => u.CustomerId).OnDelete(DeleteBehavior.Restrict);
            });
            modelBuilder.Entity<Models.Logistics.Shipments.PortalNotificationPref>(e => e.HasIndex(p => p.PortalUserId).IsUnique());
            modelBuilder.Entity<Models.Logistics.Shipments.PortalSupportMessage>(e => e.HasIndex(m => new { m.PortalUserId, m.CreatedAt }));
            // Vehicle movement history: fast lookups by vehicle/day and idempotent upserts by CarTrack trip id
            modelBuilder.Entity<Models.Logistics.VehicleMovementHistory>(e =>
            {
                e.HasIndex(x => new { x.VehicleId, x.MovementDate });
                e.HasIndex(x => new { x.RegistrationNumber, x.MovementDate });
                e.HasIndex(x => x.CartrackTripId).IsUnique();
            });
            // GPS breadcrumbs: one row per distinct CarTrack fix per vehicle; queried by load or vehicle/time
            modelBuilder.Entity<Models.Logistics.VehiclePositionLog>(e =>
            {
                e.HasIndex(x => new { x.VehicleId, x.RecordedAt }).IsUnique();
                e.HasIndex(x => new { x.LoadId, x.RecordedAt });
            });

            // Requisition invoice workflow indexes + cascade of history rows
            modelBuilder.Entity<Models.Requisitions.RequisitionInvoice>(e =>
            {
                e.HasIndex(x => x.Stage);
                e.HasIndex(x => x.State);
                e.HasIndex(x => x.ReferenceNumber);
                e.HasMany(x => x.ApprovalSteps)
                    .WithOne(s => s.RequisitionInvoice!)
                    .HasForeignKey(s => s.RequisitionInvoiceId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            // Generic electronic signatures: fast lookup by the entity they belong to
            modelBuilder.Entity<Models.Signatures.ElectronicSignature>(e =>
            {
                e.HasIndex(x => new { x.EntityType, x.EntityId });
            });

            // Configure biometric system relationships
            modelBuilder.Entity<AttendanceRecord>()
                .HasOne(a => a.Employee)
                .WithMany(e => e.AttendanceRecords)
                .HasForeignKey(a => a.EmpID)
                .OnDelete(DeleteBehavior.Cascade);

            // Configure relationships
            modelBuilder.Entity<User>()
                .HasOne(u => u.Department)
                .WithMany(d => d.Users)
                .HasForeignKey(u => u.DepartmentId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Board>()
                .HasOne(b => b.Department)
                .WithMany(d => d.Boards)
                .HasForeignKey(b => b.DepartmentId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<List>()
                .HasOne(l => l.Board)
                .WithMany(b => b.Lists)
                .HasForeignKey(l => l.BoardId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Card>()
                .HasOne(c => c.List)
                .WithMany(l => l.Cards)
                .HasForeignKey(c => c.ListId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Card>()
                .HasOne(c => c.AssignedTo)
                .WithMany(u => u.AssignedCards)
                .HasForeignKey(c => c.AssignedToUserId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<CardComment>()
                .HasOne(cc => cc.Card)
                .WithMany(c => c.Comments)
                .HasForeignKey(cc => cc.CardId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<CardAttachment>()
                .HasOne(ca => ca.Card)
                .WithMany(c => c.Attachments)
                .HasForeignKey(ca => ca.CardId)
                .OnDelete(DeleteBehavior.Cascade);

            // Attendance System relationships
            modelBuilder.Entity<Attendance>()
                .HasOne(a => a.Employee)
                .WithMany(e => e.Attendances)
                .HasForeignKey(a => a.EmployeeId)
                .OnDelete(DeleteBehavior.Cascade);

            // Support Ticket System relationships
            modelBuilder.Entity<TicketComment>()
                .HasOne(tc => tc.Ticket)
                .WithMany(t => t.Comments)
                .HasForeignKey(tc => tc.TicketId)
                .OnDelete(DeleteBehavior.Cascade);

            // Messaging System relationships
            modelBuilder.Entity<ConversationParticipant>()
                .HasOne(cp => cp.Conversation)
                .WithMany(c => c.Participants)
                .HasForeignKey(cp => cp.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ConversationParticipant>()
                .HasOne(cp => cp.User)
                .WithMany()
                .HasForeignKey(cp => cp.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Message>()
                .HasOne(m => m.Conversation)
                .WithMany(c => c.Messages)
                .HasForeignKey(m => m.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Message>()
                .HasOne(m => m.Sender)
                .WithMany()
                .HasForeignKey(m => m.SenderId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Message>()
                .HasOne(m => m.ReplyToMessage)
                .WithMany()
                .HasForeignKey(m => m.ReplyToMessageId)
                .OnDelete(DeleteBehavior.NoAction);

            modelBuilder.Entity<MessageAttachment>()
                .HasOne(ma => ma.Message)
                .WithMany(m => m.Attachments)
                .HasForeignKey(ma => ma.MessageId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<MessageReadReceipt>()
                .HasOne(mr => mr.Message)
                .WithMany(m => m.ReadReceipts)
                .HasForeignKey(mr => mr.MessageId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<MessageReadReceipt>()
                .HasOne(mr => mr.User)
                .WithMany()
                .HasForeignKey(mr => mr.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            // Operating Company relationships
            modelBuilder.Entity<StaffOperatingCompany>()
                .HasOne(soc => soc.OperatingCompany)
                .WithMany(oc => oc.StaffMappings)
                .HasForeignKey(soc => soc.OperatingCompanyId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<StaffOperatingCompany>()
                .HasIndex(soc => new { soc.StaffMemberId, soc.OperatingCompanyId })
                .IsUnique();

            // Meeting System relationships
            modelBuilder.Entity<Meeting>()
                .HasOne(m => m.Organizer)
                .WithMany()
                .HasForeignKey(m => m.OrganizerId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<MeetingAttendee>()
                .HasOne(ma => ma.Meeting)
                .WithMany(m => m.Attendees)
                .HasForeignKey(ma => ma.MeetingId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<MeetingAttendee>()
                .HasOne(ma => ma.User)
                .WithMany()
                .HasForeignKey(ma => ma.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<MeetingNotification>()
                .HasOne(mn => mn.Meeting)
                .WithMany()
                .HasForeignKey(mn => mn.MeetingId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<MeetingNotification>()
                .HasOne(mn => mn.User)
                .WithMany()
                .HasForeignKey(mn => mn.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            // Announcement System relationships
            modelBuilder.Entity<Announcement>()
                .HasOne(a => a.CreatedByUser)
                .WithMany()
                .HasForeignKey(a => a.CreatedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<AnnouncementRead>()
                .HasOne(ar => ar.Announcement)
                .WithMany(a => a.ReadByUsers)
                .HasForeignKey(ar => ar.AnnouncementId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<AnnouncementRead>()
                .HasOne(ar => ar.User)
                .WithMany()
                .HasForeignKey(ar => ar.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            // Seed initial data
            SeedData(modelBuilder);
        }

        private void SeedData(ModelBuilder modelBuilder)
        {
            var seedDate = new DateTime(2025, 11, 3, 0, 0, 0, DateTimeKind.Utc);

            // Seed Departments
            modelBuilder.Entity<Department>().HasData(
                new Department { DepartmentId = 1, Name = "IT", ManagerName = "Jane Doe", CreatedAt = seedDate },
                new Department { DepartmentId = 2, Name = "Logistics", ManagerName = "Mike Johnson", CreatedAt = seedDate },
                new Department { DepartmentId = 3, Name = "Marketing", ManagerName = "John Smith", CreatedAt = seedDate }
            );

            // Seed Users (Password: "Kingsland" - BCrypt verification currently disabled)
            modelBuilder.Entity<User>().HasData(
                new User
                {
                    UserId = 1,
                    Name = "Admin User",
                    Email = "welcome@promedtechnologies.co.za",
                    PasswordHash = "Kingsland",
                    Role = "Super Admin",
                    CreatedAt = seedDate
                },
                new User
                {
                    UserId = 2,
                    Name = "Jane Doe",
                    Email = "jane@company.com",
                    PasswordHash = "$2a$11$XQRdlQ8P9RfHOKVYOz5Wy.vHZe8RrH7pNWEJhGCRdPQ6kV0UqKPXm",
                    Role = "Manager",
                    DepartmentId = 1,
                    CreatedAt = seedDate
                },
                new User
                {
                    UserId = 3,
                    Name = "Mike Johnson",
                    Email = "mike@company.com",
                    PasswordHash = "$2a$11$XQRdlQ8P9RfHOKVYOz5Wy.vHZe8RrH7pNWEJhGCRdPQ6kV0UqKPXm",
                    Role = "Manager",
                    DepartmentId = 2,
                    CreatedAt = seedDate
                },
                new User
                {
                    UserId = 4,
                    Name = "John Smith",
                    Email = "john@company.com",
                    PasswordHash = "$2a$11$XQRdlQ8P9RfHOKVYOz5Wy.vHZe8RrH7pNWEJhGCRdPQ6kV0UqKPXm",
                    Role = "Manager",
                    DepartmentId = 3,
                    CreatedAt = seedDate
                }
            );

            // Seed Boards - IT Department (12 projects)
            modelBuilder.Entity<Board>().HasData(
                new Board { BoardId = 1, DepartmentId = 1, Title = "IT Infrastructure", Description = "IT infrastructure projects", CreatedAt = seedDate },
                new Board { BoardId = 2, DepartmentId = 1, Title = "Software Development", Description = "Software development projects", CreatedAt = seedDate },
                new Board { BoardId = 3, DepartmentId = 1, Title = "Security", Description = "Security projects", CreatedAt = seedDate },
                new Board { BoardId = 4, DepartmentId = 1, Title = "Cloud Migration", Description = "Cloud migration projects", CreatedAt = seedDate },
                new Board { BoardId = 5, DepartmentId = 1, Title = "Network Upgrade", Description = "Network upgrade projects", CreatedAt = seedDate },
                new Board { BoardId = 6, DepartmentId = 1, Title = "Database Management", Description = "Database projects", CreatedAt = seedDate },
                new Board { BoardId = 7, DepartmentId = 1, Title = "Mobile Apps", Description = "Mobile application projects", CreatedAt = seedDate },
                new Board { BoardId = 8, DepartmentId = 1, Title = "DevOps", Description = "DevOps projects", CreatedAt = seedDate },
                new Board { BoardId = 9, DepartmentId = 1, Title = "AI Integration", Description = "AI integration projects", CreatedAt = seedDate },
                new Board { BoardId = 10, DepartmentId = 1, Title = "Help Desk System", Description = "Help desk system projects", CreatedAt = seedDate },
                new Board { BoardId = 11, DepartmentId = 1, Title = "Backup Solutions", Description = "Backup and recovery projects", CreatedAt = seedDate },
                new Board { BoardId = 12, DepartmentId = 1, Title = "Hardware Refresh", Description = "Hardware refresh projects", CreatedAt = seedDate },

                // Logistics Department (9 projects)
                new Board { BoardId = 13, DepartmentId = 2, Title = "Supply Chain", Description = "Supply chain projects", CreatedAt = seedDate },
                new Board { BoardId = 14, DepartmentId = 2, Title = "Warehouse Management", Description = "Warehouse projects", CreatedAt = seedDate },
                new Board { BoardId = 15, DepartmentId = 2, Title = "Fleet Management", Description = "Fleet management projects", CreatedAt = seedDate },
                new Board { BoardId = 16, DepartmentId = 2, Title = "Inventory Control", Description = "Inventory control projects", CreatedAt = seedDate },
                new Board { BoardId = 17, DepartmentId = 2, Title = "Shipping Optimization", Description = "Shipping optimization projects", CreatedAt = seedDate },
                new Board { BoardId = 18, DepartmentId = 2, Title = "Vendor Relations", Description = "Vendor relations projects", CreatedAt = seedDate },
                new Board { BoardId = 19, DepartmentId = 2, Title = "Route Planning", Description = "Route planning projects", CreatedAt = seedDate },
                new Board { BoardId = 20, DepartmentId = 2, Title = "Distribution Center", Description = "Distribution center projects", CreatedAt = seedDate },
                new Board { BoardId = 21, DepartmentId = 2, Title = "Quality Control", Description = "Quality control projects", CreatedAt = seedDate },

                // Marketing Department (7 projects)
                new Board { BoardId = 22, DepartmentId = 3, Title = "Digital Marketing", Description = "Digital marketing projects", CreatedAt = seedDate },
                new Board { BoardId = 23, DepartmentId = 3, Title = "Content Creation", Description = "Content creation projects", CreatedAt = seedDate },
                new Board { BoardId = 24, DepartmentId = 3, Title = "Brand Strategy", Description = "Brand strategy projects", CreatedAt = seedDate },
                new Board { BoardId = 25, DepartmentId = 3, Title = "Social Media", Description = "Social media projects", CreatedAt = seedDate },
                new Board { BoardId = 26, DepartmentId = 3, Title = "Email Campaigns", Description = "Email campaign projects", CreatedAt = seedDate },
                new Board { BoardId = 27, DepartmentId = 3, Title = "Events & Promotions", Description = "Events and promotions", CreatedAt = seedDate },
                new Board { BoardId = 28, DepartmentId = 3, Title = "Market Research", Description = "Market research projects", CreatedAt = seedDate }
            );

            // Seed Lists for Board 1 (IT Infrastructure)
            modelBuilder.Entity<List>().HasData(
                new List { ListId = 1, BoardId = 1, Title = "To Do", Position = 0, CreatedAt = seedDate },
                new List { ListId = 2, BoardId = 1, Title = "In Progress", Position = 1, CreatedAt = seedDate },
                new List { ListId = 3, BoardId = 1, Title = "Completed", Position = 2, CreatedAt = seedDate },
                new List { ListId = 4, BoardId = 1, Title = "Overdue", Position = 3, CreatedAt = seedDate }
            );

            // Seed Cards - Sample cards for IT Infrastructure board
            modelBuilder.Entity<Card>().HasData(
                // Completed cards (6)
                new Card { CardId = 1, ListId = 3, Title = "Server migration completed", Description = "Migrated legacy servers to new infrastructure", Position = 0, Status = "Completed", CreatedAt = seedDate.AddDays(-30) },
                new Card { CardId = 2, ListId = 3, Title = "Firewall upgrade finished", Description = "Upgraded firewall to latest version", Position = 1, Status = "Completed", CreatedAt = seedDate.AddDays(-25) },
                new Card { CardId = 3, ListId = 3, Title = "Backup system implemented", Description = "New backup system fully operational", Position = 2, Status = "Completed", CreatedAt = seedDate.AddDays(-20) },
                new Card { CardId = 4, ListId = 3, Title = "VPN setup complete", Description = "VPN infrastructure deployed", Position = 3, Status = "Completed", CreatedAt = seedDate.AddDays(-15) },
                new Card { CardId = 5, ListId = 3, Title = "Monitoring tools deployed", Description = "Infrastructure monitoring tools active", Position = 4, Status = "Completed", CreatedAt = seedDate.AddDays(-10) },
                new Card { CardId = 6, ListId = 3, Title = "Documentation updated", Description = "All infrastructure documentation current", Position = 5, Status = "Completed", CreatedAt = seedDate.AddDays(-5) },

                // In Progress cards (4)
                new Card { CardId = 7, ListId = 2, Title = "Load balancer configuration", Description = "Configuring load balancers", AssignedToUserId = 2, Position = 0, Status = "Active", CreatedAt = seedDate.AddDays(-3) },
                new Card { CardId = 8, ListId = 2, Title = "DNS migration", Description = "Migrating DNS infrastructure", AssignedToUserId = 2, Position = 1, Status = "Active", CreatedAt = seedDate.AddDays(-4) },
                new Card { CardId = 9, ListId = 2, Title = "SSL certificate renewal", Description = "Renewing SSL certificates", AssignedToUserId = 2, Position = 2, Status = "Active", CreatedAt = seedDate.AddDays(-2) },
                new Card { CardId = 10, ListId = 2, Title = "Storage expansion", Description = "Expanding storage capacity", AssignedToUserId = 2, Position = 3, Status = "Active", CreatedAt = seedDate.AddDays(-1) },

                // Overdue cards (2)
                new Card { CardId = 11, ListId = 4, Title = "Legacy system decommission", Description = "Decommission old servers", DueDate = seedDate.AddDays(-5), Position = 0, Status = "Active", CreatedAt = seedDate.AddDays(-20) },
                new Card { CardId = 12, ListId = 4, Title = "Security audit", Description = "Complete security audit", DueDate = seedDate.AddDays(-3), Position = 1, Status = "Active", CreatedAt = seedDate.AddDays(-15) }
            );

            // Seed Employees for Attendance System
            modelBuilder.Entity<Employee>().HasData(
                new Employee { EmployeeId = 1, FullName = "John Doe", EmployeeCode = "EMP001", Department = "IT", Position = "Software Developer", Email = "john.doe@company.com", PhoneNumber = "555-0101", HireDate = seedDate, Shift = "Morning", ShiftStartTime = new TimeSpan(8, 0, 0), ShiftEndTime = new TimeSpan(17, 0, 0), IsActive = true, CreatedAt = seedDate },
                new Employee { EmployeeId = 2, FullName = "Jane Smith", EmployeeCode = "EMP002", Department = "IT", Position = "Project Manager", Email = "jane.smith@company.com", PhoneNumber = "555-0102", HireDate = seedDate, Shift = "Morning", ShiftStartTime = new TimeSpan(8, 0, 0), ShiftEndTime = new TimeSpan(17, 0, 0), IsActive = true, CreatedAt = seedDate },
                new Employee { EmployeeId = 3, FullName = "Mike Johnson", EmployeeCode = "EMP003", Department = "Logistics", Position = "Warehouse Manager", Email = "mike.johnson@company.com", PhoneNumber = "555-0103", HireDate = seedDate, Shift = "Morning", ShiftStartTime = new TimeSpan(8, 0, 0), ShiftEndTime = new TimeSpan(17, 0, 0), IsActive = true, CreatedAt = seedDate },
                new Employee { EmployeeId = 4, FullName = "Sarah Williams", EmployeeCode = "EMP004", Department = "Marketing", Position = "Marketing Specialist", Email = "sarah.williams@company.com", PhoneNumber = "555-0104", HireDate = seedDate, Shift = "Morning", ShiftStartTime = new TimeSpan(8, 0, 0), ShiftEndTime = new TimeSpan(17, 0, 0), IsActive = true, CreatedAt = seedDate },
                new Employee { EmployeeId = 5, FullName = "Robert Brown", EmployeeCode = "EMP005", Department = "IT", Position = "DevOps Engineer", Email = "robert.brown@company.com", PhoneNumber = "555-0105", HireDate = seedDate, Shift = "Morning", ShiftStartTime = new TimeSpan(8, 0, 0), ShiftEndTime = new TimeSpan(17, 0, 0), IsActive = true, CreatedAt = seedDate },
                new Employee { EmployeeId = 6, FullName = "Emily Davis", EmployeeCode = "EMP006", Department = "Logistics", Position = "Logistics Coordinator", Email = "emily.davis@company.com", PhoneNumber = "555-0106", HireDate = seedDate, Shift = "Afternoon", ShiftStartTime = new TimeSpan(14, 0, 0), ShiftEndTime = new TimeSpan(22, 0, 0), IsActive = true, CreatedAt = seedDate },
                new Employee { EmployeeId = 7, FullName = "David Miller", EmployeeCode = "EMP007", Department = "Marketing", Position = "Content Writer", Email = "david.miller@company.com", PhoneNumber = "555-0107", HireDate = seedDate, Shift = "Morning", ShiftStartTime = new TimeSpan(8, 0, 0), ShiftEndTime = new TimeSpan(17, 0, 0), IsActive = true, CreatedAt = seedDate },
                new Employee { EmployeeId = 8, FullName = "Lisa Anderson", EmployeeCode = "EMP008", Department = "IT", Position = "QA Tester", Email = "lisa.anderson@company.com", PhoneNumber = "555-0108", HireDate = seedDate, Shift = "Morning", ShiftStartTime = new TimeSpan(8, 0, 0), ShiftEndTime = new TimeSpan(17, 0, 0), IsActive = true, CreatedAt = seedDate },
                new Employee { EmployeeId = 9, FullName = "James Wilson", EmployeeCode = "EMP009", Department = "Logistics", Position = "Delivery Driver", Email = "james.wilson@company.com", PhoneNumber = "555-0109", HireDate = seedDate, Shift = "Morning", ShiftStartTime = new TimeSpan(6, 0, 0), ShiftEndTime = new TimeSpan(14, 0, 0), IsActive = true, CreatedAt = seedDate },
                new Employee { EmployeeId = 10, FullName = "Maria Garcia", EmployeeCode = "EMP010", Department = "Marketing", Position = "Social Media Manager", Email = "maria.garcia@company.com", PhoneNumber = "555-0110", HireDate = seedDate, Shift = "Morning", ShiftStartTime = new TimeSpan(8, 0, 0), ShiftEndTime = new TimeSpan(17, 0, 0), IsActive = true, CreatedAt = seedDate }
            );

            // Seed Today's Attendance Records - using static date for consistency
            var attendanceDate = new DateTime(2025, 11, 4, 0, 0, 0, DateTimeKind.Utc);
            modelBuilder.Entity<Attendance>().HasData(
                // Present employees
                new Attendance { AttendanceId = 1, EmployeeId = 1, Date = attendanceDate, TimeIn = attendanceDate.AddHours(8).AddMinutes(0), Shift = "Morning", Status = "Present", IsLate = false, CreatedAt = seedDate },
                new Attendance { AttendanceId = 2, EmployeeId = 2, Date = attendanceDate, TimeIn = attendanceDate.AddHours(7).AddMinutes(55), Shift = "Morning", Status = "Present", IsLate = false, CreatedAt = seedDate },
                new Attendance { AttendanceId = 3, EmployeeId = 3, Date = attendanceDate, TimeIn = attendanceDate.AddHours(8).AddMinutes(15), Shift = "Morning", Status = "Present", IsLate = true, LateMinutes = 15, CreatedAt = seedDate },
                new Attendance { AttendanceId = 4, EmployeeId = 5, Date = attendanceDate, TimeIn = attendanceDate.AddHours(8).AddMinutes(5), Shift = "Morning", Status = "Present", IsLate = true, LateMinutes = 5, CreatedAt = seedDate },
                new Attendance { AttendanceId = 5, EmployeeId = 6, Date = attendanceDate, TimeIn = attendanceDate.AddHours(14).AddMinutes(0), Shift = "Afternoon", Status = "Present", IsLate = false, CreatedAt = seedDate },
                new Attendance { AttendanceId = 6, EmployeeId = 7, Date = attendanceDate, TimeIn = attendanceDate.AddHours(8).AddMinutes(10), Shift = "Morning", Status = "Present", IsLate = true, LateMinutes = 10, CreatedAt = seedDate },
                new Attendance { AttendanceId = 7, EmployeeId = 9, Date = attendanceDate, TimeIn = attendanceDate.AddHours(6).AddMinutes(0), Shift = "Morning", Status = "Present", IsLate = false, CreatedAt = seedDate },
                // Absent employees
                new Attendance { AttendanceId = 8, EmployeeId = 4, Date = attendanceDate, Shift = "Morning", Status = "Absent", IsLate = false, CreatedAt = seedDate },
                new Attendance { AttendanceId = 9, EmployeeId = 8, Date = attendanceDate, Shift = "Morning", Status = "Absent", IsLate = false, CreatedAt = seedDate },
                new Attendance { AttendanceId = 10, EmployeeId = 10, Date = attendanceDate, Shift = "Morning", Status = "Absent", IsLate = false, CreatedAt = seedDate }
            );

            // Seed Attendance Admin
            modelBuilder.Entity<AttendanceAdmin>().HasData(
                new AttendanceAdmin
                {
                    AdminId = 1,
                    Username = "admin",
                    Email = "admin@company.com",
                    PasswordHash = "$2a$11$XQRdlQ8P9RfHOKVYOz5Wy.vHZe8RrH7pNWEJhGCRdPQ6kV0UqKPXm", // Admin123!
                    FullName = "System Administrator",
                    IsActive = true,
                    CreatedAt = seedDate
                }
            );

            // Logistics System relationships
            modelBuilder.Entity<Models.Logistics.Vehicle>()
                .HasOne(v => v.VehicleType)
                .WithMany(vt => vt.Vehicles)
                .HasForeignKey(v => v.VehicleTypeId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Models.Logistics.Vehicle>()
                .HasOne(v => v.CurrentDriver)
                .WithMany(d => d.Vehicles)
                .HasForeignKey(v => v.CurrentDriverId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Models.Logistics.Load>()
                .HasOne(l => l.Customer)
                .WithMany(c => c.Loads)
                .HasForeignKey(l => l.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Models.Logistics.Load>()
                .HasOne(l => l.Vehicle)
                .WithMany(v => v.Loads)
                .HasForeignKey(l => l.VehicleId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Models.Logistics.Load>()
                .HasOne(l => l.Driver)
                .WithMany(d => d.Loads)
                .HasForeignKey(l => l.DriverId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Models.Logistics.LoadItem>()
                .HasOne(li => li.Load)
                .WithMany(l => l.LoadItems)
                .HasForeignKey(li => li.LoadId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Models.Logistics.LoadItem>()
                .HasOne(li => li.Commodity)
                .WithMany(c => c.LoadItems)
                .HasForeignKey(li => li.CommodityId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Models.Logistics.LoadStop>()
                .HasOne(ls => ls.Load)
                .WithMany(l => l.Stops)
                .HasForeignKey(ls => ls.LoadId)
                .OnDelete(DeleteBehavior.Cascade);

            // StopCommodity relationships
            modelBuilder.Entity<Models.Logistics.StopCommodity>()
                .HasOne(sc => sc.LoadStop)
                .WithMany(ls => ls.Commodities)
                .HasForeignKey(sc => sc.LoadStopId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Models.Logistics.StopCommodity>()
                .HasOne(sc => sc.Commodity)
                .WithMany()
                .HasForeignKey(sc => sc.CommodityId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Models.Logistics.StopCommodity>()
                .HasOne(sc => sc.Contract)
                .WithMany()
                .HasForeignKey(sc => sc.ContractId)
                .OnDelete(DeleteBehavior.Restrict);

            // LoadStop Customer and Warehouse relationships
            modelBuilder.Entity<Models.Logistics.LoadStop>()
                .HasOne(ls => ls.Customer)
                .WithMany()
                .HasForeignKey(ls => ls.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Models.Logistics.LoadStop>()
                .HasOne(ls => ls.Warehouse)
                .WithMany()
                .HasForeignKey(ls => ls.WarehouseId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Models.Logistics.ProofOfDelivery>()
                .HasOne(pod => pod.Load)
                .WithOne(l => l.ProofOfDelivery)
                .HasForeignKey<Models.Logistics.ProofOfDelivery>(pod => pod.LoadId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Models.Logistics.WarehouseInventory>()
                .HasOne(wi => wi.Warehouse)
                .WithMany(w => w.Inventory)
                .HasForeignKey(wi => wi.WarehouseId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Models.Logistics.WarehouseInventory>()
                .HasOne(wi => wi.Commodity)
                .WithMany(c => c.InventoryRecords)
                .HasForeignKey(wi => wi.CommodityId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Models.Logistics.StockTransfer>()
                .HasOne(st => st.FromWarehouse)
                .WithMany(w => w.TransfersFrom)
                .HasForeignKey(st => st.FromWarehouseId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Models.Logistics.StockTransfer>()
                .HasOne(st => st.ToWarehouse)
                .WithMany(w => w.TransfersTo)
                .HasForeignKey(st => st.ToWarehouseId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Models.Logistics.StockTransfer>()
                .HasOne(st => st.Commodity)
                .WithMany()
                .HasForeignKey(st => st.CommodityId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Models.Logistics.Backorder>()
                .HasOne(bo => bo.Inventory)
                .WithMany(inv => inv.Backorders)
                .HasForeignKey(bo => bo.InventoryId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Models.Logistics.Backorder>()
                .HasOne(bo => bo.Customer)
                .WithMany()
                .HasForeignKey(bo => bo.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Models.Logistics.Invoice>()
                .HasOne(i => i.Customer)
                .WithMany(c => c.Invoices)
                .HasForeignKey(i => i.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Models.Logistics.Invoice>()
                .HasOne(i => i.Load)
                .WithOne(l => l.Invoice)
                .HasForeignKey<Models.Logistics.Invoice>(i => i.LoadId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Models.Logistics.InvoiceLineItem>()
                .HasOne(ili => ili.Invoice)
                .WithMany(i => i.LineItems)
                .HasForeignKey(ili => ili.InvoiceId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Models.Logistics.VehicleMaintenance>()
                .HasOne(vm => vm.Vehicle)
                .WithMany(v => v.MaintenanceRecords)
                .HasForeignKey(vm => vm.VehicleId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Models.Logistics.CustomerContract>()
                .HasOne(cc => cc.Customer)
                .WithMany(c => c.Contracts)
                .HasForeignKey(cc => cc.CustomerId)
                .OnDelete(DeleteBehavior.Cascade);

            // CustomerDeliveryAddress - explicitly configure relationship to LogisticsCustomers
            modelBuilder.Entity<Models.Logistics.CustomerDeliveryAddress>()
                .HasOne(cda => cda.Customer)
                .WithMany(c => c.DeliveryAddresses)
                .HasForeignKey(cda => cda.CustomerId)
                .OnDelete(DeleteBehavior.Cascade);

            // Collaborative Documents relationships
            modelBuilder.Entity<CollaborativeDocument>()
                .HasOne(d => d.CreatedBy)
                .WithMany()
                .HasForeignKey(d => d.CreatedById)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<CollaborativeDocument>()
                .HasOne(d => d.LastModifiedBy)
                .WithMany()
                .HasForeignKey(d => d.LastModifiedById)
                .OnDelete(DeleteBehavior.NoAction);

            modelBuilder.Entity<DocumentSnapshot>()
                .HasOne(s => s.Document)
                .WithMany(d => d.Snapshots)
                .HasForeignKey(s => s.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<DocumentSnapshot>()
                .HasOne(s => s.CreatedBy)
                .WithMany()
                .HasForeignKey(s => s.CreatedById)
                .OnDelete(DeleteBehavior.NoAction);

            modelBuilder.Entity<DocumentCollaborator>()
                .HasOne(c => c.Document)
                .WithMany(d => d.Collaborators)
                .HasForeignKey(c => c.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<DocumentCollaborator>()
                .HasOne(c => c.User)
                .WithMany()
                .HasForeignKey(c => c.UserId)
                .OnDelete(DeleteBehavior.NoAction);

            // Report Cache - unique index on CacheKey for fast lookups
            modelBuilder.Entity<ReportCache>(entity =>
            {
                entity.HasIndex(e => e.CacheKey).IsUnique();
                entity.HasIndex(e => e.ExpiresAt); // For cleanup queries
                entity.HasIndex(e => new { e.ReportType, e.FromDate, e.ToDate }); // For browsing
            });

            // PodDocuments - standalone POD files by driver/date/region
            modelBuilder.Entity<Models.Logistics.PodDocument>(entity =>
            {
                entity.HasIndex(e => e.DeliveryDate);
                entity.HasIndex(e => e.Region);
                entity.HasIndex(e => e.DriverId);
                entity.HasIndex(e => new { e.DriverName, e.DeliveryDate, e.Region });
            });

            // SalesHistoryRecord - historical sales ledger for the Sales History tab
            modelBuilder.Entity<Models.Logistics.SalesHistoryRecord>(entity =>
            {
                entity.HasIndex(e => e.InvoiceDate);
                entity.HasIndex(e => e.InvoiceNumber);
                entity.HasIndex(e => e.CustomerName);
                entity.HasIndex(e => e.SourceCompany);
                entity.HasIndex(e => new { e.SourceCompany, e.InvoiceDate });
            });

            // SalesHistoryLineItem - detailed product lines enriching the ledger
            modelBuilder.Entity<Models.Logistics.SalesHistoryLineItem>(entity =>
            {
                entity.HasIndex(e => e.InvoiceNumber);
                entity.HasIndex(e => e.ItemCode);
                entity.HasIndex(e => e.SalesHistoryRecordId);
                entity.HasIndex(e => e.SourceCompany);
            });

            modelBuilder.Entity<Models.Logistics.PodDocumentInvoiceLink>(entity =>
            {
                entity.HasIndex(e => e.PodDocumentId);
                entity.HasIndex(e => e.InvoiceId);
                entity.HasIndex(e => e.InvoiceNumber);
                // Only enforce uniqueness for MATCHED links (InvoiceId not null).
                // Unmatched/pending links (null InvoiceId) can repeat freely.
                entity.HasIndex(e => new { e.PodDocumentId, e.InvoiceId })
                    .IsUnique()
                    .HasFilter("[InvoiceId] IS NOT NULL");

                entity.HasOne(e => e.PodDocument)
                    .WithMany(p => p.InvoiceLinks)
                    .HasForeignKey(e => e.PodDocumentId)
                    .OnDelete(DeleteBehavior.Cascade);

                // InvoiceId is optional. If the invoice is later deleted, keep the link
                // (and its InvoiceNumber) but null the FK — the tag history is preserved.
                entity.HasOne(e => e.Invoice)
                    .WithMany(i => i.PodDocumentLinks)
                    .HasForeignKey(e => e.InvoiceId)
                    .IsRequired(false)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            // Finance Module Relationships
            modelBuilder.Entity<Models.Finance.Budget>()
                .HasMany(b => b.LineItems)
                .WithOne(li => li.Budget)
                .HasForeignKey(li => li.BudgetId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Models.Finance.BudgetLineItem>()
                .HasOne(li => li.Category)
                .WithMany()
                .HasForeignKey(li => li.CategoryId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Models.Finance.PurchaseOrder>()
                .HasMany(po => po.Items)
                .WithOne(i => i.PurchaseOrder)
                .HasForeignKey(i => i.PurchaseOrderId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Models.Finance.PurchaseOrder>()
                .HasOne(po => po.Category)
                .WithMany()
                .HasForeignKey(po => po.CategoryId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Models.Finance.Expense>()
                .HasOne(e => e.Category)
                .WithMany()
                .HasForeignKey(e => e.CategoryId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Models.Finance.Expense>()
                .HasOne(e => e.Budget)
                .WithMany()
                .HasForeignKey(e => e.BudgetId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Models.Finance.Expense>()
                .HasOne(e => e.PurchaseOrder)
                .WithMany()
                .HasForeignKey(e => e.PurchaseOrderId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Models.Finance.Payment>()
                .HasOne(p => p.Expense)
                .WithMany()
                .HasForeignKey(p => p.ExpenseId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Models.Finance.Payment>()
                .HasOne(p => p.PurchaseOrder)
                .WithMany()
                .HasForeignKey(p => p.PurchaseOrderId)
                .OnDelete(DeleteBehavior.SetNull);
        }
    }
}
