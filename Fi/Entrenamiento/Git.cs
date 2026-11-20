using System;
using System.Diagnostics;
using System.IO;
using System.Text;

/// <summary>
/// Publica el progreso del entrenamiento en git. Solo toca las rutas del entrenamiento (nunca el resto del indice),
/// no pide credenciales, tiene tiempo limite y deja el repositorio limpio si el rebase falla.
/// </summary>
public static class Git
{
    private const int TimeoutSeg = 180;

    /// <summary>Publica SOLO las rutas indicadas (resultados y agentes entrenados; nunca Agents/jackpot.cs).</summary>
    public static void Publicar(string sdkDir, string[] rutas, string mensaje)
    {
        try
        {
            string raiz = Correr(sdkDir, "rev-parse --show-toplevel").Salida.Trim();
            if (string.IsNullOrEmpty(raiz)) { Console.WriteLine("  [git] No es un repositorio; no se publica."); return; }
            rutas = Array.FindAll(rutas, r => !Path.GetFileName(r).Equals("jackpot.cs", StringComparison.OrdinalIgnoreCase));
            string lista = " -- " + string.Join(" ", Array.ConvertAll(rutas, r => $"\"{r}\""));

            Correr(raiz, "add" + lista);
            if (Correr(raiz, "diff --cached --quiet" + lista).Codigo == 0) { Console.WriteLine("  [git] Sin cambios para publicar."); return; }
            var commit = Correr(raiz, $"commit -m \"{mensaje.Replace("\"", "'")}\"" + lista);
            if (commit.Codigo != 0) { Console.WriteLine("  [git] commit fallo: " + Resumir(commit.Salida)); return; }

            if (Correr(raiz, "push origin HEAD").Codigo == 0) { Console.WriteLine("  [git] Publicado."); return; }

            string rama = Correr(raiz, "rev-parse --abbrev-ref HEAD").Salida.Trim();
            var pull = Correr(raiz, $"pull --rebase --autostash origin {rama}");
            if (pull.Codigo != 0)
            {
                Correr(raiz, "rebase --abort"); // nunca dejar el repo a mitad de un rebase
                Console.WriteLine("  [git] No se pudo integrar con el remoto; se reintentara en el proximo ciclo. " + Resumir(pull.Salida));
                return;
            }
            var push = Correr(raiz, "push origin HEAD");
            Console.WriteLine(push.Codigo == 0 ? "  [git] Publicado (tras rebase)." : "  [git] push fallo: " + Resumir(push.Salida));
        }
        catch (Exception ex)
        {
            Console.WriteLine("  [git] Error al publicar (el entrenamiento sigue): " + ex.Message);
        }
    }

    private static string Resumir(string s) => s.Length > 300 ? s.Substring(0, 300) + "..." : s.Trim();

    private static (int Codigo, string Salida) Correr(string dir, string argumentos)
    {
        var psi = new ProcessStartInfo("git", argumentos)
        {
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GCM_INTERACTIVE"] = "never";

        var salida = new StringBuilder();
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, ev) => { if (ev.Data != null) lock (salida) salida.AppendLine(ev.Data); };
        p.ErrorDataReceived += (_, ev) => { if (ev.Data != null) lock (salida) salida.AppendLine(ev.Data); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        if (!p.WaitForExit(TimeoutSeg * 1000))
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            return (124, $"git {argumentos.Split(' ')[0]} excedio {TimeoutSeg} s");
        }
        p.WaitForExit(); // vacia los buffers asincronos
        lock (salida) return (p.ExitCode, salida.ToString());
    }
}
