using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Services.CallCentre;

namespace ProjectTracker.API.Controllers.CallCentre
{
    /// <summary>Call Centre attendance (clocking device) and leave for the agents the viewer may see.</summary>
    [ApiController]
    [Route("api/call-centre")]
    [Authorize]
    [RequireModule("call_centre")]
    public class CallCentrePeopleController : ControllerBase
    {
        private readonly CallCentreAccess _access;
        private readonly CallCentrePeopleService _people;

        public CallCentrePeopleController(CallCentreAccess access, CallCentrePeopleService people) { _access = access; _people = people; }

        /// <summary>Today's board plus every day of the month (yyyy-MM, default this month) per agent.</summary>
        [HttpGet("attendance")]
        public async Task<ActionResult> Attendance([FromQuery] string? month, [FromQuery] int? agentId)
        {
            var v = await _access.ForAsync(User);
            var ids = await _access.VisibleAgentIdsAsync(v, agentId);
            var now = CallCentreAccess.NowSast; var today = now.Date;
            var start = DateTime.TryParseExact(month + "-01", "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var m) ? m : new DateTime(now.Year, now.Month, 1);
            var end = start.AddMonths(1).AddDays(-1);
            var settings = await _access.SettingsAsync();
            var lateAfter = CallCentrePeopleService.ParseLateAfter(settings.LateAfter);

            var days = await _people.AttendanceAsync(ids, start, end > today ? today : end, lateAfter);
            var todays = await _people.AttendanceAsync(ids, today, today, lateAfter);
            var emp = await _people.EmpIdsAsync(ids);
            var leave = await _people.LeaveAsync(ids, start, end);
            var names = await _access.UserNamesAsync(ids);
            var workdays = Enumerable.Range(0, (Math.Min(end.Ticks, today.Ticks) >= start.Ticks ? ((end > today ? today : end) - start).Days + 1 : 0))
                .Select(i => start.AddDays(i)).Count(d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday));

            var agents = ids.Select(id =>
            {
                var t = todays.GetValueOrDefault(id)?.FirstOrDefault();
                var lvToday = leave.FirstOrDefault(l => l.UserId == id && l.StartDate <= today && l.EndDate >= today && l.Status == "Approved");
                var mine = days.GetValueOrDefault(id, new List<AttendanceDay>());
                string state = !emp.ContainsKey(id) ? "not-linked" : lvToday != null ? "leave" : t?.In == null ? (now.TimeOfDay > lateAfter.ToTimeSpan() ? "absent" : "not-yet") : t.Late ? "late" : "in";
                return new
                {
                    userId = id, name = names.GetValueOrDefault(id, $"User {id}"), state,
                    clockIn = t?.In?.ToString("HH:mm"), clockOut = t?.Out?.ToString("HH:mm"), leaveType = lvToday?.LeaveType,
                    presentDays = mine.Count(d => d.In != null), lateDays = mine.Count(d => d.Late), workdays,
                    days = mine.Select(d => new { date = d.Date, @in = d.In?.ToString("HH:mm"), @out = d.Out?.ToString("HH:mm"), d.Late }),
                };
            }).OrderBy(a => a.name).ToList();

            return Ok(new
            {
                month = start.ToString("yyyy-MM"), lateAfter = lateAfter.ToString("HH:mm"),
                counts = new
                {
                    @in = agents.Count(a => a.state == "in"), late = agents.Count(a => a.state == "late"), absent = agents.Count(a => a.state == "absent"),
                    leave = agents.Count(a => a.state == "leave"), notYet = agents.Count(a => a.state == "not-yet"), notLinked = agents.Count(a => a.state == "not-linked"),
                },
                agents,
                leave = leave.Select(l => new { l.LeaveRequestId, l.UserId, name = names.GetValueOrDefault(l.UserId ?? 0, l.EmployeeName ?? ""), l.LeaveType, l.StartDate, l.EndDate, l.DaysRequested, l.Status }),
            });
        }

        /// <summary>Approved and pending leave from today onward (default 60 days).</summary>
        [HttpGet("leave")]
        public async Task<ActionResult> Leave([FromQuery] DateTime? from, [FromQuery] DateTime? to)
        {
            var v = await _access.ForAsync(User);
            var ids = await _access.VisibleAgentIdsAsync(v, null);
            var f = (from ?? CallCentreAccess.NowSast).Date; var t = (to ?? f.AddDays(60)).Date;
            var rows = await _people.LeaveAsync(ids, f, t);
            var names = await _access.UserNamesAsync(ids);
            return Ok(rows.Select(l => new { l.LeaveRequestId, l.UserId, name = names.GetValueOrDefault(l.UserId ?? 0, l.EmployeeName ?? ""), l.LeaveType, l.StartDate, l.EndDate, l.DaysRequested, l.Status }));
        }
    }
}
