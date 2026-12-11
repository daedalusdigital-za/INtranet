using ProjectTracker.API.Services.CallCentre;
using Xunit;

namespace CallCentre.Tests;

public class RecordingAccessTests
{
    private static CallLeg Leg(string type, string caller, string callee, string status, string? answeredBy = null) => new(type, caller, callee, status, answeredBy);

    [Fact]
    public void Outbound_caller_took_part()
        => Assert.Contains("201", RecordingAccess.Participants(new[] { Leg("Outbound", "201", "0821234567", "ANSWERED") }));

    [Fact]
    public void Ring_group_phone_that_only_rang_did_not_take_part()
    {
        var legs = new[]
        {
            Leg("Inbound", "0821234567", "201", "NO ANSWER"),
            Leg("Inbound", "0821234567", "202", "ANSWERED", answeredBy: "202"),
        };
        var p = RecordingAccess.Participants(legs);
        Assert.DoesNotContain("201", p);
        Assert.Contains("202", p);
    }

    [Fact]
    public void Answered_inbound_without_answeredBy_uses_callee()
        => Assert.Contains("203", RecordingAccess.Participants(new[] { Leg("Inbound", "0821234567", "203", "ANSWERED") }));

    [Fact]
    public void Agent_plays_only_own_call_supervisor_only_team_calls()
    {
        var parts = new HashSet<string> { "202" };
        Assert.True(RecordingAccess.CanPlay(isAdmin: false, isSupervisor: false, viewerExtensions: new[] { "202" }, teamExtensions: Array.Empty<string>(), parts));
        Assert.False(RecordingAccess.CanPlay(false, false, new[] { "201" }, Array.Empty<string>(), parts));
        Assert.True(RecordingAccess.CanPlay(false, true, Array.Empty<string>(), new[] { "202", "204" }, parts));
        Assert.False(RecordingAccess.CanPlay(false, true, Array.Empty<string>(), new[] { "204" }, parts)); // e.g. an HR call
        Assert.True(RecordingAccess.CanPlay(true, true, Array.Empty<string>(), Array.Empty<string>(), parts));
    }
}

public class ApprovalRuleTests
{
    [Fact]
    public void Supervisor_cannot_approve_own_claim_or_own_client()
    {
        Assert.False(ClientAccess.CanApprove(viewerId: 5, isAdmin: false, requestedBy: 5, ownerUserId: 9));
        Assert.False(ClientAccess.CanApprove(5, false, 9, 5));
        Assert.True(ClientAccess.CanApprove(5, false, 9, 9));
        Assert.True(ClientAccess.CanApprove(5, true, 5, 5));
    }
}

public class LateRuleTests
{
    [Fact]
    public void Late_rule_matches_HR_attendance_page_0730()
        => Assert.Equal(new TimeOnly(7, 30), CallCentrePeopleService.WorkStart);
}

public class ChunkingTests
{
    [Fact]
    public async Task InChunks_splits_large_lists_and_merges_results()
    {
        var sizes = new List<int>();
        var keys = Enumerable.Range(1, 2500).ToList();
        var result = await Batching.InChunksAsync(keys, chunk => { sizes.Add(chunk.Length); return Task.FromResult(chunk.Select(k => k * 2).ToList()); }, 1000);
        Assert.Equal(new[] { 1000, 1000, 500 }, sizes);
        Assert.Equal(2500, result.Count);
        Assert.Equal(5000, result[^1]);
    }

    [Fact]
    public async Task InChunks_with_no_keys_runs_no_query()
    {
        var calls = 0;
        var r = await Batching.InChunksAsync(new List<int>(), c => { calls++; return Task.FromResult(new List<int>()); });
        Assert.Empty(r); Assert.Equal(0, calls);
    }
}

public class SuggestionMatcherTests
{
    [Fact]
    public void Matches_on_phone_email_and_similar_name_only()
    {
        var clients = new[]
        {
            new SuggestClient(1, "Sunrise Pharmacy", "27821234567", null, null),
            new SuggestClient(2, "Dr Patel Practice", null, null, "patel@doc.co.za"),
            new SuggestClient(3, "Moyo Medical Centre", null, null, null),
        };
        var m = new SuggestionMatcher(clients);
        Assert.Equal(new[] { (1, "same phone") }, m.Match("SOMETHING ELSE", "082 123 4567", null));
        Assert.Equal(new[] { (2, "same email") }, m.Match("X", null, " PATEL@doc.co.za "));
        Assert.Equal(new[] { (3, "similar name") }, m.Match("MOYO MEDICAL CENTRE (PTY) LTD", null, null));
        Assert.Empty(m.Match("UNRELATED TRADERS", "0110000000", "a@b.c"));
    }
}
