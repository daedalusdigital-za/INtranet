using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTracker.API.Data;

#nullable disable

namespace ProjectTracker.API.Migrations
{
    /// <summary>
    /// Call Centre module: agents, their clients (leads/customers) with ERP code links and ownership history, follow-ups,
    /// activity timeline, catalogue pictures/notes, training, knowledge-base articles, sent-email counts, settings and the
    /// shared WhatsApp inbox. Also keeps the ERP salesperson number on imported invoices.
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261211120000_CallCentre")]
    public partial class CallCentre : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF COL_LENGTH('ImportedInvoices', 'SalesRepCode') IS NULL
    ALTER TABLE ImportedInvoices ADD SalesRepCode nvarchar(50) NULL;

IF OBJECT_ID('CallCentreAgents') IS NULL
CREATE TABLE CallCentreAgents (
    Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_CallCentreAgents PRIMARY KEY,
    UserId int NOT NULL,
    Companies nvarchar(100) NULL,
    Provinces nvarchar(300) NULL,
    MonthlyTarget decimal(18,2) NOT NULL CONSTRAINT DF_CallCentreAgents_Target DEFAULT 0,
    IsSupervisor bit NOT NULL CONSTRAINT DF_CallCentreAgents_Sup DEFAULT 0,
    IsActive bit NOT NULL CONSTRAINT DF_CallCentreAgents_Active DEFAULT 1,
    ErpRepCode nvarchar(50) NULL,
    CreatedAt datetime2 NOT NULL,
    UpdatedAt datetime2 NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_CallCentreAgents_User')
CREATE UNIQUE INDEX UX_CallCentreAgents_User ON CallCentreAgents (UserId);

IF OBJECT_ID('CallCentreClients') IS NULL
CREATE TABLE CallCentreClients (
    Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_CallCentreClients PRIMARY KEY,
    Name nvarchar(200) NOT NULL,
    ContactPerson nvarchar(150) NULL,
    Phone nvarchar(50) NULL,
    Mobile nvarchar(50) NULL,
    Email nvarchar(200) NULL,
    WhatsApp nvarchar(50) NULL,
    PhoneKey nvarchar(30) NULL,
    MobileKey nvarchar(30) NULL,
    WhatsAppKey nvarchar(30) NULL,
    Province nvarchar(50) NULL,
    Town nvarchar(100) NULL,
    Company nvarchar(10) NULL,
    Type nvarchar(50) NULL,
    OwnerUserId int NOT NULL,
    Status nvarchar(20) NOT NULL,
    Source nvarchar(20) NULL,
    Notes nvarchar(max) NULL,
    CreatedAt datetime2 NOT NULL,
    UpdatedAt datetime2 NULL,
    LastContactAt datetime2 NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CallCentreClients_Owner')
CREATE INDEX IX_CallCentreClients_Owner ON CallCentreClients (OwnerUserId, Status);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CallCentreClients_PhoneKey')
CREATE INDEX IX_CallCentreClients_PhoneKey ON CallCentreClients (PhoneKey);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CallCentreClients_MobileKey')
CREATE INDEX IX_CallCentreClients_MobileKey ON CallCentreClients (MobileKey);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CallCentreClients_WhatsAppKey')
CREATE INDEX IX_CallCentreClients_WhatsAppKey ON CallCentreClients (WhatsAppKey);

IF OBJECT_ID('CallCentreClientCodes') IS NULL
CREATE TABLE CallCentreClientCodes (
    Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_CallCentreClientCodes PRIMARY KEY,
    ClientId int NOT NULL CONSTRAINT FK_CallCentreClientCodes_Client REFERENCES CallCentreClients(Id) ON DELETE CASCADE,
    Company nvarchar(10) NOT NULL,
    ErpCode nvarchar(50) NOT NULL,
    Status nvarchar(10) NOT NULL,
    CreditFrom datetime2 NULL,
    RequestedByUserId int NOT NULL,
    ApprovedByUserId int NULL,
    CreatedAt datetime2 NOT NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_CallCentreClientCodes_Code')
CREATE UNIQUE INDEX UX_CallCentreClientCodes_Code ON CallCentreClientCodes (Company, ErpCode) WHERE Status <> 'Rejected';
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CallCentreClientCodes_Client')
CREATE INDEX IX_CallCentreClientCodes_Client ON CallCentreClientCodes (ClientId);

IF OBJECT_ID('CallCentreClientOwnerships') IS NULL
CREATE TABLE CallCentreClientOwnerships (
    Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_CallCentreClientOwnerships PRIMARY KEY,
    ClientId int NOT NULL,
    AgentUserId int NOT NULL,
    [From] datetime2 NOT NULL,
    [To] datetime2 NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CallCentreClientOwnerships_Client')
CREATE INDEX IX_CallCentreClientOwnerships_Client ON CallCentreClientOwnerships (ClientId);

IF OBJECT_ID('CallCentreFollowUps') IS NULL
CREATE TABLE CallCentreFollowUps (
    Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_CallCentreFollowUps PRIMARY KEY,
    ClientId int NULL,
    AgentUserId int NOT NULL,
    DueAt datetime2 NOT NULL,
    Note nvarchar(1000) NULL,
    Done bit NOT NULL,
    DoneAt datetime2 NULL,
    Source nvarchar(10) NOT NULL,
    CallRecordId bigint NULL,
    CreatedAt datetime2 NOT NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CallCentreFollowUps_Agent')
CREATE INDEX IX_CallCentreFollowUps_Agent ON CallCentreFollowUps (AgentUserId, Done, DueAt);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_CallCentreFollowUps_Call')
CREATE UNIQUE INDEX UX_CallCentreFollowUps_Call ON CallCentreFollowUps (CallRecordId) WHERE CallRecordId IS NOT NULL;

IF OBJECT_ID('CallCentreActivities') IS NULL
CREATE TABLE CallCentreActivities (
    Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_CallCentreActivities PRIMARY KEY,
    ClientId int NOT NULL,
    UserId int NULL,
    UserName nvarchar(200) NULL,
    Kind nvarchar(20) NOT NULL,
    Text nvarchar(max) NULL,
    At datetime2 NOT NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CallCentreActivities_Client')
CREATE INDEX IX_CallCentreActivities_Client ON CallCentreActivities (ClientId, At);

IF OBJECT_ID('CatalogueItemImages') IS NULL
CREATE TABLE CatalogueItemImages (
    Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_CatalogueItemImages PRIMARY KEY,
    ItemCode nvarchar(50) NOT NULL,
    Company nvarchar(10) NULL,
    Data varbinary(max) NOT NULL,
    ContentType nvarchar(50) NOT NULL,
    IsMain bit NOT NULL,
    UploadedByUserId int NOT NULL,
    UploadedAt datetime2 NOT NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CatalogueItemImages_Item')
CREATE INDEX IX_CatalogueItemImages_Item ON CatalogueItemImages (ItemCode);

IF OBJECT_ID('CatalogueItemNotes') IS NULL
CREATE TABLE CatalogueItemNotes (
    Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_CatalogueItemNotes PRIMARY KEY,
    ItemCode nvarchar(50) NOT NULL,
    Note nvarchar(2000) NULL,
    UpdatedByUserId int NULL,
    UpdatedAt datetime2 NOT NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_CatalogueItemNotes_Item')
CREATE UNIQUE INDEX UX_CatalogueItemNotes_Item ON CatalogueItemNotes (ItemCode);

IF OBJECT_ID('TrainingItems') IS NULL
CREATE TABLE TrainingItems (
    Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_TrainingItems PRIMARY KEY,
    Title nvarchar(200) NOT NULL,
    Category nvarchar(50) NULL,
    Company nvarchar(10) NULL,
    Kind nvarchar(10) NOT NULL,
    Url nvarchar(1000) NULL,
    FilePath nvarchar(500) NULL,
    FileName nvarchar(200) NULL,
    Description nvarchar(max) NULL,
    Required bit NOT NULL,
    CreatedByUserId int NOT NULL,
    CreatedAt datetime2 NOT NULL
);

IF OBJECT_ID('TrainingCompletions') IS NULL
CREATE TABLE TrainingCompletions (
    Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_TrainingCompletions PRIMARY KEY,
    TrainingItemId int NOT NULL CONSTRAINT FK_TrainingCompletions_Item REFERENCES TrainingItems(Id) ON DELETE CASCADE,
    UserId int NOT NULL,
    CompletedAt datetime2 NOT NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_TrainingCompletions')
CREATE UNIQUE INDEX UX_TrainingCompletions ON TrainingCompletions (TrainingItemId, UserId);

IF OBJECT_ID('KbArticles') IS NULL
CREATE TABLE KbArticles (
    Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_KbArticles PRIMARY KEY,
    Title nvarchar(200) NOT NULL,
    Category nvarchar(50) NULL,
    Company nvarchar(10) NULL,
    Body nvarchar(max) NOT NULL,
    Tags nvarchar(300) NULL,
    KnowledgeBaseDocumentId int NULL,
    UpdatedByUserId int NULL,
    UpdatedByName nvarchar(200) NULL,
    UpdatedAt datetime2 NOT NULL
);

IF OBJECT_ID('EmailSentDailies') IS NULL
CREATE TABLE EmailSentDailies (
    Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_EmailSentDailies PRIMARY KEY,
    UserId int NOT NULL,
    Day date NOT NULL,
    Sent int NOT NULL,
    CountedAt datetime2 NOT NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_EmailSentDailies')
CREATE UNIQUE INDEX UX_EmailSentDailies ON EmailSentDailies (UserId, Day);

IF OBJECT_ID('CallCentreSettings') IS NULL
CREATE TABLE CallCentreSettings (
    [Key] nvarchar(100) NOT NULL CONSTRAINT PK_CallCentreSettings PRIMARY KEY,
    Value nvarchar(2000) NULL
);

IF OBJECT_ID('WhatsAppConversations') IS NULL
CREATE TABLE WhatsAppConversations (
    Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_WhatsAppConversations PRIMARY KEY,
    CustomerNumber nvarchar(30) NOT NULL,
    CustomerName nvarchar(200) NULL,
    ClientId int NULL,
    AssignedUserId int NULL,
    LastMessageAt datetime2 NULL,
    LastInboundAt datetime2 NULL,
    LastPreview nvarchar(300) NULL,
    UnreadCount int NOT NULL,
    Status nvarchar(10) NOT NULL,
    CreatedAt datetime2 NOT NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_WhatsAppConversations_Number')
CREATE UNIQUE INDEX UX_WhatsAppConversations_Number ON WhatsAppConversations (CustomerNumber);

IF OBJECT_ID('WhatsAppMessages') IS NULL
CREATE TABLE WhatsAppMessages (
    Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_WhatsAppMessages PRIMARY KEY,
    ConversationId int NOT NULL CONSTRAINT FK_WhatsAppMessages_Conversation REFERENCES WhatsAppConversations(Id) ON DELETE CASCADE,
    Direction nvarchar(3) NOT NULL,
    WaMessageId nvarchar(200) NULL,
    Type nvarchar(20) NOT NULL,
    Body nvarchar(max) NULL,
    MediaId nvarchar(200) NULL,
    MediaMime nvarchar(100) NULL,
    MediaFileName nvarchar(255) NULL,
    MediaData varbinary(max) NULL,
    Status nvarchar(20) NOT NULL,
    Error nvarchar(500) NULL,
    SentByUserId int NULL,
    SentByName nvarchar(200) NULL,
    At datetime2 NOT NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_WhatsAppMessages_Conversation')
CREATE INDEX IX_WhatsAppMessages_Conversation ON WhatsAppMessages (ConversationId, At);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_WhatsAppMessages_WaId')
CREATE INDEX IX_WhatsAppMessages_WaId ON WhatsAppMessages (WaMessageId);
");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
DROP TABLE IF EXISTS WhatsAppMessages;
DROP TABLE IF EXISTS WhatsAppConversations;
DROP TABLE IF EXISTS CallCentreSettings;
DROP TABLE IF EXISTS EmailSentDailies;
DROP TABLE IF EXISTS KbArticles;
DROP TABLE IF EXISTS TrainingCompletions;
DROP TABLE IF EXISTS TrainingItems;
DROP TABLE IF EXISTS CatalogueItemNotes;
DROP TABLE IF EXISTS CatalogueItemImages;
DROP TABLE IF EXISTS CallCentreActivities;
DROP TABLE IF EXISTS CallCentreFollowUps;
DROP TABLE IF EXISTS CallCentreClientOwnerships;
DROP TABLE IF EXISTS CallCentreClientCodes;
DROP TABLE IF EXISTS CallCentreClients;
DROP TABLE IF EXISTS CallCentreAgents;
IF COL_LENGTH('ImportedInvoices', 'SalesRepCode') IS NOT NULL
    ALTER TABLE ImportedInvoices DROP COLUMN SalesRepCode;
");
        }
    }
}
