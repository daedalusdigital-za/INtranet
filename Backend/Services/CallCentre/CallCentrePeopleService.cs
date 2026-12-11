using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;

namespace ProjectTracker.API.Services.CallCentre
{
    public record AttendanceDay(DateTime Date, TimeOnly? In, TimeOnly? Out, bool Late, string? Status);
    public record LeaveRow(int LeaveRequestId, int? UserId, string? EmployeeName, string? LeaveType, DateTime StartDate, DateTime EndDate,
                           decimal DaysRequested, string? Status);

    /// <summary>
    /// Agents' clock-ins (the clocking device's "attendance" table, through Users.LinkedEmpId) and leave (LeaveRequests).
    /// Late = clocked in after the Call Centre's "late after" time (setting, default 08:00).
    /// </summary>
    public class CallCentrePeopleService
    {
        private readonly ApplicationDbContext _db;
        public CallCentrePeopleService(ApplicationDbContext db) { _db = db; }

        /// <summary>UserId → EmpId for users linked to the clock.</summary>
        public async Task<Dictionary<int, string>> EmpIdsAsync(IEnumerable<int> userIds)
        {
            var ids = userIds.Distinct().ToList();
            return await _db.Users.AsNoTracking().Where(u => ids.Contains(u.UserId) && u.LinkedEmpId != null && u.LinkedEmpId != "")
                .ToDictionaryAsync(u => u.UserId, u => u.LinkedEmpId!);
        }

        /// <summary>Attendance days per user in [from, to] (dates).</summary>
        public async Task<Dictionary<int, List<AttendanceDay>>> AttendanceAsync(IEnumerable<int> userIds, DateTime from, DateTime to, TimeOnly lateAfter)
        {
            var emp = await EmpIdsAsync(userIds);
            var empIds = emp.Values.Distinct().ToList();
            var rows = await _db.AttendanceRecords.AsNoTracking()
                .Where(a => empIds.Contains(a.EmpID) && a.Date != null && a.Date >= from.Date && a.Date <= to.Date)
                .Select(a => new { a.EmpID, a.Date, a.TimeIn, a.TimeOut, a.Status }).ToListAsync();
            var result = new Dictionary<int, List<AttendanceDay>>();
            foreach (var (userId, empId) in emp)
                result[userId] = rows.Where(r => r.EmpID == empId)
                    .GroupBy(r => r.Date!.Value.Date)
                    .Select(g =>
                    {
                        var tin = g.Where(r => r.TimeIn != null).Select(r => r.TimeIn).Min();
                        var tout = g.Where(r => r.TimeOut != null).Select(r => r.TimeOut).Max();
                        return new AttendanceDay(g.Key, tin, tout, tin != null && tin > lateAfter, g.First().Status);
                    })
                    .OrderBy(d => d.Date).ToList();
            return result;
        }

        /// <summary>Approved and pending leave overlapping [from, to] for these users.</summary>
        public async Task<List<LeaveRow>> LeaveAsync(IEnumerable<int> userIds, DateTime from, DateTime to)
        {
            var ids = userIds.Distinct().ToHashSet();
            var f = from.Date; var t = to.Date;
            var rows = await _db.Database.SqlQuery<LeaveRow>($@"
                SELECT LeaveRequestId, UserId, EmployeeName, LeaveType, StartDate, EndDate, CAST(DaysRequested AS decimal(9,2)) AS DaysRequested, Status
                FROM LeaveRequests
                WHERE StartDate <= {t} AND EndDate >= {f} AND Status IN ('Approved', 'Pending')").ToListAsync();
            return rows.Where(r => r.UserId is int u && ids.Contains(u)).OrderBy(r => r.StartDate).ToList();
        }

        /// <summary>Work starts 07:30; clocking in after that is late — the same rule as the HR attendance page (AttendanceController).</summary>
        public static readonly TimeOnly WorkStart = new(7, 30);
    }
}
