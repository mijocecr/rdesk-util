using System;
using System.Threading;

namespace RDESK_Util.Services;

/// <summary>
/// Alcance idempotente del diálogo de carga: Dispose varias veces no descuenta
/// referencias de más.
/// </summary>
public sealed class LoadingScope : IDisposable
{
    private readonly Action _onDispose;
    private int _disposed;

    public LoadingScope(Action onDispose) => _onDispose = onDispose;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _onDispose();
    }
}
