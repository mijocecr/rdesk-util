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

    /// <summary>Escape pressed in the shared loading dialog.</summary>
    public static event Action? CancelRequested;

    public static IDisposable Show(string message, Window? owner = null)
    {
        // Callers normally run on the UI thread, but a background operation may
        // need a dialog too. Creating or mutating a Window off the dispatcher
        // would throw (or corrupt state), so marshal before doing any work.
        if (!Dispatcher.UIThread.CheckAccess())
        {
            return Dispatcher.UIThread.InvokeAsync(() => Show(message, owner))
                .GetAwaiter().GetResult();
        }

        Dispatcher.UIThread.VerifyAccess();

        lock (Sync)
        {
            if (_dialog == null)
            {
                var dialog = new LoadingDialog(message);
                dialog.CancelRequested += () => CancelRequested?.Invoke();
                try
                {
                    // Avalonia refuses an invisible owner. In headless/no-preview
                    // mode the MainWindow exists but was never shown. When the
                    // host is minimized, show the dialog without an owner but at
                    // its center so it stays visible instead of being minimized
                    // together with the main window.
                    if (owner is { IsVisible: true } && owner.WindowState != WindowState.Minimized)
                    {
                        dialog.Show(owner);
                    }
                    else
                    {
                        if (owner is { IsVisible: true } &&
                            owner.Screens.ScreenFromWindow(owner) is { } screen)
                        {
                            dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                            dialog.Position = new Avalonia.PixelPoint(
                                screen.Bounds.X + (screen.Bounds.Width - (int)dialog.Width) / 2,
                                screen.Bounds.Y + (screen.Bounds.Height - (int)dialog.Height) / 2);
                        }
                        dialog.Show();
                    }

                    dialog.SetMessage(message);
                }
                catch
                {
                    dialog.Close();
                    throw;
                }

                _dialog = dialog;
            }

            // MinimumVisibleMs applies to every operation that reuses the dialog.
            _openedAt = DateTime.UtcNow;
            _dialog.SetMessage(message);

            // Take the reference only after the dialog is fully usable: an
            // exception before this point must not leak a permanent reference.
            _references++;
        }

        return new LoadingScope(Release);
    }

    public static void SetMessage(string message)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetMessage(message));
            return;
        }

        lock (Sync)
            _dialog?.SetMessage(message);
    }

    private static void Release()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Release);
            return;
        }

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
        Dispatcher.UIThread.VerifyAccess();

        lock (Sync)
        {
            // If another operation started meanwhile, do not close its dialog.
            if (_references != 0)
                return;

            _dialog?.Close();
            _dialog = null;
        }
    }
}
