using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

/// <summary>
/// Estado completo del entrenamiento unificado (se guarda de forma atomica tras cada generacion; permite reanudar).
/// La parada GLOBAL (Terminado) depende exclusivamente de FI; cada agente secundario tiene su propio estado local.
/// </summary>
public sealed class EstadoEntrenamiento
{
    public int Version = 3;
    public string Modo;                 // "solo-fi" | "conjunto"
    public bool ConArchimago;           // la corrida incluye al Jefe Final (rival fijo); no se puede reanudar con otra configuracion
    public int SemillaBase;
    public int Ciclo;                   // ciclo en curso (1..)
    public double MinutosTotales;
    public bool Terminado;              // SOLO por criterios de FI
    public string MotivoParada;
    public List<EstadoAgente> Agentes = new List<EstadoAgente>();

    public EstadoAgente Agente(string nombre) => Agentes.FirstOrDefault(a => a.Nombre == nombre);

    private static readonly JsonSerializerOptions Opciones = new JsonSerializerOptions { IncludeFields = true, WriteIndented = true };

    public void Guardar(string ruta) => EscrituraSegura.Escribir(ruta, JsonSerializer.Serialize(this, Opciones));

    public static EstadoEntrenamiento Cargar(string ruta)
    {
        // Si el archivo principal quedo truncado (corte a mitad de escritura), se usa la copia anterior.
        foreach (var candidato in new[] { ruta, ruta + ".bak" })
        {
            try
            {
                if (!File.Exists(candidato)) continue;
                var e = JsonSerializer.Deserialize<EstadoEntrenamiento>(File.ReadAllText(candidato), Opciones);
                if (e != null && e.Version == 3 && e.Agentes.Count > 0) return e;
                Console.WriteLine($"[Aviso] {Path.GetFileName(candidato)} no es un estado v3 valido; pruebo la copia anterior.");
            }
            catch (JsonException) { Console.WriteLine($"[Aviso] {Path.GetFileName(candidato)} esta danado; pruebo la copia anterior."); }
        }
        throw new InvalidDataException("No se pudo leer estado.json ni estado.json.bak. Usa --reiniciar para empezar de cero.");
    }

    public static double[] CargarVector(string ruta) => JsonSerializer.Deserialize<double[]>(File.ReadAllText(ruta));
    public static void GuardarVector(string ruta, double[] v) => EscrituraSegura.Escribir(ruta, JsonSerializer.Serialize(v, Opciones));
}

/// <summary>Estado de UN agente entrenado: optimizador, campeon validado, historial y congelamiento local.</summary>
public sealed class EstadoAgente
{
    public string Nombre;
    public int GenEnCiclo;              // generaciones ya hechas dentro del ciclo en curso
    public int GensPorCiclo;
    public int MesasPorCandidato;
    public double MesasPorSegundo;
    public SepCma Cma;
    public double[] Campeon;
    public int CicloCampeon;
    public int Promociones;
    public int CiclosSinPromocion;
    public int ConsecutivosPeores;
    public bool CongeladoLocal;         // agente secundario convergido/rollback: sigue como rival con su mejor campeon
    public string MotivoCongelado;
    public List<double> FitnessCiclo = new List<double>();
    public List<RegistroCiclo> Historial = new List<RegistroCiclo>();
    public Certificacion Cert;
}

public sealed class RegistroCiclo
{
    public int Ciclo;
    public double Minutos;
    public double FitnessEntreno;
    public double PasoMedio;
    public double PasoMax;
    public int MesasPorLineup;
    public Pareada VsCampeon;
    public Pareada VsBaseline;
    public bool Promovido;
    public string Estado;
}

public sealed class Certificacion
{
    public int MesasPorLineup;
    public Pareada CampeonVsBaseline;
    public string Elegido;              // "campeon" | "baseline"
    public bool Escrito;               // se reescribio Agents/<Agente>.cs
    public string Nota;
    public double Minutos;
}

/// <summary>Comparacion pareada (mismas mesas) de la tasa de clasificacion de A contra B.</summary>
public sealed class Pareada
{
    public List<string> Lineups = new List<string>();
    public List<int> Mesas = new List<int>();
    public List<double> ClasifA = new List<double>();
    public List<double> ClasifB = new List<double>();
    public List<double> Diff = new List<double>();
    public List<double> SE = new List<double>();
    // Gana% (1.o) y Top3% por lineup, de A y de B (el z y las decisiones usan solo Clasif%).
    public List<double> GanaA = new List<double>();
    public List<double> GanaB = new List<double>();
    public List<double> Top3A = new List<double>();
    public List<double> Top3B = new List<double>();
    public List<bool> EsFinal = new List<bool>();
    public double DiffMedia;
    public double SEMedia;
    public double Z;

    /// <summary>Clasif% pareada de A contra B. Cada byte es Resultado.Codigo; solo el bit 1 (clasifica) entra en z y SE.</summary>
    public static Pareada Calcular(List<byte>[] a, List<byte>[] b, IReadOnlyList<string> nombres)
    {
        var p = new Pareada();
        double sumaVar = 0;
        for (int l = 0; l < a.Length; l++)
        {
            int n = Math.Min(a[l].Count, b[l].Count);
            double media = 0, mediaA = 0, mediaB = 0, ganaA = 0, ganaB = 0, topA = 0, topB = 0;
            for (int i = 0; i < n; i++)
            {
                int ca = a[l][i] & 1, cb = b[l][i] & 1;
                media += ca - cb; mediaA += ca; mediaB += cb;
                ganaA += (a[l][i] >> 1) & 1; ganaB += (b[l][i] >> 1) & 1;
                topA += (a[l][i] >> 2) & 1; topB += (b[l][i] >> 2) & 1;
            }
            double nn = Math.Max(1, n);
            media /= nn; mediaA /= nn; mediaB /= nn;
            p.GanaA.Add(ganaA / nn); p.GanaB.Add(ganaB / nn); p.Top3A.Add(topA / nn); p.Top3B.Add(topB / nn);
            double var = 0;
            for (int i = 0; i < n; i++) { double d = (a[l][i] & 1) - (b[l][i] & 1) - media; var += d * d; }
            var = n > 1 ? var / (n - 1) : 0.25;
            double se = Math.Sqrt(var / Math.Max(1, n));
            p.Lineups.Add(nombres[l]); p.Mesas.Add(n);
            p.EsFinal.Add(l < Arena.LineupsValidacion.Length && Arena.LineupsValidacion[l].Final);
            p.ClasifA.Add(mediaA); p.ClasifB.Add(mediaB); p.Diff.Add(media); p.SE.Add(se);
            sumaVar += se * se;
        }
        int L = a.Length;
        p.DiffMedia = p.Diff.Average();
        p.SEMedia = Math.Sqrt(sumaVar) / L;
        p.Z = p.SEMedia > 1e-12 ? p.DiffMedia / p.SEMedia : (Math.Abs(p.DiffMedia) < 1e-12 ? 0.0 : Math.Sign(p.DiffMedia) * 99.0);
        return p;
    }

    /// <summary>true si en algun lineup A es peor que B por mas de k errores estandar.</summary>
    public bool AlgunLineupPeor(double k)
    {
        for (int l = 0; l < Diff.Count; l++)
            if (Diff[l] < -k * Math.Max(SE[l], 1e-9) && Diff[l] < 0) return true;
        return false;
    }
}

/// <summary>Escritura atomica (temporal + reemplazo) con reintentos: OneDrive o el antivirus pueden bloquear el archivo un instante.</summary>
public static class EscrituraSegura
{
    public static void Escribir(string ruta, string contenido, System.Text.Encoding codificacion = null, bool conCopia = true)
    {
        codificacion = codificacion ?? new System.Text.UTF8Encoding(false);
        string tmp = ruta + ".tmp";
        for (int intento = 1; ; intento++)
        {
            try
            {
                File.WriteAllText(tmp, contenido, codificacion);
                if (File.Exists(ruta)) File.Replace(tmp, ruta, conCopia ? ruta + ".bak" : null);
                else File.Move(tmp, ruta);
                return;
            }
            catch (IOException) when (intento < 8) { System.Threading.Thread.Sleep(250 * intento); }
            catch (UnauthorizedAccessException) when (intento < 8) { System.Threading.Thread.Sleep(250 * intento); }
        }
    }
}
