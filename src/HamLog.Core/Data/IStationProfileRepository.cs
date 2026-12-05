using HamLog.Core.Models;

namespace HamLog.Core.Data;

public interface IStationProfileRepository
{
    Task<IReadOnlyList<StationProfile>> GetAllAsync(CancellationToken cancellationToken = default);

    Task<StationProfile?> GetAsync(long id, CancellationToken cancellationToken = default);

    Task<StationProfile?> GetDefaultAsync(CancellationToken cancellationToken = default);

    Task<long> AddAsync(StationProfile profile, CancellationToken cancellationToken = default);

    Task UpdateAsync(StationProfile profile, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default);

    Task SetDefaultAsync(long id, CancellationToken cancellationToken = default);

    Task<Dictionary<string, int>> GetQsoCountsByCallsignAsync(CancellationToken cancellationToken = default);

    Task<Dictionary<long, int>> GetQsoCountsByProfileIdAsync(CancellationToken cancellationToken = default);
}
