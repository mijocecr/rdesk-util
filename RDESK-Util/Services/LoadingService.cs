using System;
using Avalonia.Threading;
using RDESK_Util.Views;

namespace RDESK_Util.Services;

/// <summary>
/// Diálogo de carga único y compartido, con contador de referencias para que
/// no parpadee si se solapan operaciones.
/// </summary>
public static class LoadingService
{
    private static readonly object Sync = new();
    private static LoadingDialog? _dialog;
    private static int _references;

    public static IDisposable Show(string message)
    {
        lock (Sync)
        {
            _references++;

            if (_dialog == null)
            {
                _dialog = new LoadingDialog(message);
                _dialog.Show();
                // Pintar el dialogo antes de bloquear el hilo de UI (portal).
                Dispatcher.UIThread.RunJobs();
            }

            _dialog.SetMessage(message);
        }

        return new LoadingScope(Release);
    }

    public static void SetMessage(string message)
    {
        lock (Sync)
            _dialog?.SetMessage(message);
    }

    private static void Release()
    {
        lock (Sync)
        {
            if (_references > 0)
                _references--;

            if (_references > 0)
                return;

            _dialog?.Close();
            _dialog = null;
        }
    }
}
