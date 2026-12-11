using System.ComponentModel.DataAnnotations;

namespace ProjectTracker.API.Models.Welly
{
    /// <summary>
    /// Shadow watches how chosen staff use the intranet — which pages they open and which buttons, fields and tabs
    /// they use — so Welly can group the steps into tasks, name them, and later build a flow or recorded task that an
    /// agent runs overnight or on a trigger. It is turned on per person by an admin (<see cref="ShadowSubject"/>);
    /// typed values are never captured, only the controls touched. Raw events are kept briefly, then only the grouped
    /// segments remain.
    /// </summary>
    public class ShadowSubject
    {
        /// <summary>The user being shadowed (their intranet user id).</summary>
        [Key] public int UserId { get; set; }
        public bool Enabled { get; set; } = true;
        [MaxLength(300)] public string? Note { get; set; }
        public int AddedByUserId { get; set; }
        [MaxLength(150)] public string? AddedByName { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAt { get; set; }
        /// <summary>Capture is paused without forgetting the person was chosen.</summary>
        public DateTime? LastEventAt { get; set; }
    }

    /// <summary>One thing a shadowed person did: opened a page, or used a control. No typed value is ever stored.</summary>
    public class ShadowEvent
    {
        public long Id { get; set; }
        public int UserId { get; set; }
        [MaxLength(150)] public string? UserName { get; set; }
        /// <summary>One browser tab/visit, so a run of steps stays together.</summary>
        [MaxLength(40)] public string SessionKey { get; set; } = string.Empty;
        public int Seq { get; set; }
        /// <summary>navigate | click | fill | select | check (the recorder's kinds, minus the value).</summary>
        [MaxLength(12)] public string Kind { get; set; } = string.Empty;
        [MaxLength(200)] public string Label { get; set; } = string.Empty;
        [MaxLength(200)] public string? Route { get; set; }
        /// <summary>Module key the route belongs to (logistics, finance, …), for grouping.</summary>
        [MaxLength(40)] public string? Module { get; set; }
        /// <summary>The control's fixed name or a stable clue, so a step can be rebuilt. No values.</summary>
        [MaxLength(300)] public string? TargetJson { get; set; }
        public DateTime At { get; set; } = DateTime.UtcNow;
        /// <summary>Set once Welly groups this event into a segment.</summary>
        public long? SegmentId { get; set; }
    }

    /// <summary>
    /// A run of steps Welly grouped and named — a candidate task, such as "Finance · Approve a payment". An admin can
    /// rename it, set it aside, or turn it into a recorded task Welly can walk through or an agent can run.
    /// </summary>
    public class ShadowSegment
    {
        public long Id { get; set; }
        public int UserId { get; set; }
        [MaxLength(150)] public string? UserName { get; set; }
        [MaxLength(40)] public string SessionKey { get; set; } = string.Empty;
        [MaxLength(150)] public string Title { get; set; } = string.Empty;
        /// <summary>What kind of task it is: create | approve | upload | send | export | edit | delete | lookup | other.</summary>
        [MaxLength(20)] public string Category { get; set; } = "other";
        [MaxLength(40)] public string? Module { get; set; }
        /// <summary>The steps, in the recorded-task step shape, so "make a task" is a copy.</summary>
        public string StepsJson { get; set; } = "[]";
        public int StepCount { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime EndedAt { get; set; }
        /// <summary>new | kept | dismissed | made_task | suggested (Welly: a real workflow) | skipped (Welly: not a
        /// workflow) | merged (Welly: a repeat of another suggested task).</summary>
        [MaxLength(12)] public string Status { get; set; } = "new";
        /// <summary>Welly's analysis (Analyse button): workflow matched, why, steps to keep, the task it repeats. Raw steps stay untouched.</summary>
        public string? WellyJson { get; set; }
        public int? RecordedTaskId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAt { get; set; }
        public int? UpdatedByUserId { get; set; }
    }
}
