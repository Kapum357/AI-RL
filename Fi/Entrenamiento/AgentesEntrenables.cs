using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AgentsPoker.Core;

/// <summary>
/// Agente que el laboratorio sabe crear con parametros propios, acotar y reescribir (region // &lt;AUTO-PESOS&gt; de su .cs).
/// </summary>
public sealed class AgenteEntrenable
{
    public string Nombre, Archivo;
    public int Sims, PorLinea;                     // presupuesto fijo (sims / iteraciones) al entrenar y formato de la region
    public double[] ParametrosCodigo;              // ParametrosBase compilado en Agents/
    public string[][] Protegidos;                  // fragmentos (inicio, fin) que el laboratorio JAMAS puede alterar
    public Func<double[], Rangos> CrearRangos;
    public Func<double[], int, IPokerAgent> Crear; // (theta, sims fijas; 0 = reloj real)

    public static readonly AgenteEntrenable Fi = new AgenteEntrenable
    {
        Nombre = "FI", Archivo = "FI.cs", Sims = 180, PorLinea = 12,
        ParametrosCodigo = FI.ParametrosBase,
        Protegidos = new[] { new[] { "private const int PresupuestoSimulacionMs", "\n" }, new[] { "private static readonly double[] TablaRangoRivales", "};" } },
        CrearRangos = b => new RangosFI(b),
        Crear = (t, s) => new FI((double[])t.Clone(), s),
    };

    public static readonly AgenteEntrenable Daemon = new AgenteEntrenable
    {
        Nombre = "PokerDaemon", Archivo = "PokerDaemon.cs", Sims = 120, PorLinea = 11,
        ParametrosCodigo = PokerDaemon.ParametrosBase,
        Protegidos = new[] { new[] { "public int PresupuestoMs", "\n" }, new[] { "// <TABLA169>", "// </TABLA169>" }, new[] { "// <RED>", "// </RED>" } },
        CrearRangos = b => new RangosPokerDaemon(b),
        Crear = (t, s) => new PokerDaemon((double[])t.Clone(), s),
    };
}

/// <summary>Reescribe la region autogenerada de pesos de un agente sin tocar nada fuera de ella.</summary>
public static class EscritorPesos
{
    private const string MarcaInicio = "// <AUTO-PESOS>", MarcaFin = "// </AUTO-PESOS>";

    /// <summary>Escribe solo si theta pasa Validar() y los fragmentos protegidos no cambian. Devuelve null, o el motivo si no escribio.</summary>
    public static string Escribir(string ruta, AgenteEntrenable ag, double[] theta, Rangos rangos)
    {
        var errores = rangos.Validar(theta, 1e-6);
        if (errores.Count > 0) return "el vector viola los rangos -> " + errores[0];

        string texto = File.ReadAllText(ruta);
        int a = texto.IndexOf(MarcaInicio, StringComparison.Ordinal), b = texto.IndexOf(MarcaFin, StringComparison.Ordinal);
        if (a < 0 || b <= a) return $"{ag.Archivo} no tiene la region {MarcaInicio}";

        string nuevo = texto.Substring(0, a) + Region(theta, ag.PorLinea) + texto.Substring(b + MarcaFin.Length);
        if (Huella(ag, nuevo) != Huella(ag, texto)) return "la reescritura alteraria un fragmento protegido";
        var bytes = File.ReadAllBytes(ruta); // conserva el BOM tal como estaba
        bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        EscrituraSegura.Escribir(ruta, nuevo, new UTF8Encoding(bom), conCopia: false);
        return null;
    }

    private static string Region(double[] theta, int porLinea)
    {
        var sb = new StringBuilder();
        sb.AppendLine(MarcaInicio);
        sb.AppendLine("    // Region autogenerada por el laboratorio de entrenamiento. No editar a mano.");
        sb.AppendLine($"    internal static readonly double[] ParametrosBase = new double[{theta.Length}]");
        sb.AppendLine("    {");
        for (int i = 0; i < theta.Length; i++)
        {
            if (i % porLinea == 0) sb.Append("        ");
            sb.Append(theta[i].ToString("R", CultureInfo.InvariantCulture));
            if (i < theta.Length - 1) sb.Append(", ");
            if (i % porLinea == porLinea - 1 || i == theta.Length - 1) sb.AppendLine();
        }
        sb.AppendLine("    };");
        return sb.Append("    " + MarcaFin).ToString();
    }

    private static string Huella(AgenteEntrenable ag, string texto)
    {
        var sb = new StringBuilder();
        foreach (var p in ag.Protegidos)
        {
            int a = texto.IndexOf(p[0], StringComparison.Ordinal);
            int b = a < 0 ? -1 : texto.IndexOf(p[1], a + p[0].Length, StringComparison.Ordinal);
            if (b < 0) throw new InvalidDataException($"No se encontro el fragmento protegido '{p[0]}' en {ag.Archivo}.");
            sb.Append(texto, a, b - a).Append("\n<<>>\n");
        }
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString())));
    }
}
