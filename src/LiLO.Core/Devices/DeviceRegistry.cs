using LiLO.Core.Persistence;
using LiLO.Core.Protocol;

namespace LiLO.Core.Devices;

/// <summary>Selects lamps by id and/or group.</summary>
public sealed record DeviceTarget
{
    public IReadOnlyList<string> DeviceIds { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> GroupIds { get; init; } = Array.Empty<string>();
}

public interface IDeviceRegistry
{
    IReadOnlyList<DeviceInfo> Devices { get; }
    IReadOnlyList<DeviceGroup> Groups { get; }
    Task AddOrUpdateAsync(DeviceInfo device, CancellationToken ct = default);
    Task RemoveAsync(string deviceId, CancellationToken ct = default);
    Task SaveGroupAsync(DeviceGroup group, CancellationToken ct = default);
    Task RemoveGroupAsync(string groupId, CancellationToken ct = default);
    /// <summary>Drops cached live connections so changed hosts or removed devices are picked up (after an import).</summary>
    Task ResetConnectionsAsync();
    ILightDevice? GetDevice(string deviceId);
    IReadOnlyList<ILightDevice> Resolve(DeviceTarget target);
}

public delegate ILightDevice LightDeviceFactory(DeviceInfo info);

/// <summary>Device/group CRUD on top of the shared configuration plus a cache of live device connections.</summary>
public sealed class DeviceRegistry : IDeviceRegistry
{
    private readonly ConfigurationContext _config;
    private readonly LightDeviceFactory _factory;
    private readonly object _gate = new();
    private readonly Dictionary<string, ILightDevice> _live = new();

    public DeviceRegistry(ConfigurationContext config, LightDeviceFactory factory)
    {
        _config = config;
        _factory = factory;
    }

    public IReadOnlyList<DeviceInfo> Devices => _config.Current.Devices;
    public IReadOnlyList<DeviceGroup> Groups => _config.Current.Groups;

    public async Task AddOrUpdateAsync(DeviceInfo device, CancellationToken ct = default)
    {
        await _config.UpdateAsync(c =>
        {
            var i = c.Devices.FindIndex(d => d.Id == device.Id);
            if (i >= 0) c.Devices[i] = device; else c.Devices.Add(device);
        }, ct).ConfigureAwait(false);
        await DropLiveAsync(device.Id).ConfigureAwait(false);
    }

    public async Task RemoveAsync(string deviceId, CancellationToken ct = default)
    {
        await _config.UpdateAsync(c =>
        {
            c.Devices.RemoveAll(d => d.Id == deviceId);
            for (var i = 0; i < c.Groups.Count; i++)
            {
                var g = c.Groups[i];
                if (g.DeviceIds.Contains(deviceId))
                    c.Groups[i] = g with { DeviceIds = g.DeviceIds.Where(x => x != deviceId).ToList() };
            }
        }, ct).ConfigureAwait(false);
        await DropLiveAsync(deviceId).ConfigureAwait(false);
    }

    public Task SaveGroupAsync(DeviceGroup group, CancellationToken ct = default) =>
        _config.UpdateAsync(c =>
        {
            var i = c.Groups.FindIndex(g => g.Id == group.Id);
            if (i >= 0) c.Groups[i] = group; else c.Groups.Add(group);
        }, ct);

    public Task RemoveGroupAsync(string groupId, CancellationToken ct = default) =>
        _config.UpdateAsync(c => c.Groups.RemoveAll(g => g.Id == groupId), ct);

    public ILightDevice? GetDevice(string deviceId)
    {
        lock (_gate)
        {
            if (_live.TryGetValue(deviceId, out var live)) return live;
            var info = _config.Current.Devices.FirstOrDefault(d => d.Id == deviceId);
            return info is null ? null : _live[deviceId] = _factory(info);
        }
    }

    public IReadOnlyList<ILightDevice> Resolve(DeviceTarget target)
    {
        var cfg = _config.Current;
        return target.DeviceIds
            .Concat(cfg.Groups.Where(g => target.GroupIds.Contains(g.Id)).SelectMany(g => g.DeviceIds))
            .Distinct()
            .Select(GetDevice)
            .OfType<ILightDevice>()
            .ToList();
    }

    private async Task DropLiveAsync(string id)
    {
        ILightDevice? stale;
        lock (_gate) _live.Remove(id, out stale);
        if (stale is not null) await stale.DisposeAsync().ConfigureAwait(false);
    }

    public async Task ResetConnectionsAsync()
    {
        List<ILightDevice> stale;
        lock (_gate)
        {
            stale = _live.Values.ToList();
            _live.Clear();
        }
        foreach (var d in stale) await d.DisposeAsync().ConfigureAwait(false);
    }

    public static LightDeviceFactory DefaultFactory(YeelightConnectionOptions? options = null, GoveeLanClient? govee = null)
    {
        govee ??= new GoveeLanClient();
        return info => info.Manufacturer switch
        {
            "Yeelight" => new YeelightDevice(info, new YeelightConnection(info.Host, info.Port, options)),
            "Govee" => new GoveeDevice(info, govee),
            _ => throw new NotSupportedException($"Unbekannter Gerätehersteller: {info.Manufacturer}"),
        };
    }
}
