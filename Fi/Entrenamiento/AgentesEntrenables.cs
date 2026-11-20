using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using AgentsPoker.Core;

/// <summary>Describe un agente que el laboratorio sabe crear con parametros propios, acotar y reescribir.</summary>
public sealed class AgenteEntrenable
{
    public string Nombre;                         // "FI" | "PokerDaemon" | "jackpot"
    public string Archivo;                        // "FI.cs" (dentro de Agents/)
    public string MarcaInicio, MarcaFin;          // region autogenerada
    public int Total;                             // numero de parametros
    public int SimsEntreno;                       // presupuesto fijo (sims / iteraciones) para entrenar y validar
    public int PorLinea;                          // formato de la region
    public double[] ParametrosCodigo;             // ParametrosBase compilado en Agents/
    public Func<double[], IRangosAgente> CrearRangos;
    public Func<double[], int, IPokerAgent> Crear; // (theta, sims/iteraciones fijas; 0 = reloj real)
    public bool Entrenable;                       // jackpot: false (congelado en esta corrida)
}

public static class CatalogoAgentes
{
    public const int SimsFI = 180;
    public const int IteracionesPokerDaemon = 120;
    public const int SimsJackpot = 80;

    public static readonly AgenteEntrenable FI_ = new AgenteEntrenable
    {
        Nombre = "FI", Archivo = "FI.cs", MarcaInicio = "// <AUTO-PESOS>", MarcaFin = "// </AUTO-PESOS>",
        Total = FI.TotalParametros, SimsEntreno = SimsFI, PorLinea = 12,
        ParametrosCodigo = FI.ParametrosBase,
        CrearRangos = b => new RangosFI(b),
        Crear = (t, s) => new FI((double[])t.Clone(), s),
        Entrenable = true,
    };

    public static readonly AgenteEntrenable PokerDaemon_ = new AgenteEntrenable
    {
        Nombre = "PokerDaemon", Archivo = "PokerDaemon.cs", MarcaInicio = "// <AUTO-PESOS>", MarcaFin = "// </AUTO-PESOS>",
        Total = PokerDaemon.TotalParametros, SimsEntreno = IteracionesPokerDaemon, PorLinea = 11,
        ParametrosCodigo = PokerDaemon.ParametrosBase,
        CrearRangos = b => new RangosPokerDaemon(b),
        Crear = (t, s) => new PokerDaemon((double[])t.Clone(), s),
        Entrenable = true,
    };

    public static readonly AgenteEntrenable Jackpot_ = new AgenteEntrenable
    {
        Nombre = "jackpot", Archivo = "jackpot.cs", MarcaInicio = "// <AUTO-PARAMS>", MarcaFin = "// </AUTO-PARAMS>",
        Total = RangosJackpot.Total, SimsEntreno = SimsJackpot, PorLinea = 6,
        ParametrosCodigo = jackpot.ParametrosBase,
        CrearRangos = b => new RangosJackpot(b),
        Crear = (t, s) => new jackpot((double[])t.Clone(), s),
        Entrenable = false, // CONGELADO: prohibido sobreescribir Agents/jackpot.cs en esta corrida
    };

    public static readonly AgenteEntrenable[] Todos = { FI_, PokerDaemon_, Jackpot_ };

    public static AgenteEntrenable Buscar(string nombre) =>
        Todos.FirstOrDefault(a => a.Nombre.Equals(nombre?.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"Agente desconocido '{nombre}'. Opciones: {string.Join(", ", Todos.Select(a => a.Nombre))}");
}

/// <summary>
/// Fragmentos de cada archivo de agente que el laboratorio JAMAS puede alterar (timeouts, tablas Monte Carlo, MLP offline).
/// La huella (SHA-256) se compara antes y despues de cada escritura.
/// </summary>
public static class Protegidos
{
    public static string Huella(string archivo, string texto)
    {
        var partes = new List<string>();
        switch (archivo.ToLowerInvariant())
        {
            case "fi.cs":
                partes.Add(Linea(texto, "private const int PresupuestoSimulacionMs"));
                partes.Add(Bloque(texto, "private static readonly double[] TablaRangoRivales", "};"));
                break;
            case "pokerdaemon.cs":
                partes.Add(Linea(texto, "public int PresupuestoMs"));
                partes.Add(Bloque(texto, "// <TABLA169>", "// </TABLA169>"));
                partes.Add(Bloque(texto, "// <RED>", "// </RED>"));
                break;
            default:
                partes.Add(texto); // jackpot y cualquier otro: el archivo completo
                break;
        }
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n<<>>\n", partes))));
    }

    /// <summary>Descripcion legible de lo protegido (para el informe).</summary>
    public static string Describir(string archivo) => archivo.ToLowerInvariant() switch
    {
        "fi.cs" => "PresupuestoSimulacionMs, TablaRangoRivales (Monte Carlo 1 000 000 sims/mano)",
        "pokerdaemon.cs" => "PresupuestoMs, Preflop169 (Monte Carlo offline), MLP postflop 27-24-1 (W1, B1, W2, B2)",
        _ => "archivo completo",
    };

    private static string Linea(string texto, string inicio)
    {
        int a = texto.IndexOf(inicio, StringComparison.Ordinal);
        if (a < 0) throw new InvalidDataException($"No se encontro el fragmento protegido '{inicio}'.");
        int b = texto.IndexOf('\n', a);
        return texto.Substring(a, (b < 0 ? texto.Length : b) - a).TrimEnd('\r');
    }

    private static string Bloque(string texto, string inicio, string fin)
    {
        int a = texto.IndexOf(inicio, StringComparison.Ordinal);
        if (a < 0) throw new InvalidDataException($"No se encontro el fragmento protegido '{inicio}'.");
        int b = texto.IndexOf(fin, a + inicio.Length, StringComparison.Ordinal);
        if (b < 0) throw new InvalidDataException($"El fragmento protegido '{inicio}' no tiene fin '{fin}'.");
        return texto.Substring(a, b + fin.Length - a).Replace("\r\n", "\n");
    }
}

/// <summary>Lee y reescribe la region autogenerada de pesos de un agente sin tocar nada fuera de ella.</summary>
public static class EscritorPesos
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Lee los valores de la region autogenerada (para verificar ida y vuelta).</summary>
    public static double[] Leer(string ruta, AgenteEntrenable ag)
    {
        string texto = File.ReadAllText(ruta);
        var (a, b) = Region(texto, ag, ruta);
        string region = texto.Substring(a, b - a);
        int ini = region.IndexOf('{'), fin = region.LastIndexOf('}');
        if (ini < 0 || fin <= ini) throw new InvalidDataException($"{Path.GetFileName(ruta)}: la region no contiene un arreglo.");
        return region.Substring(ini + 1, fin - ini - 1)
            .Split(new[] { ',', '\n', '\r', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => double.Parse(s, NumberStyles.Float, Inv)).ToArray();
    }

    /// <summary>
    /// Reescribe la region solo si theta pasa Validar() del agente y si las huellas de los fragmentos protegidos no cambian.
    /// Devuelve null si escribio; si no, el motivo por el que no lo hizo.
    /// </summary>
    public static string Escribir(string ruta, AgenteEntrenable ag, double[] theta, IRangosAgente rangos)
    {
        if (!ag.Entrenable) return $"{ag.Nombre} esta congelado: no se escribe {ag.Archivo}.";
        var errores = rangos.Validar(theta, 1e-6);
        if (errores.Count > 0) return "el vector viola los rangos -> " + errores[0];

        string texto = File.ReadAllText(ruta);
        string huellaAntes = Protegidos.Huella(ag.Archivo, texto);
        var (a, b) = Region(texto, ag, ruta);

        var sb = new StringBuilder();
        sb.AppendLine(ag.MarcaInicio);
        sb.AppendLine("    // Region autogenerada por el laboratorio de entrenamiento. No editar a mano.");
        sb.AppendLine($"    internal static readonly double[] ParametrosBase = new double[{theta.Length}]");
        sb.AppendLine("    {");
        for (int i = 0; i < theta.Length; i++)
        {
            if (i % ag.PorLinea == 0) sb.Append("        ");
            sb.Append(theta[i].ToString("R", Inv));
            if (i < theta.Length - 1) sb.Append(", ");
            if (i % ag.PorLinea == ag.PorLinea - 1 || i == theta.Length - 1) sb.AppendLine();
        }
        sb.AppendLine("    };");
        sb.Append("    " + ag.MarcaFin);

        string nuevo = texto.Substring(0, a) + sb + texto.Substring(b + ag.MarcaFin.Length);
        if (Protegidos.Huella(ag.Archivo, nuevo) != huellaAntes)
            return "la reescritura alteraria un fragmento protegido (abortado).";
        var bytes = File.ReadAllBytes(ruta); // conserva el BOM tal como estaba (sin diff espurio en la primera linea)
        bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        EscrituraSegura.Escribir(ruta, nuevo, new UTF8Encoding(bom), conCopia: false);
        return null;
    }

    private static (int A, int B) Region(string texto, AgenteEntrenable ag, string ruta)
    {
        int a = texto.IndexOf(ag.MarcaInicio, StringComparison.Ordinal);
        int b = texto.IndexOf(ag.MarcaFin, StringComparison.Ordinal);
        if (a < 0 || b <= a) throw new InvalidDataException($"{Path.GetFileName(ruta)} no tiene la region {ag.MarcaInicio}.");
        return (a, b);
    }
}
