namespace AppBureau.Display;

/// <summary>
/// Canal DDC/CI vers un écran externe (luminosité, contraste…).
/// Le bus est lent (~50 ms par échange) : tout passe par un fil de fond, un échange à la fois.
/// Pendant qu'on glisse un curseur, seule la dernière valeur demandée est envoyée.
/// </summary>
public sealed class DdcMonitor : IDisposable
{
    private readonly IntPtr _handle;
    private readonly SemaphoreSlim _bus = new(1, 1);
    private readonly Dictionary<byte, uint> _pending = new();
    private readonly object _lock = new();
    private bool _writing;
    private bool _disposed;

    internal DdcMonitor(IntPtr handle) => _handle = handle;

    /// <summary>Lit un code VCP. Null si l'écran ne répond pas (DDC/CI désactivé ou non géré).</summary>
    public Task<(uint Current, uint Maximum)?> ReadAsync(byte code) => Task.Run(async () =>
    {
        await _bus.WaitAsync();
        try
        {
            if (_disposed)
                return ((uint, uint)?)null;
            // Certains écrans ratent le premier échange : un second essai suffit souvent.
            for (var attempt = 0; attempt < 2; attempt++)
            {
                if (DisplayNative.GetVCPFeatureAndVCPFeatureReply(_handle, code, IntPtr.Zero, out var current, out var maximum) && maximum > 0)
                    return (current, maximum);
            }
            return null;
        }
        finally
        {
            _bus.Release();
        }
    });

    /// <summary>Demande une valeur ; les demandes rapprochées sont fusionnées.</summary>
    public void Write(byte code, uint value)
    {
        lock (_lock)
        {
            _pending[code] = value;
            if (_writing)
                return;
            _writing = true;
        }
        _ = Task.Run(DrainAsync);
    }

    private async Task DrainAsync()
    {
        while (true)
        {
            byte code;
            uint value;
            lock (_lock)
            {
                if (_pending.Count == 0)
                {
                    _writing = false;
                    return;
                }
                (code, value) = _pending.First();
                _pending.Remove(code);
            }

            await _bus.WaitAsync();
            try
            {
                if (!_disposed)
                    DisplayNative.SetVCPFeature(_handle, code, value);
            }
            finally
            {
                _bus.Release();
            }
        }
    }

    public void Dispose()
    {
        // Attendre la fin de l'échange en cours avant de libérer la poignée.
        _bus.Wait();
        try
        {
            if (_disposed)
                return;
            _disposed = true;
            DisplayNative.DestroyPhysicalMonitor(_handle);
        }
        finally
        {
            _bus.Release();
        }
    }
}
