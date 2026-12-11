namespace ProjectTracker.API.Services.CallCentre
{
    public record CallLeg(string? CallType, string? CallerNumber, string? CalleeNumber, string? CallStatus, string? AnsweredBy);

    /// <summary>
    /// Who may play a call recording. Only extensions that actually spoke on the call count: the outbound caller, or whoever
    /// answered an inbound leg. Phones in a ring group that only rang do not. Agents play their own calls; supervisors play
    /// calls of agents they supervise; admins play any.
    /// </summary>
    public static class RecordingAccess
    {
        public static HashSet<string> Participants(IEnumerable<CallLeg> legs)
        {
            var set = new HashSet<string>();
            foreach (var l in legs)
            {
                if (l.CallType == "Outbound" && !string.IsNullOrEmpty(l.CallerNumber)) set.Add(l.CallerNumber);
                if (l.CallType == "Inbound" && l.CallStatus == "ANSWERED")
                {
                    if (!string.IsNullOrEmpty(l.AnsweredBy)) set.Add(l.AnsweredBy);
                    else if (!string.IsNullOrEmpty(l.CalleeNumber)) set.Add(l.CalleeNumber);
                }
            }
            return set;
        }

        public static bool CanPlay(bool isAdmin, bool isSupervisor, IEnumerable<string> viewerExtensions, IEnumerable<string> teamExtensions, IReadOnlySet<string> participants)
        {
            if (isAdmin) return true;
            if (viewerExtensions.Any(participants.Contains)) return true;
            return isSupervisor && teamExtensions.Any(participants.Contains);
        }
    }
}
