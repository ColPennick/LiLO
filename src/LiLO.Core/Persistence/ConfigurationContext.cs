namespace LiLO.Core.Persistence;

/// <summary>Single in-memory owner of the configuration; all modules mutate it through here so saves never clobber each other.</summary>
public sealed class ConfigurationContext
{
    private readonly IConfigurationStore _store;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private AppConfiguration _current = new();

    public ConfigurationContext(IConfigurationStore store) => _store = store;

    public event Action? Changed;

    public AppConfiguration Current => _current;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { _current = await _store.LoadAsync(ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
        Changed?.Invoke();
    }

    public async Task UpdateAsync(Action<AppConfiguration> mutate, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Copy-on-write: readers holding the previous snapshot never see a half-applied change.
            var next = _current with
            {
                Devices = new(_current.Devices),
                Groups = new(_current.Groups),
                Scenes = new(_current.Scenes),
                ScheduleRules = new(_current.ScheduleRules),
                TriggerRules = new(_current.TriggerRules),
                UserPresets = new(_current.UserPresets),
                Flows = new(_current.Flows),
                Gauges = new(_current.Gauges),
                SyncProfiles = new(_current.SyncProfiles),
            };
            mutate(next);
            await _store.SaveAsync(next, ct).ConfigureAwait(false);
            _current = next;
        }
        finally { _gate.Release(); }
        Changed?.Invoke();
    }

    /// <summary>Replaces the whole configuration (import) and persists it.</summary>
    public async Task ReplaceAsync(AppConfiguration configuration, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _store.SaveAsync(configuration, ct).ConfigureAwait(false);
            _current = configuration;
        }
        finally { _gate.Release(); }
        Changed?.Invoke();
    }
}
