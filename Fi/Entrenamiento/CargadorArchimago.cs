using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using AgentsPoker.Core;

/// <summary>Archimago no puede cargarse o instanciarse. El laboratorio nunca fabrica un sustituto.</summary>
public sealed class ArchimagoNoDisponibleException : Exception
{
    public ArchimagoNoDisponibleException(string mensaje, Exception interna = null) : base(mensaje, interna) { }
}

/// <summary>
/// Carga a Archimago (Jefe Final) EXCLUSIVAMENTE como binario, por reflexion: no se decompila, no se copia y no se entrena.
/// Busca Assembly-CSharp.dll en --dir-managed, la variable de entorno ARCHIMAGO_MANAGED o Entrenamiento/rivales/boss/.
/// Sus dependencias se resuelven desde esa carpeta; AgentsPoker.Core nunca se carga dos veces (los tipos se comparten).
/// </summary>
public static class CargadorArchimago
{
    private const string DllNombre = "Assembly-CSharp.dll";

    public static Func<IPokerAgent> Cargar(string sdkDir, string dirManaged)
    {
        string dir = Localizar(sdkDir, dirManaged);
        string ruta = Path.Combine(dir, DllNombre);
        AssemblyLoadContext.Default.Resolving += (ctx, nombre) =>
        {
            string dll = Path.Combine(dir, nombre.Name + ".dll");
            return nombre.Name != "AgentsPoker.Core" && File.Exists(dll) ? ctx.LoadFromAssemblyPath(dll) : null;
        };
        try
        {
            // Se pide SOLO el tipo Archimago (GetTypes() cargaria toda la UI del juego y exigiria UnityEngine).
            var tipo = Assembly.LoadFrom(ruta).GetType("Archimago", throwOnError: true);
            var ctor = tipo.GetConstructor(Type.EmptyTypes);
            if (ctor == null || !typeof(IPokerAgent).IsAssignableFrom(tipo))
                throw new InvalidOperationException("Archimago no implementa IPokerAgent o no tiene constructor sin argumentos.");
            Func<IPokerAgent> crear = () => (IPokerAgent)ctor.Invoke(null);
            crear().Initialize("Archimago"); // instancia de prueba: si falla, se sabe ya
            return crear;
        }
        catch (Exception ex) { throw new ArchimagoNoDisponibleException($"Error al cargar {ruta}:\n{ex}", ex); }
    }

    private static string Localizar(string sdkDir, string dirManaged)
    {
        // Una ruta explicita (flag o entorno) que no existe es un error, no se ignora en silencio.
        string env = Environment.GetEnvironmentVariable("ARCHIMAGO_MANAGED");
        string dir = !string.IsNullOrWhiteSpace(dirManaged) ? dirManaged
                   : !string.IsNullOrWhiteSpace(env) ? env
                   : Path.Combine(sdkDir, "Entrenamiento", "rivales", "boss");
        if (File.Exists(Path.Combine(dir, DllNombre))) return Path.GetFullPath(dir);
        throw new ArchimagoNoDisponibleException($"No se encontro {DllNombre} en '{dir}' (ver Entrenamiento/rivales/boss/LEEME.md). " +
                                                 "Para entrenar SIN Archimago (degradacion explicita) usa --sin-archimago.");
    }
}
