using System;
using System.Threading;

namespace RDESK_Util;

// Prueba local sin ventana: comprueba que llegan frames y que el portal acepta
// eventos de puntero/teclado. Al no mostrar la captura no existe efecto espejo.
internal static class SelfTest
{
    public static int Run()
    {
        Console.WriteLine("[self-test] Iniciando sesion (acepta el dialogo del portal)...");

        using var session = new WaylanSession
        {
            RenderFrames = false,
            ExcludedRect = default
        };

        try
        {
            session.Start();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[self-test] No se pudo iniciar: {ex.Message}");
            return 1;
        }

        // Esperar a que lleguen frames y a que EIS exponga los dispositivos.
        for (int i = 0; i < 40 && (session.FrameCount < 5 || session.Capabilities == 0); i++)
            Thread.Sleep(250);

        WaylanCapabilities caps = (WaylanCapabilities)session.Capabilities;
        Console.WriteLine($"[self-test] Frames recibidos: {session.FrameCount}");
        Console.WriteLine($"[self-test] Capacidades: 0x{(uint)caps:X} " +
                          $"(rel={caps.HasFlag(WaylanCapabilities.PointerRel)}, " +
                          $"abs={caps.HasFlag(WaylanCapabilities.PointerAbs)}, " +
                          $"kbd={caps.HasFlag(WaylanCapabilities.Keyboard)})");

        bool ok = session.FrameCount > 0;
        // El nativo espera pixeles: centro del frame, no coordenadas normalizadas.
        double centerX = session.FrameWidth / 2.0;
        double centerY = session.FrameHeight / 2.0;
        ok &= Check($"motion_abs({centerX:F0}, {centerY:F0})",
                    session.SendPointerAbs(centerX, centerY));
        ok &= Check("button_left down", session.SendButton(0x110, true));
        ok &= Check("button_left up", session.SendButton(0x110, false));
        ok &= Check("scroll(0, 120)", session.SendScrollDiscrete(0, 120));
        ok &= Check("key_A down", session.SendKey(30, true));
        ok &= Check("key_A up", session.SendKey(30, false));

        if (caps.HasFlag(WaylanCapabilities.PointerRel))
            ok &= Check("motion_rel(10, 0)", session.SendPointerRel(10, 0));

        Console.WriteLine(ok
            ? "[self-test] RESULTADO: OK - captura y eventos funcionan."
            : $"[self-test] RESULTADO: FALLO - {session.LastError}");
        return ok ? 0 : 1;
    }

    private static bool Check(string name, WaylanStatus status)
    {
        Console.WriteLine($"[self-test] {name,-24} -> {status}");
        return status == WaylanStatus.Ok;
    }
}
