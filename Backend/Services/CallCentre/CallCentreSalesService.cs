using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.CallCentre;

namespace ProjectTracker.API.Services.CallCentre
{
    /// <summary>
    /// Sales figures for the Call Centre, from ImportedInvoices (the same source and TransactionDate the Sales dashboard uses).
    /// Net = SalesAmount - SalesReturns. Customers are classed with <see cref="CallCentreRules.Classify"/>; a customer
    /// master Type of Government/Private overrides the name rules.
    /// </summary>
    public class CallCentreSalesService
    {
        private readonly ApplicationDbContext _db;
        private Dictionary<string, string?>? _masterTypes;

        public CallCentreSalesService(ApplicationDbContext db) { _db = db; }

        /// <summary>LinkKey(company, code) → CustomerMaster.Type, for explicit Government/Private overrides.</summary>
        public async Task<Dictionary<string, string?>> MasterTypesAsync()
        {
            if (_masterTypes != null) return _masterTypes;
            var rows = await _db.CustomerAliases.AsNoTracking()
                .Where(a => a.Master.Type == "Government" || a.Master.Type == "Private")
                .Select(a => new { a.Company, a.CustomerCode, a.Master.Type }).ToListAsync();
            _masterTypes = new Dictionary<string, string?>();
            foreach (var r in rows) _masterTypes[CallCentreRules.LinkKey(r.Company, r.CustomerCode)] = r.Type;
            return _masterTypes;
        }

        public async Task<CustomerKind> ClassifyAsync(string? company, string? code, string? name)
        {
            var types = await MasterTypesAsync();
            return CallCentreRules.Classify(code, name, types.GetValueOrDefault(CallCentreRules.LinkKey(company, code)));
        }

        public record InvoiceLine(string? Company, string CustomerNumber, string CustomerName, DateTime Date, decimal Net, string? Province, string? Phone, string? Email);

        /// <summary>Invoice lines in [from, to), optionally only for some customer codes (upper-case).</summary>
        public async Task<List<InvoiceLine>> LinesAsync(DateTime from, DateTime to, ICollection<string>? onlyCodes = null)
        {
            var q = _db.ImportedInvoices.AsNoTracking().Where(i => i.TransactionDate >= from && i.TransactionDate < to);
            IQueryable<InvoiceLine> Project(IQueryable<Models.Logistics.ImportedInvoice> src) =>
                src.Select(i => new InvoiceLine(i.SourceCompany, i.CustomerNumber, i.CustomerName, i.TransactionDate,
                                                i.SalesAmount - i.SalesReturns, i.DeliveryProvince, i.ContactPhone, i.ContactEmail));
            if (onlyCodes == null) return await Project(q).ToListAsync();
            return await Batching.InChunksAsync(onlyCodes, chunk => Project(q.Where(i => chunk.Contains(i.CustomerNumber))).ToListAsync());
        }

        public async Task<List<SaleRow>> ToSaleRowsAsync(IEnumerable<InvoiceLine> lines)
        {
            var types = await MasterTypesAsync();
            var kindCache = new Dictionary<string, CustomerKind>();
            var result = new List<SaleRow>();
            foreach (var l in lines)
            {
                var key = CallCentreRules.LinkKey(l.Company, l.CustomerNumber);
                if (!kindCache.TryGetValue(key, out var kind))
                    kindCache[key] = kind = CallCentreRules.Classify(l.CustomerNumber, l.CustomerName, types.GetValueOrDefault(key));
                result.Add(new SaleRow(l.Company, l.CustomerNumber, l.Date, l.Net, kind));
            }
            return result;
        }

        /// <summary>Linked (not pending/rejected) ERP codes with their client's ownership history, keyed by LinkKey.</summary>
        public async Task<Dictionary<string, CodeLink>> LinksAsync(ICollection<int>? clientIds = null)
        {
            var codesQ = _db.CallCentreClientCodes.AsNoTracking().Where(c => c.Status == CodeStatuses.Linked);
            var codes = clientIds == null ? await codesQ.ToListAsync()
                : await Batching.InChunksAsync(clientIds, chunk => codesQ.Where(c => chunk.Contains(c.ClientId)).ToListAsync());
            var ids = codes.Select(c => c.ClientId).Distinct().ToList();
            var owners = await Batching.InChunksAsync(ids, chunk => _db.CallCentreClientOwnerships.AsNoTracking().Where(o => chunk.Contains(o.ClientId)).ToListAsync());
            var byClient = owners.GroupBy(o => o.ClientId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<OwnershipPeriod>)g.OrderBy(o => o.From).Select(o => new OwnershipPeriod(o.AgentUserId, o.From, o.To)).ToList());
            var links = new Dictionary<string, CodeLink>();
            foreach (var c in codes)
                links[CallCentreRules.LinkKey(c.Company, c.ErpCode)] =
                    new CodeLink(c.ClientId, c.CreditFrom, byClient.GetValueOrDefault(c.ClientId, Array.Empty<OwnershipPeriod>()));
            return links;
        }

        /// <summary>Private sales in [from, to) credited to agents through their clients' linked codes.</summary>
        public async Task<List<CreditedSale>> CreditedAsync(DateTime from, DateTime to, ICollection<int>? clientIds = null)
        {
            var links = await LinksAsync(clientIds);
            if (links.Count == 0) return new List<CreditedSale>();
            var codes = links.Keys.Select(k => k[(k.IndexOf('|') + 1)..]).Distinct().ToList();
            var lines = await LinesAsync(from, to, codes);
            return CallCentreRules.Attribute(await ToSaleRowsAsync(lines), links).ToList();
        }

        public async Task<Dictionary<int, decimal>> NetPrivateSalesByAgentAsync(DateTime from, DateTime to, IReadOnlyCollection<int>? agentIds = null)
        {
            var credited = await CreditedAsync(from, to);
            return credited.Where(c => agentIds == null || agentIds.Contains(c.AgentUserId))
                           .GroupBy(c => c.AgentUserId).ToDictionary(g => g.Key, g => g.Sum(c => c.Sale.Net));
        }

        public async Task<Dictionary<int, decimal>> NetSalesByClientAsync(DateTime from, DateTime to, ICollection<int> clientIds)
        {
            var credited = await CreditedAsync(from, to, clientIds);
            return credited.GroupBy(c => c.ClientId).ToDictionary(g => g.Key, g => g.Sum(c => c.Sale.Net));
        }

        /// <summary>True when this code had private sales in the last 12 months (claiming it then needs a supervisor).</summary>
        public async Task<bool> HasRecentPrivateSalesAsync(string company, string code)
        {
            var since = CallCentreAccess.NowSast.AddMonths(-12);
            var canon = CallCentreRules.CanonicalCompany(company);
            var lines = await _db.ImportedInvoices.AsNoTracking()
                .Where(i => i.CustomerNumber == code && i.TransactionDate >= since)
                .Select(i => new { i.SourceCompany, i.CustomerNumber, i.CustomerName, i.SalesAmount }).ToListAsync();
            foreach (var l in lines.Where(l => CallCentreRules.CanonicalCompany(l.SourceCompany) == canon && l.SalesAmount != 0))
                if (await ClassifyAsync(l.SourceCompany, l.CustomerNumber, l.CustomerName) == CustomerKind.Private) return true;
            return false;
        }
    }
}
