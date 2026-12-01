namespace LiLO.App.ViewModels;

public enum LayerKind { Animation, Sync }

/// <summary>
/// One light mode on the layer stack. Stop pauses it; Start (re)starts it with the settings it was created with.
/// </summary>
public sealed record LightLayer(LayerKind Kind, string Name, Func<Task> Start, Func<Task> Stop);

/// <summary>
/// Priority stack for the light modes started from the UI. The top layer is active; a new mode pauses the one
/// below, and when the top layer stops, the layer underneath starts again automatically.
/// </summary>
public sealed partial class MainViewModel
{
    private readonly List<LightLayer> _layers = new();

    private LightLayer? TopLayer(LayerKind kind) => _layers.LastOrDefault(l => l.Kind == kind);

    private async Task PushLayerAsync(LightLayer layer)
    {
        if (_layers.Count > 0) await _layers[^1].Stop();
        _layers.Add(layer);
        try { await layer.Start(); }
        catch
        {
            _layers.Remove(layer);
            if (_layers.Count > 0) await _layers[^1].Start();
            throw;
        }
    }

    /// <summary>Removes a mode. Removing the active one resumes the mode underneath; a paused one is just dropped.</summary>
    private async Task PopLayerAsync(LightLayer layer)
    {
        var index = _layers.IndexOf(layer);
        if (index < 0) return;
        var wasTop = index == _layers.Count - 1;
        if (wasTop) await layer.Stop();
        _layers.RemoveAt(index);
        if (wasTop && _layers.Count > 0) await _layers[^1].Start();
    }
}
