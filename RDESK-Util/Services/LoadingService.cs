using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using RDESK_Util.Views;

namespace RDESK_Util.Services;

/// <summary>
/// Diálogo de carga único y compartido, con contador de referencias para que
/// no parpadee si se solapan operaciones.
/// </summary>
public static class LoadingService
{
    // Una conexión LAN puede completarse en milisegundos; sin este mínimo el
    // diálogo se creaba y cerraba antes de que el compositor lo mostrara.
    private const int MinimumVisibleMs = 700;

    private static readonly object Sync = new();
    private static LoadingDialog? _dialog;
    private static int _references;
    private static DateTime _openedAt;

    public static IDisposable Show(string message, Window? owner = null)
    {
        lock (Sync)
        {
            _references++;

            if (_dialog == null)
            {
                _dialog = new LoadingDialog(message);
                _openedAt = DateTime.UtcNow;

                if (owner != null && owner.WindowState != WindowState.Minimized)
                    _dialog.Show(owner);
                else
                    _dialog.Show();

                //dar un turno al layout antes de bloquear el hilo de UI (portal)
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
        int remainingMs;
        lock (Sync)
        {
            if (_references > 0)
                _references--;

            if (_references > 0)
                return;

            remainingMs = (int)Math.Max(
                0, MinimumVisibleMs - (DateTime.UtcNow - _openedAt).TotalMilliseconds);
        }

        if (remainingMs == 0)
        {
            CloseIfIdle();
            return;
        }

        _ = Task.Delay(remainingMs).ContinueWith(
            _ => Dispatcher.UIThread.Post(CloseIfIdle),
            TaskScheduler.Default);
    }

    private static void CloseIfIdle()
    {
        lock (Sync)
        {
            // Si mientras tanto empezó otra operación, no cerramos su diálogo.
            if (_references != 0)
                return;

            _dialog?.Close();
            _dialog = null;
        }
    }
}
