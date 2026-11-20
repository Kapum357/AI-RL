using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using AgentsPoker.Core;

/// <summary>
/// Se lanza cuando Archimago no puede cargarse o instanciarse. El mensaje trae el error EXACTO y la pila completa:
/// el laboratorio nunca fabrica un agente sustituto (un "Archimago" falso invalidaria toda la validacion).
/// </summary>
public sealed class ArchimagoNoDisponibleException : Exception
{
    public ArchimagoNoDisponibleException(string mensaje, Exception interna = null) : base(mensaje, interna) { }
}

/// <summary>Resultado de cargar a Archimago como caja negra.</summary>
public sealed class InfoArchimago
{
    public string RutaDll;               // Assembly-CSharp.dll cargado
    public string Origen;                // de donde salio la ruta (flag, variable de entorno o boss/)
    public IReadOnlyList<string> DirsDependencias;
    public Type Tipo;
    public bool ImplementaObserver;      // IHandObserver (OnHandEnd)
    public string Constructores;         // firmas publicas, solo informativo
    public Version VersionCoreCargada;   // AgentsPoker.Core que usa el laboratorio (identidad de tipos compartida)
    public string CoreDelJuego;          // AgentsPoker.Core.dll junto a Assembly-CSharp.dll (null si no esta) y si coincide
    public Func<IPokerAgent> Crear;
}

/// <summary>
/// Carga a <c>Archimago</c> (Jefe Final del torneo) EXCLUSIVAMENTE como binario, por reflexion, desde el Assembly-CSharp.dll del
/// build oficial. No decompila, no copia ni reimplementa su logica; no lo modifica ni lo entrena.
/// Ubicacion del binario (en este orden): flag <c>--dir-managed</c>, variable de entorno <c>ARCHIMAGO_MANAGED</c>,
/// <c>Entrenamiento/rivales/boss/</c> (copia local, ignorada por git).
/// Las dependencias (UnityEngine.*, System.* de Mono, ...) se resuelven desde esa misma carpeta SOLO cuando el runtime no las
/// encuentra; AgentsPoker.Core nunca se carga dos veces: Archimago comparte los tipos IPokerAgent/PlayerObservation del laboratorio.
/// </summary>
public static class CargadorArchimago
{
    public const string DllNombre = "Assembly-CSharp.dll";
    public const string VariableEntorno = "ARCHIMAGO_MANAGED";
    public const string NombreTipo = "Archimago";

    private static readonly object Cerrojo = new object();
    private static readonly List<string> DirsResolver = new List<string>();
    private static bool _resolverRegistrado;
    private static InfoArchimago _cache;
    private static string _claveCache;

    public static string DirBoss(string sdkDir) => Path.Combine(sdkDir, "Entrenamiento", "rivales", "boss");

    /// <summary>Devuelve la carpeta con Assembly-CSharp.dll y de donde salio, o lanza ArchimagoNoDisponibleException.</summary>
    public static string LocalizarDirectorio(string sdkDir, string dirManaged, out string origen)
    {
        var candidatos = new List<(string Dir, string Origen)>();
        if (!string.IsNullOrWhiteSpace(dirManaged)) candidatos.Add((dirManaged, "--dir-managed"));
        string env = Environment.GetEnvironmentVariable(VariableEntorno);
        if (!string.IsNullOrWhiteSpace(env)) candidatos.Add((env, $"variable de entorno {VariableEntorno}"));
        candidatos.Add((DirBoss(sdkDir), "Entrenamiento/rivales/boss/"));

        foreach (var (dir, o) in candidatos)
        {
            // Una ruta explicita (flag/entorno) que no existe es un error, no se ignora en silencio.
            if (File.Exists(Path.Combine(dir, DllNombre))) { origen = o; return Path.GetFullPath(dir); }
            if (o != "Entrenamiento/rivales/boss/")
                throw new ArchimagoNoDisponibleException($"{o} apunta a '{dir}', pero ahi no existe {DllNombre}.");
        }
        throw new ArchimagoNoDisponibleException(
            $"No se encontro {DllNombre} de Archimago. Busque en: {candidatos[candidatos.Count - 1].Dir}\n" +
            $"Opciones: (1) copia el Assembly-CSharp.dll (y sus dependencias) del build oficial a Entrenamiento/rivales/boss/ (ver su LEEME.md); " +
            $"(2) pasa --dir-managed <ruta a ElementalPoker_Data/Managed>; (3) define {VariableEntorno}.\n" +
            "Para entrenar SIN Archimago (degradacion explicita) usa --sin-archimago.");
    }

    public static InfoArchimago Cargar(string sdkDir, string dirManaged = null)
    {
        string dir = LocalizarDirectorio(sdkDir, dirManaged, out string origen);
        lock (Cerrojo)
        {
            if (_cache != null && _claveCache == dir) return _cache;
            _cache = CargarDesde(dir, origen);
            _claveCache = dir;
            return _cache;
        }
    }

    private static InfoArchimago CargarDesde(string dir, string origen)
    {
        string ruta = Path.Combine(dir, DllNombre);
        RegistrarResolver(dir);
        try
        {
            var asm = Assembly.LoadFrom(ruta);
            // Se pide SOLO el tipo Archimago (no asm.GetTypes(): ese cargaria toda la UI del juego y exigiria UnityEngine/TextMeshPro).
            var candidatos = new List<Type>();
            var directo = asm.GetType(NombreTipo, throwOnError: false);
            if (directo != null && directo.IsClass && !directo.IsAbstract && typeof(IPokerAgent).IsAssignableFrom(directo)) candidatos.Add(directo);
            else
            {
                var tipos = TiposCargables(asm, ruta);
                candidatos = tipos.Where(t => t.IsClass && !t.IsAbstract && typeof(IPokerAgent).IsAssignableFrom(t) &&
                                               string.Equals(t.Name, NombreTipo, StringComparison.Ordinal)).ToList();
                if (candidatos.Count == 0)
                    throw new ArchimagoNoDisponibleException($"{DllNombre} no contiene ninguna clase '{NombreTipo}' que implemente IPokerAgent " +
                        $"(tipos IPokerAgent encontrados: {string.Join(", ", tipos.Where(t => typeof(IPokerAgent).IsAssignableFrom(t)).Select(t => t.FullName))}).");
            }
            var tipo = candidatos.FirstOrDefault(t => t.GetConstructor(Type.EmptyTypes) != null) ?? candidatos[0];
            var ctor = tipo.GetConstructor(Type.EmptyTypes)
                ?? throw new ArchimagoNoDisponibleException($"{tipo.FullName} no tiene constructor publico sin argumentos; firmas: {Firmas(tipo)}. " +
                    "No se inventan argumentos: indica como instanciarlo.");

            var info = new InfoArchimago
            {
                RutaDll = ruta,
                Origen = origen,
                DirsDependencias = DirsResolver.ToList(),
                Tipo = tipo,
                ImplementaObserver = typeof(IHandObserver).IsAssignableFrom(tipo),
                Constructores = Firmas(tipo),
                VersionCoreCargada = typeof(IPokerAgent).Assembly.GetName().Version,
                CoreDelJuego = CompararCore(dir),
                Crear = () => (IPokerAgent)ctor.Invoke(null),
            };
            // Instancia de prueba: si falla (p. ej. un inicializador estatico que necesite UnityEngine) se informa YA, con la pila completa.
            var prueba = info.Crear();
            prueba.Initialize(NombreTipo);
            return info;
        }
        catch (ArchimagoNoDisponibleException) { throw; }
        catch (TargetInvocationException ex) { throw Falla("al instanciar Archimago (excepcion dentro de su constructor)", ex.InnerException ?? ex); }
        catch (Exception ex) { throw Falla($"al cargar {ruta}", ex); }
    }

    private static Type[] TiposCargables(Assembly asm, string ruta)
    {
        try { return asm.GetTypes(); }
        catch (ReflectionTypeLoadException ex)
        {
            var sb = new StringBuilder($"No se pudieron cargar los tipos de {Path.GetFileName(ruta)}:\n");
            foreach (var le in ex.LoaderExceptions.Where(e => e != null).GroupBy(e => e.Message).Select(g => g.First()).Take(12))
                sb.AppendLine("  - " + le.GetType().Name + ": " + le.Message);
            sb.Append(ex);
            throw new ArchimagoNoDisponibleException(sb.ToString(), ex);
        }
    }

    private static ArchimagoNoDisponibleException Falla(string cuando, Exception ex) =>
        new ArchimagoNoDisponibleException($"Error {cuando}:\n{ex.GetType().FullName}: {ex.Message}\n{ex.StackTrace}" +
                                           (ex.InnerException != null ? $"\n--- interna ---\n{ex.InnerException}" : ""), ex);

    private static string Firmas(Type t) =>
        string.Join("; ", t.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Select(c => $"{(c.IsPublic ? "public" : "no-publico")} {t.Name}({string.Join(", ", c.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name))})"));

    /// <summary>Compara el AgentsPoker.Core.dll del juego con el del laboratorio (misma version y mismo SHA-256 = mismas reglas).</summary>
    private static string CompararCore(string dir)
    {
        string core = Path.Combine(dir, "AgentsPoker.Core.dll");
        if (!File.Exists(core)) return null;
        string propio = typeof(IPokerAgent).Assembly.Location;
        var v = AssemblyName.GetAssemblyName(core).Version;
        bool igual = File.Exists(propio) && Sha(core) == Sha(propio);
        return $"v{v} ({(igual ? "identico al del laboratorio" : "DISTINTO al del laboratorio: el lab usa v" + typeof(IPokerAgent).Assembly.GetName().Version)})";
    }

    private static string Sha(string ruta)
    {
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(File.ReadAllBytes(ruta)));
    }

    private static void RegistrarResolver(string dir)
    {
        if (!DirsResolver.Contains(dir)) DirsResolver.Add(dir);
        if (_resolverRegistrado) return;
        _resolverRegistrado = true;
        AssemblyLoadContext.Default.Resolving += (ctx, nombre) =>
        {
            if (nombre.Name == "AgentsPoker.Core") return null; // nunca una segunda copia: los tipos deben ser los del laboratorio
            foreach (var d in DirsResolver.ToArray())
            {
                string candidato = Path.Combine(d, nombre.Name + ".dll");
                if (File.Exists(candidato)) return ctx.LoadFromAssemblyPath(candidato);
            }
            return null;
        };
    }
}
