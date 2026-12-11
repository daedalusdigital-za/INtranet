namespace ProjectTracker.API.Services.CallCentre
{
    /// <summary>
    /// SQL Server allows about 2100 parameters per query and EF Core sends each value of a list.Contains() as one,
    /// so lookups over lists that can grow (every linked code, a supervisor's whole client list) run in batches.
    /// </summary>
    public static class Batching
    {
        public static async Task<List<T>> InChunksAsync<TKey, T>(IEnumerable<TKey> keys, Func<TKey[], Task<List<T>>> query, int size = 1000)
        {
            var result = new List<T>();
            foreach (var chunk in keys.Distinct().Chunk(size)) result.AddRange(await query(chunk));
            return result;
        }
    }
}
