using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;

/// <summary>
/// Estado completo del entrenamiento (se guarda de forma atomica tras cada generacion; permite reanudar).
/// La parada GLOBAL (Terminado) depende solo de FI; cada agente secundario tiene su propio estado local.
/// </summary>
public sealed class EstadoEntrenamiento
{
    private const int VersionActual = 4;
    public int Version = VersionActual;
    public string Modo;                 // "solo-fi" | "conjunto"
    public bool ConArchimago;           // no se puede reanudar con otra configuracion
    public int SemillaBase;
    public int Ciclo;                   // ciclo en curso (1..)
    public bool Terminado;
    public string MotivoParada;
    public List<EstadoAgente> Agentes = new List<EstadoAgente>();

    private static readonly JsonSerializerOptions Opciones = new JsonSerializerOptions { IncludeFields = true, WriteIndented = true };

    public EstadoAgente Agente(string nombre) => Agentes.FirstOrDefault(a => a.Nombre == nombre);

    public void Guardar(string ruta) => EscrituraSegura.Escribir(ruta, JsonSerializer.Serialize(this, Opciones));

    /// <summary>Lee el estado; si el archivo quedo truncado (corte a mitad de escritura), usa la copia anterior.</summary>
    public static EstadoEntrenamiento Cargar(string ruta)
    {
        foreach (var candidato in new[] { ruta, ruta + ".bak" })
        {
            try
            {
                if (!File.Exists(candidato)) continue;
                var e = JsonSerializer.Deserialize<EstadoEntrenamiento>(File.ReadAllText(candidato), Opciones);
                if (e != null && e.Version == VersionActual && e.Agentes.Count > 0) return e;
            }
            catch (JsonException) { Console.WriteLine($"[Aviso] {Path.GetFileName(candidato)} esta danado; pruebo la copia anterior."); }
        }
        throw new InvalidDataException("estado.json y su copia son de otra version o estan danados. Usa --reiniciar para empezar de cero.");
    }

    public static double[] CargarVector(string ruta) => JsonSerializer.Deserialize<double[]>(File.ReadAllText(ruta));
    public static void GuardarVector(string ruta, double[] v) => EscrituraSegura.Escribir(ruta, JsonSerializer.Serialize(v, Opciones));
}

/// <summary>Estado de UN agente entrenado: optimizador, campeon validado y congelamiento local.</summary>
public sealed class EstadoAgente
{
    public string Nombre;
    public int GenEnCiclo;              // generaciones ya hechas dentro del ciclo en curso
    public int GensPorCiclo;
    public int MesasPorCandidato;
    public SepCma Cma;
    public double[] Campeon;
    public int CiclosSinPromocion;
    public int ConsecutivosPeores;
    public int ReiniciosMeseta;         // Sigma Boost ya gastados (maximo 1 por corrida)
    public bool CongeladoLocal;         // secundario convergido/rollback: sigue como rival con su mejor campeon
    public bool Certificado;
}

/// <summary>Comparacion pareada (mismas mesas) de la tasa de clasificacion de A contra B.</summary>
public sealed class Pareada
{
    public readonly double DiffMedia, Z;
    private readonly List<(double Diff, double SE)> _porLineup = new List<(double Diff, double SE)>();

    /// <summary>a[l][m] = A clasifico en la mesa m del lineup l. bloques[l] = mesas consecutivas que comparten mazo.</summary>
    public Pareada(List<bool>[] a, List<bool>[] b, int[] bloques)
    {
        double sumaVar = 0;
        for (int l = 0; l < a.Length; l++)
        {
            var dif = a[l].Zip(b[l], (x, y) => (x ? 1.0 : 0.0) - (y ? 1.0 : 0.0)).ToArray();
            double media = dif.Sum() / Math.Max(1, dif.Length), se = ErrorPorBloques(dif, media, bloques[l]);
            _porLineup.Add((media, se));
            sumaVar += se * se;
        }
        DiffMedia = _porLineup.Average(p => p.Diff);
        double seMedia = Math.Sqrt(sumaVar) / a.Length;
        Z = seMedia > 1e-12 ? DiffMedia / seMedia : (Math.Abs(DiffMedia) < 1e-12 ? 0.0 : Math.Sign(DiffMedia) * 99.0);
    }

    /// <summary>true si en algun lineup A es peor que B por mas de k errores estandar.</summary>
    public bool AlgunLineupPeor(double k) => _porLineup.Any(p => p.Diff < -k * Math.Max(p.SE, 1e-9));

    /// <summary>SE agrupado por bloque duplicado: sus mesas comparten mazo y no son independientes.</summary>
    private static double ErrorPorBloques(double[] dif, double media, int bloque)
    {
        int n = dif.Length, grupos = (n + bloque - 1) / bloque;
        if (grupos < 2) return 0.5 / Math.Sqrt(Math.Max(1, n)); // sin bloques suficientes: cota conservadora
        double suma = 0;
        for (int ini = 0; ini < n; ini += bloque)
        {
            double residuo = 0;
            for (int i = ini; i < Math.Min(n, ini + bloque); i++) residuo += dif[i] - media;
            suma += residuo * residuo;
        }
        return Math.Sqrt(suma * grupos / (grupos - 1.0)) / n;
    }
}

/// <summary>Escritura atomica (temporal + reemplazo) con reintentos: OneDrive o el antivirus pueden bloquear el archivo un instante.</summary>
public static class EscrituraSegura
{
    public static void Escribir(string ruta, string contenido, Encoding codificacion = null, bool conCopia = true)
    {
        string tmp = ruta + ".tmp";
        for (int intento = 1; ; intento++)
        {
            try
            {
                File.WriteAllText(tmp, contenido, codificacion ?? new UTF8Encoding(false));
                if (File.Exists(ruta)) File.Replace(tmp, ruta, conCopia ? ruta + ".bak" : null);
                else File.Move(tmp, ruta);
                return;
            }
            catch (Exception ex) when (intento < 8 && (ex is IOException || ex is UnauthorizedAccessException)) { Thread.Sleep(250 * intento); }
        }
    }
}
