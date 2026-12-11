using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTracker.API.Data;

#nullable disable

namespace ProjectTracker.API.Migrations
{
    /// <summary>
    /// AI workers: a registry of named language models (local boxes, Claude), which model does which task,
    /// and a queue of background jobs the night worker drains inside its time window.
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261209180000_AiWorkers")]
    public partial class AiWorkers : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF OBJECT_ID('AiModels','U') IS NULL
BEGIN
    CREATE TABLE AiModels (
        Id int IDENTITY(1,1) PRIMARY KEY,
        Name nvarchar(80) NOT NULL,
        Provider nvarchar(20) NOT NULL,
        BaseUrl nvarchar(300) NOT NULL DEFAULT(''),
        ModelId nvarchar(120) NOT NULL,
        ApiKeyEncrypted nvarchar(500) NULL,
        Roles nvarchar(80) NOT NULL DEFAULT('worker'),
        [Window] nvarchar(20) NULL,
        MaxParallel int NOT NULL DEFAULT(1),
        ContextTokens int NOT NULL DEFAULT(8192),
        MaxOutputTokens int NOT NULL DEFAULT(2048),
        TimeoutSeconds int NOT NULL DEFAULT(600),
        IsEnabled bit NOT NULL DEFAULT(1),
        IsBuiltIn bit NOT NULL DEFAULT(0),
        Notes nvarchar(500) NULL,
        LastCheckedAt datetime2 NULL,
        LastCheckOk bit NULL,
        LastCheckMessage nvarchar(300) NULL,
        LastLatencyMs int NULL,
        LastTokensPerSecond float NULL,
        CreatedAt datetime2 NOT NULL DEFAULT(SYSUTCDATETIME()),
        UpdatedAt datetime2 NOT NULL DEFAULT(SYSUTCDATETIME()),
        UpdatedBy nvarchar(120) NULL
    );
    CREATE UNIQUE INDEX IX_AiModels_Name ON AiModels(Name);
END;

IF OBJECT_ID('AiTaskAssignments','U') IS NULL
BEGIN
    CREATE TABLE AiTaskAssignments (
        Id int IDENTITY(1,1) PRIMARY KEY,
        TaskKey nvarchar(80) NOT NULL,
        ModelId int NULL,
        FallbackModelId int NULL,
        RunOvernight bit NOT NULL DEFAULT(0),
        IsEnabled bit NOT NULL DEFAULT(1),
        UpdatedAt datetime2 NOT NULL DEFAULT(SYSUTCDATETIME()),
        UpdatedBy nvarchar(120) NULL,
        CONSTRAINT FK_AiTaskAssignments_AiModels_ModelId FOREIGN KEY (ModelId) REFERENCES AiModels(Id) ON DELETE SET NULL,
        CONSTRAINT FK_AiTaskAssignments_AiModels_FallbackModelId FOREIGN KEY (FallbackModelId) REFERENCES AiModels(Id)
    );
    CREATE UNIQUE INDEX IX_AiTaskAssignments_TaskKey ON AiTaskAssignments(TaskKey);
END;

IF OBJECT_ID('AiJobs','U') IS NULL
BEGIN
    CREATE TABLE AiJobs (
        Id int IDENTITY(1,1) PRIMARY KEY,
        TaskKey nvarchar(80) NOT NULL,
        Title nvarchar(200) NOT NULL,
        Status nvarchar(20) NOT NULL DEFAULT('queued'),
        [When] nvarchar(20) NOT NULL DEFAULT('overnight'),
        Priority int NOT NULL DEFAULT(5),
        Prompt nvarchar(max) NOT NULL DEFAULT(''),
        SystemPrompt nvarchar(max) NULL,
        InputJson nvarchar(max) NULL,
        FieldsJson nvarchar(max) NULL,
        ModelId int NULL,
        RanOnModelId int NULL,
        RanOnModelName nvarchar(80) NULL,
        ResultText nvarchar(max) NULL,
        ResultJson nvarchar(max) NULL,
        Summary nvarchar(300) NULL,
        Error nvarchar(1000) NULL,
        Attempts int NOT NULL DEFAULT(0),
        PromptTokens int NULL,
        CompletionTokens int NULL,
        DurationMs int NULL,
        Source nvarchar(40) NOT NULL DEFAULT('api'),
        FlowRunId int NULL,
        FlowStepId nvarchar(60) NULL,
        EntityType nvarchar(60) NULL,
        EntityKey nvarchar(120) NULL,
        Department nvarchar(80) NULL,
        RequestedByUserId int NULL,
        RequestedByName nvarchar(120) NULL,
        NotifyUserId int NULL,
        CompletionEvent nvarchar(60) NULL,
        CreatedAt datetime2 NOT NULL DEFAULT(SYSUTCDATETIME()),
        NotBefore datetime2 NULL,
        StartedAt datetime2 NULL,
        FinishedAt datetime2 NULL,
        Acknowledged bit NOT NULL DEFAULT(0),
        CONSTRAINT FK_AiJobs_AiModels_ModelId FOREIGN KEY (ModelId) REFERENCES AiModels(Id) ON DELETE SET NULL
    );
    CREATE INDEX IX_AiJobs_Status_Priority_CreatedAt ON AiJobs(Status, Priority, CreatedAt);
    CREATE INDEX IX_AiJobs_TaskKey ON AiJobs(TaskKey);
    CREATE INDEX IX_AiJobs_FinishedAt ON AiJobs(FinishedAt);
END;
");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE IF EXISTS AiJobs; DROP TABLE IF EXISTS AiTaskAssignments; DROP TABLE IF EXISTS AiModels;");
        }
    }
}
